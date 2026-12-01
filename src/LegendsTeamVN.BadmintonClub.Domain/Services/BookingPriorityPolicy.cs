using LegendsTeamVN.BadmintonClub.Domain.Entities;

namespace LegendsTeamVN.BadmintonClub.Domain.Services;

public static class BookingPriorityPolicy
{
    public static bool IsVip(GroupMember? member, MonthlyContribution? contribution, Guid groupId, Guid userId, DateTime utcNow) =>
        EffectiveMonthlyMembershipPolicy.IsEffectiveAt(member, contribution, groupId, userId, utcNow);
}
