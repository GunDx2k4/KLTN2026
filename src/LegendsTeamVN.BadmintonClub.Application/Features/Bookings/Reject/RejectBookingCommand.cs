using FluentValidation;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;
using LegendsTeamVN.BadmintonClub.Application.Features.Recruitments;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Reject;

public sealed record RejectBookingRequest(string? Reason = null);

public sealed record RejectBookingCommand(Guid SessionId, Guid BookingId, string? Reason = null) : ICommand;

public sealed class RejectBookingCommandValidator : AbstractValidator<RejectBookingCommand>
{
    public RejectBookingCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty().WithMessage("Mã buổi chơi không được để trống.");
        RuleFor(x => x.BookingId).NotEmpty().WithMessage("Mã đăng ký giữ chỗ không được để trống.");
        RuleFor(x => x.Reason).MaximumLength(300).When(x => x.Reason != null)
            .WithMessage("Lý do từ chối không được vượt quá 300 ký tự.");
    }
}

public sealed class RejectBookingCommandHandler(
    ISessionRepository sessionRepository,
    IBookingRepository bookingRepository,
    ICurrentUserService currentUserService,
    TimeProvider clock,
    ISessionRealtimePublisher? sessionRealtimePublisher = null,
    INotificationRepository? notificationRepository = null,
    IDeviceRepository? deviceRepository = null,
    INotificationService? notificationService = null,
    ILogger<RejectBookingCommandHandler>? logger = null,
    IBookingPriorityRepository? priorities = null) : ICommandHandler<RejectBookingCommand>
{
    public async Task<Result> Handle(RejectBookingCommand command, CancellationToken cancellationToken)
    {
        var actorId = currentUserService.UserId;
        if (!actorId.HasValue)
        {
            return Result.Failure(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để thực hiện thao tác."));
        }

        var session = await sessionRepository.GetAttendanceAsync(command.SessionId, true, cancellationToken);
        if (session is null)
        {
            return Result.Failure(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        }

        var canManage = await sessionRepository.CanManageAttendanceAsync(session.GroupId, actorId.Value, cancellationToken);
        if (!canManage)
        {
            return Result.Failure(Error.Forbidden("Booking.Forbidden", "Bạn không có quyền từ chối người chơi khỏi hàng đợi của buổi sinh hoạt này."));
        }

        if (session.Status is SessionStatus.CALCULATED or SessionStatus.COMPLETED or SessionStatus.NOT_HELD)
        {
            return Result.Failure(Error.Conflict("Session.RegistrationClosed", "Buổi chơi đã khóa sổ hoặc kết thúc, không thể từ chối người chơi trong hàng đợi."));
        }

        var booking = session.Bookings.FirstOrDefault(b => b.Id == command.BookingId && !b.IsDeleted);
        if (booking is null)
        {
            return Result.Failure(Error.NotFound("Booking.NotFound", "Không tìm thấy thông tin đăng ký giữ chỗ."));
        }

        if (booking.Status != BookingStatus.WAITING)
        {
            return Result.Failure(Error.Validation("Booking.NotWaiting", "Chỉ có thể từ chối người chơi đang nằm trong hàng đợi."));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var oldQueueOrder = booking.QueueOrder;
        booking.UpdateStatus(BookingStatus.ABSENT);
        booking.UpdateQueueOrder(0);
        bookingRepository.Update(booking);

        if (priorities != null)
        {
            var remainingOrdered = await BookingPriorityService.OrderAsync(session, priorities, now, cancellationToken);
            BookingPriorityService.Reindex(remainingOrdered, bookingRepository);
        }
        else
        {
            var remainingWaiting = session.Bookings
                .Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING && b.Id != booking.Id && b.QueueOrder > oldQueueOrder)
                .ToList();
            foreach (var remaining in remainingWaiting)
            {
                remaining.UpdateQueueOrder(Math.Max(1, remaining.QueueOrder - 1));
                bookingRepository.Update(remaining);
            }
        }

        RecruitmentRules.Synchronize(session, now);

        if (sessionRealtimePublisher != null)
        {
            await sessionRealtimePublisher.BookingUpdatedAsync(command.SessionId, booking.UserId, "REJECTED", cancellationToken);
        }

        if (notificationRepository != null)
        {
            try
            {
                var trimmedReason = command.Reason?.Trim();
                var notifTitle = "Yêu cầu tham gia chưa được duyệt";
                var notifContent = !string.IsNullOrEmpty(trimmedReason)
                    ? $"Yêu cầu tham gia buổi chơi \"{session.Title}\" đã bị từ chối. Lý do: {trimmedReason}"
                    : $"Yêu cầu tham gia buổi chơi \"{session.Title}\" đã bị từ chối khỏi hàng đợi.";

                notificationRepository.Add(new Notification(
                    userId: booking.UserId,
                    title: notifTitle,
                    content: notifContent,
                    type: NotificationType.SESSION,
                    referenceType: "Session",
                    referenceId: session.Id));

                if (deviceRepository != null && notificationService != null)
                {
                    var tokens = await deviceRepository.GetActiveTokensAsync(booking.UserId, cancellationToken);
                    var validTokens = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
                    if (validTokens.Count > 0)
                    {
                        var data = new Dictionary<string, string>
                        {
                            ["sessionId"] = session.Id.ToString(),
                            ["type"] = "SESSION"
                        };
                        await notificationService.SendMulticastNotificationAsync(validTokens, notifTitle, notifContent, data, cancellationToken);
                    }
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Gửi thông báo từ chối người chơi thất bại: {Message}", ex.Message);
            }
        }

        return Result.Success();
    }
}
