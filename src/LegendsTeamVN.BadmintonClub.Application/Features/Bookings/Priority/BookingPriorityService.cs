using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

public static class BookingPriorityService
{
    public static async Task<List<SessionBooking>> OrderAsync(BadmintonSession session, IBookingPriorityRepository priorities, DateTime now, CancellationToken ct)
    {
        var waiting = session.Bookings.Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING).ToList();
        if (waiting.Count == 0) return waiting;
        var ranks = await priorities.GetRanksAsync(session.GroupId, waiting.Select(b => b.UserId).ToArray(), now, ct);
        return waiting.OrderBy(b => ranks.GetValueOrDefault(b.UserId, 2)).ThenBy(b => b.QueueEnteredAt).ThenBy(b => b.Id).ToList();
    }

    public static async Task<bool> CanPromoteAsync(BadmintonSession session, SessionBooking booking, IBookingRepository bookings, CancellationToken ct, IBookingPriorityRepository? priorities = null)
        => await GetIneligibilityAsync(session, booking, bookings, ct, priorities) is null;

    public static async Task<string?> GetIneligibilityAsync(BadmintonSession session, SessionBooking booking, IBookingRepository bookings, CancellationToken ct, IBookingPriorityRepository? priorities = null)
    {
        if (session.IsEarlyBooking(DateTime.UtcNow))
        {
            if (priorities is null) throw new InvalidOperationException("Thiếu dịch vụ kiểm tra hội viên ưu tiên.");
            var ranks = await priorities.GetRanksAsync(session.GroupId, [booking.UserId], DateTime.UtcNow, ct);
            if (ranks.GetValueOrDefault(booking.UserId, 2) != 0) return "Buổi đang ưu tiên hội viên tháng.";
        }
        if (booking.RecruitmentId is Guid recruitmentId)
        {
            var recruitment = session.Recruitments.FirstOrDefault(r => r.Id == recruitmentId && !r.IsDeleted);
            if (recruitment is null || recruitment.Status == RecruitmentStatus.EXPIRED ||
                session.Bookings.Count(b => !b.IsDeleted && b.RecruitmentId == recruitmentId && b.OccupiesSlot()) >= recruitment.SlotsNeeded)
                return "Suất của bài tuyển không còn khả dụng.";
        }
        return await bookings.HasOverlappingBookingAsync(booking.UserId, session.StartTime, session.EndTime, session.Id, ct)
            ? "Người chơi có lịch trùng với buổi khác." : null;
    }

    public static void Reindex(IEnumerable<SessionBooking> waiting, IBookingRepository bookings)
    {
        var order = 0;
        foreach (var booking in waiting.Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING))
        {
            booking.UpdateQueueOrder(++order);
        }
    }
}
