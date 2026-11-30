using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;
using LegendsTeamVN.BadmintonClub.Application.Features.Recruitments;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Confirm;

public sealed class ConfirmBookingCommandHandler(
    ISessionRepository sessionRepository,
    IBookingRepository bookingRepository,
    IUserRepository userRepository,
    ICurrentUserService currentUserService,
    ISessionRealtimePublisher? sessionRealtimePublisher = null,
    INotificationRepository? notificationRepository = null,
    IDeviceRepository? deviceRepository = null,
    INotificationService? notificationService = null,
    ILogger<ConfirmBookingCommandHandler>? logger = null,
    IBookingPriorityRepository? priorities = null,
    IOutboxRepository? outbox = null) : ICommandHandler<ConfirmBookingCommand, SessionBookingResponse>
{
    public async Task<Result<SessionBookingResponse>> Handle(ConfirmBookingCommand command, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        if (!userId.HasValue)
        {
            return Result.Failure<SessionBookingResponse>(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để thực hiện thao tác."));
        }

        var session = await sessionRepository.GetAttendanceAsync(command.SessionId, true, cancellationToken);
        if (session is null)
        {
            return Result.Failure<SessionBookingResponse>(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        }

        var canManage = await sessionRepository.CanManageAttendanceAsync(session.GroupId, userId.Value, cancellationToken);
        if (!canManage)
        {
            return Result.Failure<SessionBookingResponse>(Error.Forbidden("Booking.Forbidden", "Bạn không có quyền duyệt người chơi vào buổi sinh hoạt này."));
        }

        if (session.Status != SessionStatus.OPEN || DateTime.UtcNow >= session.DeadlineBooking)
        {
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Session.RegistrationClosed", "Buổi chơi đã khóa hoặc hết hạn đăng ký, không thể duyệt thêm người chơi."));
        }

        var booking = session.Bookings.FirstOrDefault(b => b.Id == command.BookingId && !b.IsDeleted);
        if (booking is null)
        {
            return Result.Failure<SessionBookingResponse>(Error.NotFound("Booking.NotFound", "Không tìm thấy thông tin đăng ký giữ chỗ."));
        }

        if (booking.Status != BookingStatus.WAITING)
        {
            return Result.Failure<SessionBookingResponse>(Error.Validation("Booking.NotWaiting", "Người chơi hiện không nằm trong hàng đợi chờ duyệt."));
        }

        var confirmedCount = session.Bookings.Count(RecruitmentRules.OccupiesSlot);
        if (confirmedCount >= session.MaxPlayers)
        {
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Session.Full", "Buổi chơi đã đủ số lượng người tham gia chính thức."));
        }

        List<SessionBooking>? orderedWaiting = null;
        if (priorities != null)
        {
            orderedWaiting = await BookingPriorityService.OrderAsync(session, priorities, DateTime.UtcNow, cancellationToken);
            var foundEligible = false;
            foreach (var candidate in orderedWaiting)
            {
                if (!await BookingPriorityService.CanPromoteAsync(session, candidate, bookingRepository, cancellationToken, priorities)) continue;
                foundEligible = true;
                if (candidate.Id != booking.Id)
                    return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.QueueChanged", "Thứ tự hàng chờ đã thay đổi. Vui lòng tải lại danh sách và duyệt người đủ điều kiện đầu tiên."));
                break;
            }
            if (!foundEligible)
                return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.NoEligibleWaiter", "Hiện không có người chờ đủ điều kiện nhận suất."));
        }

        if (booking.RecruitmentId.HasValue)
        {
            var recruitment = session.Recruitments.FirstOrDefault(r => r.Id == booking.RecruitmentId.Value && !r.IsDeleted);
            if (recruitment != null)
            {
                var takenSlots = session.Bookings.Count(b => !b.IsDeleted && b.RecruitmentId == recruitment.Id && b.OccupiesSlot());
                if (takenSlots >= recruitment.SlotsNeeded)
                {
                    return Result.Failure<SessionBookingResponse>(Error.Conflict("Recruitment.Full", "Các suất giao lưu của bài đăng tuyển này đã được duyệt đủ."));
                }
            }
        }

        var hasOverlap = await bookingRepository.HasOverlappingBookingAsync(
            booking.UserId,
            session.StartTime,
            session.EndTime,
            session.Id,
            cancellationToken);

        if (hasOverlap)
        {
            return Result.Failure<SessionBookingResponse>(Error.Conflict("Booking.TimeOverlap", "Người chơi đã có lịch tham gia buổi chơi khác trong cùng khung giờ này."));
        }

        var oldQueueOrder = booking.QueueOrder;
        booking.UpdateStatus(BookingStatus.CONFIRMED);
        booking.UpdateQueueOrder(0);
        bookingRepository.Update(booking);

        var remainingWaiting = session.Bookings
            .Where(b => b.Status == BookingStatus.WAITING && b.Id != booking.Id && b.QueueOrder > oldQueueOrder)
            .ToList();

        if (orderedWaiting != null)
            BookingPriorityService.Reindex(orderedWaiting, bookingRepository);
        else foreach (var remaining in remainingWaiting)
        {
            remaining.UpdateQueueOrder(Math.Max(1, remaining.QueueOrder - 1));
            bookingRepository.Update(remaining);
        }

        RecruitmentRules.Synchronize(session, DateTime.UtcNow);

        if (sessionRealtimePublisher != null)
        {
            await sessionRealtimePublisher.BookingUpdatedAsync(command.SessionId, booking.UserId, "CONFIRMED", cancellationToken);
        }

        if (notificationRepository != null && outbox != null)
        {
            BookingPromotionNotification.Enqueue(session, booking, notificationRepository, outbox, DateTime.UtcNow);
        }
        else if (notificationRepository != null && deviceRepository != null && notificationService != null)
        {
            try
            {
                var notifTitle = "Bạn đã được duyệt vào chơi!";
                var notifContent = $"Bạn đã được duyệt vào danh sách tham gia chính thức cho buổi chơi \"{session.Title}\".";

                var notification = new Notification(
                    userId: booking.UserId,
                    title: notifTitle,
                    content: notifContent,
                    type: NotificationType.SESSION,
                    referenceType: "Session",
                    referenceId: session.Id
                );
                notificationRepository.Add(notification);

                var tokens = await deviceRepository.GetActiveTokensAsync(booking.UserId, cancellationToken);
                var validTokens = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();

                if (validTokens.Count > 0)
                {
                    var data = new Dictionary<string, string>
                    {
                        ["sessionId"] = session.Id.ToString(),
                        ["type"] = "SESSION"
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
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Gửi thông báo duyệt người chơi thất bại: {Message}", ex.Message);
            }
        }

        var user = await userRepository.FindByIdAsync(booking.UserId, cancellationToken);

        return Result.Success(new SessionBookingResponse(
            booking.Id,
            booking.SessionId,
            booking.UserId,
            user?.FullName ?? "",
            user?.AvatarUrl,
            user?.PhoneNumber,
            user?.SkillLevel.ToString() ?? "",
            booking.Status,
            booking.QueueOrder,
            booking.BookedAt,
            booking.CheckinAt,
            booking.RecruitmentId,
            user != null ? user.Gender : (short)1
        ));
    }
}
