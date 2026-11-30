using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.UnitTests.Domain.Sessions;

public sealed class BookingPriorityTests
{
    [Fact]
    public void VipRequiresCurrentPaidContributionAndActiveMonthlyMembership()
    {
        var now = new DateTime(2026, 11, 15, 8, 0, 0, DateTimeKind.Utc);
        var member = new GroupMember(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        typeof(GroupMember).GetProperty(nameof(GroupMember.JoinedAt))!.SetValue(member, now.AddMonths(-2));
        typeof(GroupMember).GetProperty(nameof(GroupMember.MonthlyMembershipSince))!.SetValue(member, now.AddMonths(-2));
        member.UpdateMemberType("MONTHLY", now.AddMonths(2));
        var contribution = MonthlyContribution.Issue(member, new GroupFeeRule(member.GroupId, monthlyFee: 300000m),
            (short)Gender.Male, MonthlyContribution.CurrentMonth(now), Guid.NewGuid(), now).Value;

        Assert.False(BookingPriorityPolicy.IsVip(member, null, member.GroupId, member.UserId, now));
        Assert.False(BookingPriorityPolicy.IsVip(member, contribution, member.GroupId, member.UserId, now));
        Assert.True(contribution.ConfirmCollection(member, 300000m, Guid.NewGuid(), now).IsSuccess);
        Assert.True(BookingPriorityPolicy.IsVip(member, contribution, member.GroupId, member.UserId, now));
        Assert.False(BookingPriorityPolicy.IsVip(member, contribution, Guid.NewGuid(), member.UserId, now));
        Assert.False(BookingPriorityPolicy.IsVip(member, contribution, member.GroupId, member.UserId, now.AddMonths(1)));
        member.UpdateStatus(ClubMemberStatus.LEAVED);
        Assert.False(BookingPriorityPolicy.IsVip(member, contribution, member.GroupId, member.UserId, now));
    }
}
