using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Advance;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Application.Features.Recruitments;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Sessions.Update;

public sealed class UpdateSessionCommandHandler(ISessionRepository sessionRepository, TimeProvider? clock = null, AdvancePaymentConfiguration? advances = null,
    IBookingPriorityRepository? priorities = null, IBookingRepository? bookings = null,
    INotificationRepository? notifications = null, IOutboxRepository? outbox = null) : ICommandHandler<UpdateSessionCommand>
{
    public async Task<Result> Handle(UpdateSessionCommand request, CancellationToken cancellationToken)
    {
        var session = await sessionRepository.GetAttendanceAsync(request.SessionId, true, cancellationToken);
        if (session is null)
        {
            return Result.Failure(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        }

        var req = request.Request;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var timeChanged = session.StartTime != req.StartTime.UtcDateTime || session.EndTime != req.EndTime.UtcDateTime ||
            session.DeadlineBooking != req.DeadlineBooking.UtcDateTime;
        if (timeChanged && (session.Status is not (SessionStatus.OPEN or SessionStatus.LOCKED) || session.StartTime <= now.UtcDateTime || req.StartTime <= now ||
            req.EndTime <= req.StartTime || req.DeadlineBooking <= now || req.DeadlineBooking >= req.StartTime))
            return Result.Failure(Error.Validation("Session.InvalidSchedule", "Chỉ được sửa trước giờ chơi; hạn đăng ký phải sau hiện tại và trước giờ bắt đầu, giờ kết thúc phải sau giờ bắt đầu."));
        if (session.MinimumPlayers is null && (req.MinimumPlayers.HasValue || req.ShortageCheckMinutes.HasValue) &&
            req.EndTime <= (clock ?? TimeProvider.System).GetUtcNow())
            return Result.Failure(Error.Conflict("Session.Closed", "Buổi đã hết giờ, không thể bật nhắc thiếu người."));
        if (session.RotationStartedAt.HasValue)
            return Result.Failure(Error.Conflict("Rotation.ParametersFrozen", "Không sửa thông số buổi sau khi bắt đầu điều phối."));
        if (session.Status is SessionStatus.CALCULATED or SessionStatus.COMPLETED or SessionStatus.NOT_HELD)
            return Result.Failure(Error.Conflict("Session.Closed", "Buổi đã chốt chi phí hoặc kết thúc, không thể sửa thông số vận hành."));
        if (req.MaxPlayers < session.Bookings.Count(b => !b.IsDeleted && b.Status is BookingStatus.CONFIRMED or BookingStatus.CHECKED_IN))
            return Result.Failure(Error.Conflict("Session.CapacityTooSmall", "Sức chứa không được thấp hơn số người đã giữ chỗ chính thức hoặc có mặt."));
        if (req.EarlyBookingEnabled.HasValue)
        {
            var early = session.ConfigureEarlyBooking(req.EarlyBookingEnabled.Value, req.EarlyBookingMinutes, now.UtcDateTime, req.DeadlineBooking.UtcDateTime, false);
            if (early.IsFailure) return early;
        }
        else if (session.IsEarlyBooking(now.UtcDateTime) && session.PublicBookingOpenAt >= req.DeadlineBooking.UtcDateTime)
            return Result.Failure(Error.Validation("Session.EarlyBookingDeadline", "Giờ mở đăng ký chung phải trước hạn đăng ký."));
        var configured = session.ConfigureShortage(req.MinimumPlayers, req.ShortageCheckMinutes, req.MaxPlayers,
            session.StartTime != req.StartTime.UtcDateTime);
        if (configured.IsFailure) return configured;
        if (req.AdvanceEnabled is bool enabled)
        {
            if (advances is null) throw new InvalidOperationException("Thiếu cấu hình khoản ứng.");
            var advanceSetting = await advances.ConfigureAsync(session, enabled, req.AdvanceAmount, cancellationToken);
            if (advanceSetting.IsFailure) return advanceSetting;
        }
        var oldCapacity = session.MaxPlayers;
        session.UpdateSession(
            title: req.Title,
            startTime: req.StartTime.UtcDateTime,
            endTime: req.EndTime.UtcDateTime,
            courtLocation: req.CourtLocation,
            courtCount: req.CourtCount,
            maxPlayers: req.MaxPlayers,
            deadlineBooking: req.DeadlineBooking.UtcDateTime
        );

        if (req.MaxPlayers > oldCapacity && priorities != null && bookings != null && session.Status == SessionStatus.OPEN && now.UtcDateTime < session.DeadlineBooking)
        {
            var waiting = await BookingPriorityService.OrderAsync(session, priorities, now.UtcDateTime, cancellationToken);
            foreach (var candidate in waiting)
            {
                if (session.Bookings.Count(b => b.OccupiesSlot()) >= session.MaxPlayers) break;
                if (!await BookingPriorityService.CanPromoteAsync(session, candidate, bookings, cancellationToken, priorities)) continue;
                candidate.UpdateStatus(BookingStatus.CONFIRMED);
                candidate.UpdateQueueOrder(0);
                bookings.Update(candidate);
                BookingPromotionNotification.Enqueue(session, candidate, notifications, outbox, now.UtcDateTime);
            }
            BookingPriorityService.Reindex(waiting, bookings);
        }
        session.ScheduleShortageCheck();
        RecruitmentRules.Synchronize(session, DateTime.UtcNow);

        sessionRepository.Update(session);

        return Result.Success();
    }
}
