using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Advance;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.EarlyBooking;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Sessions.Create;

public sealed class CreateSessionCommandHandler(
    ISessionRepository sessionRepository,
    IClubRepository clubRepository,
    IClubMemberRepository? clubMemberRepository = null,
    INotificationRepository? notificationRepository = null,
    IDeviceRepository? deviceRepository = null,
    INotificationService? notificationService = null,
    ILogger<CreateSessionCommandHandler>? logger = null, AdvancePaymentConfiguration? advances = null,
    IBookingPriorityRepository? priorities = null, TimeProvider? clock = null, IOutboxRepository? outbox = null) : ICommandHandler<CreateSessionCommand, Guid>
{
    public async Task<Result<Guid>> Handle(CreateSessionCommand request, CancellationToken cancellationToken)
    {
        var club = await clubRepository.FindByIdAsync(request.ClubId, cancellationToken);
        if (club is null)
        {
            return Result.Failure<Guid>(Error.NotFound("Club.NotFound", "Không tìm thấy câu lạc bộ."));
        }

        var req = request.Request;
        var courtCount = req.CourtCount > 0 ? req.CourtCount : (club.CourtCount > 0 ? club.CourtCount : 1);
        var courtCost = req.CourtRentalCost > 0 ? req.CourtRentalCost : club.CourtRentalCost;
        var maxPlayers = req.MaxPlayers ?? (courtCount * req.TargetPlayerPerCourt);
        var deadline = req.DeadlineBooking ?? req.StartTime.AddHours(-2);

        if (req.EarlyBookingEnabled && (clubMemberRepository is null || notificationRepository is null || priorities is null || outbox is null))
            throw new InvalidOperationException("Thiếu dịch vụ thông báo đăng ký sớm.");

        var session = new BadmintonSession(
            groupId: request.ClubId,
            title: req.Title,
            startTime: req.StartTime.UtcDateTime,
            endTime: req.EndTime.UtcDateTime,
            courtLocation: req.CourtLocation,
            courtCount: courtCount,
            targetPlayerPerCourt: req.TargetPlayerPerCourt,
            maxPlayers: maxPlayers,
            deadlineBooking: deadline.UtcDateTime,
            courtRentalCost: courtCost,
            status: SessionStatus.OPEN,
            address: req.Address,
            lat: req.Lat,
            lng: req.Lng,
            playersPerTeam: req.PlayersPerTeam
        );

        if (req.EarlyBookingEnabled)
        {
            var early = session.ConfigureEarlyBooking(true, req.EarlyBookingMinutes, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, deadline.UtcDateTime, true);
            if (early.IsFailure) return Result.Failure<Guid>(early.Error);
        }
        var configured = session.ConfigureShortage(req.MinimumPlayers, req.ShortageCheckMinutes, maxPlayers, false);
        if (configured.IsFailure) return Result.Failure<Guid>(configured.Error);
        session.ScheduleShortageCheck();
        if (req.AdvanceEnabled == true)
        {
            if (advances is null) throw new InvalidOperationException("Thiếu cấu hình khoản ứng.");
            var advanceSetting = await advances.ConfigureAsync(session, true, req.AdvanceAmount, cancellationToken);
            if (advanceSetting.IsFailure) return Result.Failure<Guid>(advanceSetting.Error);
        }
        sessionRepository.Add(session);

        if (clubMemberRepository != null && notificationRepository != null &&
            (req.EarlyBookingEnabled || deviceRepository != null && notificationService != null))
        {
            var activeMembers = await clubMemberRepository
                .FindAll(m => m.GroupId == request.ClubId && m.Status == ClubMemberStatus.ACTIVE && !m.IsDeleted &&
                    m.User.IsActive && !m.User.IsDeleted && m.Group.IsActive && !m.Group.IsDeleted)
                .ToListAsync(cancellationToken);

            if (req.EarlyBookingEnabled)
            {
                if (priorities is null) throw new InvalidOperationException("Thiếu dịch vụ kiểm tra hội viên ưu tiên.");
                var ranks = await priorities.GetRanksAsync(request.ClubId, activeMembers.Select(m => m.UserId).ToArray(),
                    (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, cancellationToken);
                activeMembers = activeMembers.Where(m => ranks.GetValueOrDefault(m.UserId, 2) == 0).ToList();
            }

            if (activeMembers.Count > 0)
            {
                var localTime = req.StartTime.ToOffset(TimeSpan.FromHours(7));
                var timeFormatted = localTime.ToString("HH:mm, dd/MM/yyyy");
                var notifTitle = $"Lịch chơi mới: {session.Title}";
                var notifContent = $"CLB {club.GroupName} vừa mở lịch chơi lúc {timeFormatted} tại {req.CourtLocation}. Hãy điểm danh giữ chỗ ngay!";

                foreach (var member in activeMembers.DistinctBy(m => m.UserId))
                {
                    var notification = new Notification(
                        userId: member.UserId,
                        title: notifTitle,
                        content: notifContent,
                        type: NotificationType.SESSION,
                        referenceType: "Session",
                        referenceId: session.Id
                    );
                    notificationRepository.Add(notification);
                    if (req.EarlyBookingEnabled)
                    {
                        if (outbox is null) throw new InvalidOperationException("Thiếu hàng đợi thông báo.");
                        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
                        var payload = JsonSerializer.Serialize(new PublicBookingPush(session.Id, session.GroupId,
                            session.EarlyBookingVersion, notifTitle, notifContent, true));
                        outbox.Add(new OutboxMessage(PublicBookingPush.Kind, member.UserId, payload, now));
                    }
                }

                if (!req.EarlyBookingEnabled) try
                {
                    var userIds = activeMembers.Select(m => m.UserId).Distinct().ToList();
                    var tokens = await deviceRepository!.GetActiveTokensByUserIdsAsync(userIds, cancellationToken);
                    var validTokens = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();

                    if (validTokens.Count > 0)
                    {
                        var data = new Dictionary<string, string>
                        {
                            ["sessionId"] = session.Id.ToString(),
                            ["clubId"] = club.Id.ToString(),
                            ["type"] = "SESSION"
                        };

                        foreach (var batch in validTokens.Chunk(500))
                        {
                            await notificationService!.SendMulticastNotificationAsync(
                                batch.ToList(),
                                notifTitle,
                                notifContent,
                                data,
                                cancellationToken
                            );
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Gửi thông báo đẩy FCM cho buổi chơi mới {SessionId} thất bại: {Message}", session.Id, ex.Message);
                }
            }
        }

        return Result.Success(session.Id);
    }
}
