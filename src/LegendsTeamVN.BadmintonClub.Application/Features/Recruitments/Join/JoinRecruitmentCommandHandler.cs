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
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Recruitments.Join;

public sealed class JoinRecruitmentCommandHandler(
    IRecruitmentRepository recruitmentRepository,
    ISessionRepository sessionRepository,
    IBookingRepository bookingRepository,
    IUserRepository userRepository,
    ICurrentUserService currentUserService,
    ISessionRealtimePublisher? sessionRealtimePublisher = null,
    IClubMemberRepository? clubMemberRepository = null,
    INotificationRepository? notificationRepository = null,
    IDeviceRepository? deviceRepository = null,
    INotificationService? notificationService = null,
    ILogger<JoinRecruitmentCommandHandler>? logger = null,
    IBookingPriorityRepository? priorities = null) : ICommandHandler<JoinRecruitmentCommand, SessionBookingResponse>
{
    public async Task<Result<SessionBookingResponse>> Handle(JoinRecruitmentCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        if (!userId.HasValue)
        {
            return Result.Failure<SessionBookingResponse>(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để nhận suất giao lưu."));
        }

        var recruitment = await recruitmentRepository.FindAll(r => r.Id == request.RecruitmentId && !r.IsDeleted)
            .FirstOrDefaultAsync(cancellationToken);

        if (recruitment is null)
        {
            return Result.Failure<SessionBookingResponse>(Error.NotFound("Recruitment.NotFound", "Không tìm thấy bài đăng tìm khách giao lưu."));
        }

        var session = await sessionRepository.GetAttendanceAsync(recruitment.SessionId, true, cancellationToken);
        if (session is null)
            return Result.Failure<SessionBookingResponse>(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));

        recruitment = session.Recruitments.FirstOrDefault(r => r.Id == request.RecruitmentId && !r.IsDeleted);
        if (recruitment is null)
            return Result.Failure<SessionBookingResponse>(Error.NotFound("Recruitment.NotFound", "Không tìm thấy bài đăng tìm khách giao lưu."));
        if (DateTime.UtcNow >= session.EndTime)
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Session.Ended", "Buổi chơi đã hết giờ, không thể nhận thêm suất giao lưu."));

        if (recruitment.Status is not (RecruitmentStatus.ACTIVE or RecruitmentStatus.FILLED))
        {
            return Result.Failure<SessionBookingResponse>(Error.Validation("Recruitment.NotActive", "Bài đăng tìm khách giao lưu này đã kết thúc."));
        }

        if (session.Status != SessionStatus.OPEN)
        {
            return Result.Failure<SessionBookingResponse>(Error.Validation("Session.NotOpen", "Buổi chơi này không còn mở đăng ký."));
        }

        if (DateTime.UtcNow >= session.DeadlineBooking)
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Session.DeadlinePassed", "Đã hết hạn đăng ký giữ chỗ."));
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

        if (session.AdvanceEnabled && session.HasReturnedDeposit(userId.Value))
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Advance.BookingAlreadyRefunded",
                "Suất đã hủy có khoản hoàn tiền nên không thể giữ lại trong buổi này."));

        var existingBooking = session.Bookings.FirstOrDefault(b => b.UserId == userId.Value);
        if (existingBooking != null && existingBooking.Status is BookingStatus.CONFIRMED or BookingStatus.WAITING or BookingStatus.CHECKED_IN or BookingStatus.NO_SHOW)
        {
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.AlreadyBooked", "Bạn đã đăng ký tham gia buổi chơi này rồi."));
        }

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

        var maxQueueOrder = session.Bookings
            .Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING)
            .Select(b => (int?)b.QueueOrder)
            .Max() ?? 0;
        var queueOrder = maxQueueOrder + 1;

        SessionBooking booking;
        if (existingBooking != null)
        {
            existingBooking.RestartBooking(DateTime.UtcNow);
            existingBooking.UpdateStatus(BookingStatus.WAITING);
            existingBooking.UpdateQueueOrder(queueOrder);
            existingBooking.AssignRecruitment(recruitment.Id);
            bookingRepository.Update(existingBooking);
            booking = existingBooking;
        }
        else
        {
            booking = new SessionBooking(
                sessionId: recruitment.SessionId,
                userId: userId.Value,
                recruitmentId: recruitment.Id,
                status: BookingStatus.WAITING,
                queueOrder: queueOrder
            );
            session.Bookings.Add(booking);
            bookingRepository.Add(booking);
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
                        var notifTitle = $"📋 Khách vãng lai đăng ký cần duyệt ({session.Title})";
                        var phoneInfo = !string.IsNullOrWhiteSpace(user.PhoneNumber) ? $" (SĐT: {user.PhoneNumber})" : "";
                        var notifContent = $"Khách vãng lai {user.FullName}{phoneInfo} vừa đăng ký giữ chỗ giao lưu (Hàng đợi #{booking.QueueOrder}) cho buổi chơi \"{session.Title}\". Vui lòng vào danh sách để xét duyệt.";

                        foreach (var host in hostMembers)
                        {
                            var notification = new Notification(
                                userId: host.UserId,
                                title: notifTitle,
                                content: notifContent,
                                type: NotificationType.GUEST_RECRUIT,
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
                                ["type"] = "GUEST_RECRUIT",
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
                logger?.LogWarning(ex, "Gửi thông báo khách vãng lai đăng ký thất bại: {Message}", ex.Message);
            }
        }

        return Result.Success(new SessionBookingResponse(
            booking.Id,
            recruitment.SessionId,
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
