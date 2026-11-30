namespace LegendsTeamVN.BadmintonClub.Application.Abstractions;

public interface IPublicBookingOpeningRepository
{
    Task<IReadOnlyList<Guid>> FindDueAsync(DateTime now, int limit, CancellationToken ct);
    Task<IReadOnlyList<Guid>> FindRecipientsAsync(Guid sessionId, Guid groupId, CancellationToken ct);
    Task<bool> CanDeliverAsync(Guid sessionId, Guid groupId, Guid userId, int version, DateTime now, CancellationToken ct);
    Task<bool> CanDeliverEarlyAsync(Guid sessionId, Guid groupId, int version, DateTime now, CancellationToken ct);
}
