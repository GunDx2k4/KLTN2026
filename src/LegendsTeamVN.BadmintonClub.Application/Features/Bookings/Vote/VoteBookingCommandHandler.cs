using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using LegendsTeamVN.BadmintonClub.Application.Features.Recruitments;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Vote;

public sealed class VoteBookingCommandHandler(
    ISessionRepository sessionRepository,
    IBookingRepository bookingRepository,
    IUserRepository userRepository,
    ICurrentUserService currentUserService,
    ISessionRealtimePublisher? sessionRealtimePublisher = null,
    IClubMemberRepository? clubMemberRepository = null,
    INotificationRepository? notificationRepository = null,
    IDeviceRepository? deviceRepository = null,
    INotificationService? notificationService = null,
    ILogger<VoteBookingCommandHandler>? logger = null,
    IBookingPriorityRepository? priorities = null) : ICommandHandler<VoteBookingCommand, SessionBookingResponse>
{
    public async Task<Result<SessionBookingResponse>> Handle(VoteBookingCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        if (!userId.HasValue)
        {
            return Result.Failure<SessionBookingResponse>(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để đăng ký giữ chỗ."));
        }

        var session = await sessionRepository.GetAttendanceAsync(request.SessionId, true, cancellationToken);

        if (session is null)
        {
            return Result.Failure<SessionBookingResponse>(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        }

        if (session.Status != SessionStatus.OPEN)
        {
            return Result.Failure<SessionBookingResponse>(Error.Validation("Session.NotOpen", "Buổi chơi hiện không mở đăng ký giữ chỗ."));
        }

        if (DateTime.UtcNow >= session.DeadlineBooking)
        {
            return Result.Failure<SessionBookingResponse>(Error.Validation("Session.DeadlinePassed", "Đã quá hạn chốt đăng ký giữ chỗ cho buổi chơi này."));
        }

        if (session.IsEarlyBooking(DateTime.UtcNow))
        {
            if (priorities is null) throw new InvalidOperationException("Thiếu dịch vụ kiểm tra hội viên ưu tiên.");
            var ranks = await priorities.GetRanksAsync(session.GroupId, [userId.Value], DateTime.UtcNow, cancellationToken);
            if (ranks.GetValueOrDefault(userId.Value, 2) != 0)
                return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.EarlyMembersOnly", "Buổi đang ưu tiên hội viên tháng. Vui lòng đăng ký khi mở chung."));
        }

        var user = await userRepository.FindByIdAsync(userId.Value, cancellationToken);
        if (user is null)
        {
            return Result.Failure<SessionBookingResponse>(Error.NotFound("User.NotFound", "Không tìm thấy thông tin người dùng."));
        }

        var existingBooking = session.Bookings.FirstOrDefault(b => b.UserId == userId.Value);
        if (existingBooking != null && existingBooking.Status is BookingStatus.CONFIRMED or BookingStatus.WAITING or BookingStatus.CHECKED_IN or BookingStatus.NO_SHOW)
        {
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.AlreadyBooked", "Bạn đã thực hiện đăng ký giữ chỗ cho buổi chơi này rồi."));
        }
        if (session.AdvanceEnabled && session.HasReturnedDeposit(userId.Value))
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Advance.BookingAlreadyRefunded",
                "Suất đã hủy có khoản hoàn tiền nên không thể giữ lại trong buổi này."));

        var hasOverlap = await bookingRepository.HasOverlappingBookingAsync(
            userId.Value,
            session.StartTime,
            session.EndTime,
            session.Id,
            cancellationToken);

        if (hasOverlap)
        {
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.TimeOverlap", "Bạn đã có lịch tham gia buổi chơi khác trong cùng khung giờ này."));
        }

        existingBooking?.RestartBooking(DateTime.UtcNow);

        var isClubMember = clubMemberRepository is null || await clubMemberRepository
            .FindAll(m => m.GroupId == session.GroupId && m.UserId == userId.Value && m.Status == ClubMemberStatus.ACTIVE && !m.IsDeleted)
            .AnyAsync(cancellationToken);

        var confirmedCount = session.Bookings.Count(RecruitmentRules.OccupiesSlot);
        var hasWaiters = session.Bookings.Any(b => !b.IsDeleted && b.Status == BookingStatus.WAITING);

        SessionBooking booking;
        if (isClubMember && confirmedCount < session.MaxPlayers && !hasWaiters)
        {
            // Slot chính thức (FR08)
            if (existingBooking != null)
            {
                existingBooking.UpdateStatus(BookingStatus.CONFIRMED);
                existingBooking.UpdateQueueOrder(0);
                existingBooking.AssignRecruitment(null);
                bookingRepository.Update(existingBooking);
                booking = existingBooking;
            }
            else
            {
                booking = new SessionBooking(session.Id, userId.Value, status: BookingStatus.CONFIRMED, queueOrder: 0);
                session.Bookings.Add(booking);
                bookingRepository.Add(booking);
            }
        }
        else
        {
            // Khách vãng lai HOẶC vượt trần -> Tự động nạp vào Hàng đợi (FR09, FR11)
            var maxQueueOrder = session.Bookings
                .Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING)
                .Select(b => (int?)b.QueueOrder)
                .Max() ?? 0;

            var nextQueueOrder = maxQueueOrder + 1;

            var activeRecruitment = !isClubMember
                ? session.Recruitments.FirstOrDefault(r => !r.IsDeleted && r.Status == RecruitmentStatus.ACTIVE)
                : null;

            if (existingBooking != null)
            {
                existingBooking.UpdateStatus(BookingStatus.WAITING);
                existingBooking.UpdateQueueOrder(nextQueueOrder);
                if (activeRecruitment != null)
                {
                    existingBooking.AssignRecruitment(activeRecruitment.Id);
                }
                bookingRepository.Update(existingBooking);
                booking = existingBooking;
            }
            else
            {
                booking = new SessionBooking(
                    sessionId: session.Id,
                    userId: userId.Value,
                    recruitmentId: activeRecruitment?.Id,
                    status: BookingStatus.WAITING,
                    queueOrder: nextQueueOrder
                );
                session.Bookings.Add(booking);
                bookingRepository.Add(booking);
            }
        }

        if (priorities != null)
            BookingPriorityService.Reindex(await BookingPriorityService.OrderAsync(session, priorities, DateTime.UtcNow, cancellationToken), bookingRepository);
        RecruitmentRules.Synchronize(session, DateTime.UtcNow);

        if (sessionRealtimePublisher != null)
        {
            await sessionRealtimePublisher.BookingUpdatedAsync(session.Id, userId.Value, booking.Status.ToString(), cancellationToken);
        }

        if (clubMemberRepository != null && notificationRepository != null && deviceRepository != null && notificationService != null)
        {
            try
            {
                var allMembers = await clubMemberRepository
                    .FindAll(m => m.GroupId == session.GroupId && m.Status == ClubMemberStatus.ACTIVE && !m.IsDeleted && m.UserId != userId.Value)
                    .Include(m => m.RoleEntity)
                    .ToListAsync(cancellationToken);

                var hostMembers = allMembers
                    .Where(m => m.RoleEntity != null && (m.RoleEntity.RoleName.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                                                         m.RoleEntity.RoleName.Contains("Host", StringComparison.OrdinalIgnoreCase) ||
                                                         m.RoleEntity.RoleName.Contains("Chủ nhiệm", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (hostMembers.Count == 0)
                {
                    hostMembers = allMembers.Where(m => m.RoleEntity != null && !m.RoleEntity.IsDefault).ToList();
                }

                if (hostMembers.Count > 0)
                {
                    var hostUserIds = hostMembers.Select(h => h.UserId).Distinct().ToList();

                    // Khử trùng lặp: Chỉ thông báo 1 lần duy nhất cho chủ host, tránh spam lặp lại
                    var alreadyNotified = await notificationRepository
                        .FindAll(n => hostUserIds.Contains(n.UserId) && n.ReferenceId == session.Id && n.Content.Contains(user.FullName))
                        .AnyAsync(cancellationToken);

                    if (!alreadyNotified)
                    {
                        var isWaiting = booking.Status == BookingStatus.WAITING;
                        var isGuest = !isClubMember || booking.RecruitmentId != null;

                        string notifTitle;
                        string notifContent;
                        NotificationType notifType;

                        if (isGuest || isWaiting)
                        {
                            notifTitle = $"📋 Khách vãng lai đăng ký cần duyệt ({session.Title})";
                            var phoneInfo = !string.IsNullOrWhiteSpace(user.PhoneNumber) ? $" (SĐT: {user.PhoneNumber})" : "";
                            notifContent = $"Khách vãng lai {user.FullName}{phoneInfo} vừa đăng ký giữ chỗ (Hàng đợi #{booking.QueueOrder}) cho buổi chơi \"{session.Title}\". Vui lòng vào danh sách để xét duyệt.";
                            notifType = NotificationType.GUEST_RECRUIT;
                        }
                        else
                        {
                            notifTitle = $"🏸 Có người chơi tham gia ({session.Title})";
                            var currentConfirmed = session.Bookings.Count(RecruitmentRules.OccupiesSlot);
                            notifContent = $"Hội viên {user.FullName} vừa đăng ký tham gia buổi chơi \"{session.Title}\" ({currentConfirmed}/{session.MaxPlayers} slot chính thức).";
                            notifType = NotificationType.SESSION;
                        }

                        foreach (var host in hostMembers)
                        {
                            var notification = new Notification(
                                userId: host.UserId,
                                title: notifTitle,
                                content: notifContent,
                                type: notifType,
                                referenceType: "Session",
                                referenceId: session.Id
                            );
                            notificationRepository.Add(notification);
                        }

                        var tokens = await deviceRepository.GetActiveTokensByUserIdsAsync(hostUserIds, cancellationToken);
                        var validTokens = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();

                        if (validTokens.Count > 0)
                        {
                            var data = new Dictionary<string, string>
                            {
                                ["sessionId"] = session.Id.ToString(),
                                ["type"] = notifType == NotificationType.GUEST_RECRUIT ? "GUEST_RECRUIT" : "SESSION",
                                ["bookingId"] = booking.Id.ToString()
                            };

                            await notificationService.SendMulticastNotificationAsync(
                                validTokens,
                                notifTitle,
                                notifContent,
                                data,
                                cancellationToken
                            );
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Gửi thông báo có người chơi mới thất bại: {Message}", ex.Message);
            }
        }

        return Result.Success(new SessionBookingResponse(
            booking.Id,
            session.Id,
            user.Id,
            user.FullName,
            user.AvatarUrl,
            user.PhoneNumber,
            user.SkillLevel.ToString(),
            booking.Status,
            booking.QueueOrder,
            booking.BookedAt,
            booking.CheckinAt,
            booking.RecruitmentId,
            user.Gender
        ));
    }
}
