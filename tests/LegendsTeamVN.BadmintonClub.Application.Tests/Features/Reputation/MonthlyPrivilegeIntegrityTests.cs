using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Reputation;

public sealed class MonthlyPrivilegeIntegrityTests
{
    [ReputationIntegrationFact]
    public async Task SettlementReadDoesNotCreateMissingFeeRule()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "No fee rule");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Session", now.AddHours(-3), now.AddHours(-1), "Court", courtCount: 1);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, session);
            await seed.SaveChangesAsync();
        }
        await using (var db = fixture.Open())
        {
            var source = await new SessionRepository(db).GetSettlementSourceAsync(session.Id, false);
            Assert.Null(source.Rule);
        }
        await using var verify = fixture.Open();
        Assert.False(await verify.GroupFeeRules.AnyAsync(r => r.GroupId == club.Id));
    }

    [ReputationIntegrationFact]
    public async Task SettlementReadDoesNotInventMonthlyExpiryOrGrantDiscount()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var now = DateTime.UtcNow;
        var club = new ClubGroup(groupName: "Monthly fee");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var role = new GroupRole(club.Id, "Member");
        var member = new GroupMember(club.Id, user.Id, role.Id, "MONTHLY");
        var session = new BadmintonSession(club.Id, "Session", now.AddHours(-3), now.AddHours(-1), "Court", courtCount: 1);
        var booking = new SessionBooking(session.Id, user.Id);
        booking.MarkPresent(user.Id, session.StartTime);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, user, role, member, session, booking, new GroupFeeRule(club.Id, FeeMode.DYNAMIC));
            await seed.SaveChangesAsync();
        }
        await using (var db = fixture.Open())
        {
            var source = await new SessionRepository(db).GetSettlementSourceAsync(session.Id, false);
            Assert.Null(Assert.Single(source.Memberships).MonthlyExpiryDate);
            var result = SettlementAllocationEngine.Calculate(source.Session!, source.Rule!, source.Users,
                source.Memberships, new SettlementCosts(0, 0, 0, 0), [], now);
            Assert.True(result.IsFailure);
            Assert.Equal("Settlement.MonthlyExpiryRequired", result.Error.Code);
        }
        await using var verify = fixture.Open();
        Assert.Null((await verify.GroupMembers.SingleAsync(m => m.Id == member.Id)).MonthlyExpiryDate);
    }
}
