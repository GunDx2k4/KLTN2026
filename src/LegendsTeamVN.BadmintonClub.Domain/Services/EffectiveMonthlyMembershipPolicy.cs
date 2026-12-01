using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;

namespace LegendsTeamVN.BadmintonClub.Domain.Services;

public static class EffectiveMonthlyMembershipPolicy
{
    public static bool IsEffectiveAt(GroupMember? member, MonthlyContribution? contribution, Guid groupId, Guid userId, DateTime utcNow)
    {
        if (utcNow.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Thời điểm phải sử dụng UTC.", nameof(utcNow));
        return member is not null && !member.IsDeleted && member.GroupId == groupId && member.UserId == userId &&
            member.Status == ClubMemberStatus.ACTIVE && member.MemberType == "MONTHLY" &&
            member.MonthlyExpiryDate.HasValue && member.MonthlyExpiryDate.Value >= utcNow &&
            contribution is not null && !contribution.IsDeleted && contribution.GroupId == groupId &&
            contribution.UserId == userId && contribution.Status == MonthlyContributionStatus.PAID &&
            contribution.PaidAt.HasValue && contribution.PaidAt.Value <= utcNow &&
            contribution.ContributionMonth == MonthlyContribution.CurrentMonth(utcNow);
    }
}
