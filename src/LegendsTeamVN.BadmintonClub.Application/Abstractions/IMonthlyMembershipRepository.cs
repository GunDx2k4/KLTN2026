using LegendsTeamVN.BadmintonClub.Domain.Entities;

namespace LegendsTeamVN.BadmintonClub.Application.Abstractions;

public interface IMonthlyMembershipRepository
{
    Task<ClubGroup?> FindActiveClubAsync(Guid groupId, CancellationToken ct);
    Task<GroupFeeRule?> FindCurrentFeeRuleAsync(Guid groupId, CancellationToken ct);
    Task<GroupMember?> FindUpgradeMemberAsync(Guid groupId, Guid userId, CancellationToken ct);
    Task<GroupMember?> FindUpgradeRequestAsync(Guid groupId, Guid requestId, CancellationToken ct);
    Task<IReadOnlyList<GroupMember>> ListPendingUpgradeMembersAsync(Guid groupId, int skip, int take, CancellationToken ct);
    Task<int> CountCompletedAttendanceAsync(Guid groupId, Guid userId, DateTime start, DateTime now, CancellationToken ct);
    Task<bool> LockIdentityAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> GetReviewerIdsAsync(Guid groupId, CancellationToken ct);
}








