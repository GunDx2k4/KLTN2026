using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Persistence.Seeders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Reputation;

public sealed class ReputationDemoSeedTests
{
    [ReputationIntegrationFact]
    public async Task NewDemoClubIncludesTraceableReputationAndSessionReviews()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        await using var db = fixture.Open();
        foreach (var name in new[] { "admin", "user1", "user2", "user3", "user4", "user5", "user6", "user7", "user8" })
            db.AppUsers.Add(new AppUser(Guid.NewGuid(), name, $"{name}@l7ungdz.id.vn"));
        await db.SaveChangesAsync();
        var seeder = new BadmintonDemoDataSeeder(db, NullLogger<BadmintonDemoDataSeeder>.Instance);
        await seeder.SeedAsync();
        await seeder.SeedAsync();
        db.ChangeTracker.Clear();
        var group = await db.ClubGroups.SingleAsync(g => g.Code == "CLB-CAUGIAY");
        var session = await db.BadmintonSessions.Include(s => s.Bookings).Include(s => s.Fees)
            .SingleAsync(s => s.GroupId == group.Id && s.Title == "Buổi mẫu đánh giá uy tín");
        Assert.Equal(ReputationProcessingStatus.Finalized, session.ReputationProcessingStatus);
        Assert.Equal(2, session.Bookings.Count(b => b.ReputationReviewEligible && b.ReputationComputedAt.HasValue));
        Assert.Equal(-20m, session.Bookings.Single(b => b.Status == BookingStatus.NO_SHOW).ReputationRawDelta);
        Assert.Equal(2, await db.GroupReviews.CountAsync(r => r.SessionId == session.Id));
        Assert.NotNull(group.QualitySummary);
        var ids = session.Bookings.Select(b => b.UserId).ToArray();
        Assert.Equal(3, await db.AppUsers.CountAsync(u => ids.Contains(u.Id) && u.ReputationComputedAt.HasValue));
    }
}
