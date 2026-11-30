using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Sessions.EarlyBooking;

public sealed record ProcessPublicBookingOpeningCommand(Guid SessionId) : ICommand;
public sealed record PublicBookingPush(Guid SessionId, Guid GroupId, int Version, string Title, string Content, bool IsEarly = false)
{
    public const string Kind = "PublicBookingPush";
}

public sealed class ProcessPublicBookingOpeningCommandHandler(ISessionRepository sessions, IPublicBookingOpeningRepository openings,
    INotificationRepository notifications, IOutboxRepository outbox, TimeProvider clock) : ICommandHandler<ProcessPublicBookingOpeningCommand>
{
    public async Task<Result> Handle(ProcessPublicBookingOpeningCommand request, CancellationToken ct)
    {
        var session = await sessions.GetAttendanceAsync(request.SessionId, true, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (session is null || session.PublicBookingNotifiedAt.HasValue || session.PublicBookingOpenAt is null || session.PublicBookingOpenAt > now)
            return Result.Success();
        if (!session.IsDeleted && session.Status == SessionStatus.OPEN && session.DeadlineBooking > now)
        {
            const string title = "Buổi chơi đã mở đăng ký";
            var content = $"Buổi chơi \"{session.Title}\" đã mở đăng ký cho các thành viên.";
            var payload = JsonSerializer.Serialize(new PublicBookingPush(session.Id, session.GroupId, session.EarlyBookingVersion, title, content));
            foreach (var userId in await openings.FindRecipientsAsync(session.Id, session.GroupId, ct))
            {
                notifications.Add(new Notification(userId, title, content, NotificationType.SESSION, "Session", session.Id));
                outbox.Add(new OutboxMessage(PublicBookingPush.Kind, userId, payload, now));
            }
        }
        session.MarkPublicBookingNotified(now);
        return Result.Success();
    }
}
