using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

public sealed record BookingPromotionPush(Guid SessionId, string Title, string Content, bool RequiresDeposit = false)
{
    public const string Kind = "BookingPromotionPush";
}

public static class BookingPromotionNotification
{
    public static void Enqueue(BadmintonSession session, SessionBooking booking, INotificationRepository? notifications, IOutboxRepository? outbox, DateTime now)
    {
        if (notifications is null || outbox is null) return;
        const string title = "Bạn đã được duyệt vào chơi!";
        var requiresDeposit = session.RequiresBookingDeposit(booking);
        var content = requiresDeposit
            ? $"Bạn đã vào suất chính của buổi \"{session.Title}\". Hãy đóng cọc trước khi điểm danh."
            : $"Bạn đã được duyệt vào danh sách tham gia chính thức cho buổi chơi \"{session.Title}\".";
        notifications.Add(new Notification(booking.UserId, title, content, NotificationType.SESSION, "Session", session.Id));
        outbox.Add(new OutboxMessage(BookingPromotionPush.Kind, booking.UserId,
            JsonSerializer.Serialize(new BookingPromotionPush(session.Id, title, content, requiresDeposit)), now));
    }
}
