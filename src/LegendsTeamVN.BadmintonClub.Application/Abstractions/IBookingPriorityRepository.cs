namespace LegendsTeamVN.BadmintonClub.Application.Abstractions;

public interface IBookingPriorityRepository
{
    Task<IReadOnlyDictionary<Guid, int>> GetRanksAsync(Guid groupId, IReadOnlyCollection<Guid> userIds, DateTime utcNow, CancellationToken cancellationToken);
}
