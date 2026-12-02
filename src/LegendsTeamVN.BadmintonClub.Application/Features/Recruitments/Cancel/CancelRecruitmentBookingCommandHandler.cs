using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Recruitments.Cancel;

public sealed class CancelRecruitmentBookingCommandHandler(
    IRecruitmentRepository recruitmentRepository,
    ISessionRepository sessionRepository,
    IBookingRepository bookingRepository,
    ICurrentUserService currentUserService,
    TimeProvider clock,
    IBookingPriorityRepository? priorities = null,
    INotificationRepository? notifications = null, IOutboxRepository? outbox = null) : ICommandHandler<CancelRecruitmentBookingCommand>
{
    public async Task<Result> Handle(CancelRecruitmentBookingCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        if (!userId.HasValue)
        {
            return Result.Failure(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để hủy suất giao lưu."));
        }

        var recruitment = await recruitmentRepository.FindAll(r => r.Id == request.RecruitmentId && !r.IsDeleted)
            .FirstOrDefaultAsync(cancellationToken);
        if (recruitment is null)
        {
            return Result.Failure(Error.NotFound("Recruitment.NotFound", "Không tìm thấy bài đăng tìm khách giao lưu."));
        }

        var session = await sessionRepository.GetAttendanceAsync(recruitment.SessionId, true, cancellationToken);
        if (session is null)
            return Result.Failure(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        var now = clock.GetUtcNow().UtcDateTime;
        if (session.Status != SessionStatus.OPEN || now >= session.StartTime)
            return Result.Failure(Error.Conflict("Attendance.ManagedByHost", "Buổi chơi đã bắt đầu. Hãy liên hệ Host hoặc Thủ quỹ để thay đổi điểm danh."));
        var booking = session.Bookings.FirstOrDefault(b => !b.IsDeleted && b.RecruitmentId == request.RecruitmentId && b.UserId == userId.Value &&
            (b.Status is BookingStatus.WAITING or BookingStatus.CONFIRMED));

        if (booking is null)
        {
            return Result.Failure(Error.NotFound("Booking.NotFound", "Bạn không có đăng ký giữ chỗ qua bài đăng giao lưu này."));
        }

        var cancelledQueueOrder = booking.QueueOrder;
        var wasConfirmed = booking.Status == BookingStatus.CONFIRMED;

        if (booking.Status == BookingStatus.CONFIRMED)
        {
            booking.CancelWithEvidence(session, userId.Value,
                Domain.Services.ReputationCancellationSource.Recruitment, now);
        }
        else
        {
            booking.UpdateStatus(BookingStatus.ABSENT);
            booking.UpdateQueueOrder(0);
        }

        bookingRepository.Update(booking);
        session.CloseAdvances("Khách đã hủy suất giao lưu.", now, userId.Value);

        if (priorities != null)
        {
            var waiting = await BookingPriorityService.OrderAsync(session, priorities, now, cancellationToken);
            if (wasConfirmed && now < session.DeadlineBooking && session.Bookings.Count(b => b.OccupiesSlot()) < session.MaxPlayers)
            {
                foreach (var candidate in waiting)
                {
                    if (!await BookingPriorityService.CanPromoteAsync(session, candidate, bookingRepository, cancellationToken, priorities)) continue;
                    candidate.UpdateStatus(BookingStatus.CONFIRMED);
                    candidate.UpdateQueueOrder(0);
                    bookingRepository.Update(candidate);
                    BookingPromotionNotification.Enqueue(session, candidate, notifications, outbox, now);
                    break;
                }
            }
            BookingPriorityService.Reindex(waiting, bookingRepository);
        }
        else if (cancelledQueueOrder > 0)
        {
            var remainingWaiting = session.Bookings
                .Where(b => b.Status == BookingStatus.WAITING && b.QueueOrder > cancelledQueueOrder && b.Id != booking.Id)
                .ToList();

            foreach (var remaining in remainingWaiting)
            {
                remaining.UpdateQueueOrder(Math.Max(1, remaining.QueueOrder - 1));
                bookingRepository.Update(remaining);
            }
        }

        RecruitmentRules.Synchronize(session, now);

        return Result.Success();
    }
}
