using FluentAssertions;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Tests.Common;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Persistence.Seeders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Clubs;

public class BadmintonDemoDataSeederTests
{
    [Fact]
    public async Task Seeders_ShouldPopulateUpToDateDomainDataAndRemainIdempotent()
    {
        using var db = TestDbContextFactory.Create();
        var authService = Substitute.For<IGroupAuthorizationService>();
        var permissionSeeder = new GroupPermissionSeeder(db, authService, NullLogger<GroupPermissionSeeder>.Instance);

        await permissionSeeder.SeedAsync();

        var names = new[] { "admin", "user1", "user2", "user3", "user4", "user5", "user6", "user7", "user8" };
        foreach (var name in names)
        {
            var gender = name is "user2" or "user6" or "user8" ? (short)2 : (short)1;
            var user = AppUser.CreateStandard(Guid.NewGuid(), name, $"{name}@l7ungdz.id.vn", null, gender, SkillLevel.TB);
            user.UpdateLocation(21.03m, 105.82m);
            db.AppUsers.Add(user);
        }
        await db.SaveChangesAsync();

        var demoSeeder = new BadmintonDemoDataSeeder(db, NullLogger<BadmintonDemoDataSeeder>.Instance);
        await demoSeeder.SeedAsync();
        await demoSeeder.SeedAsync();

        db.ChangeTracker.Clear();

        var clubs = await db.ClubGroups.ToListAsync();
        clubs.Should().HaveCount(6);

        var bankAccounts = await db.GroupBankAccounts.ToListAsync();
        bankAccounts.Should().BeEmpty();

        var monthlySince = new DateTime(2026, 11, 30, 17, 0, 0, DateTimeKind.Utc);
        var monthlyMembers = await db.GroupMembers.Where(m => m.MemberType == "MONTHLY").ToListAsync();
        monthlyMembers.Should().OnlyContain(m => m.MonthlyMembershipSince == monthlySince && m.JoinedAt < monthlySince);
        var latestSeededMonth = new[] { new DateOnly(2026, 12, 1), MonthlyContribution.CurrentMonth(DateTime.UtcNow) }.Max();
        var latestExpiry = MonthlyContribution.PeriodEndUtc(latestSeededMonth);
        monthlyMembers.Should().OnlyContain(m => m.MonthlyExpiryDate.HasValue && m.MonthlyExpiryDate.Value <= latestExpiry);
        var joinedBeforeClub = await db.GroupMembers.AnyAsync(m => m.JoinedAt < m.Group.CreatedAt);
        joinedBeforeClub.Should().BeFalse();

        var feeRules = await db.GroupFeeRules.ToListAsync();
        feeRules.Should().HaveCount(6);
        feeRules.Should().Contain(r => r.FeeMode == FeeMode.DYNAMIC);
        feeRules.Should().Contain(r => r.FeeMode == FeeMode.FIXED);

        var contributions = await db.MonthlyContributions.ToListAsync();
        contributions.Should().Contain(c => c.Status == MonthlyContributionStatus.PAID);
        contributions.Should().Contain(c => c.Status == MonthlyContributionStatus.UNPAID);

        var sessions = await db.BadmintonSessions
            .Include(s => s.Fees)
            .Include(s => s.Bookings)
            .Include(s => s.Recruitments)
            .ToListAsync();

        var matches = await db.SessionMatches
            .Select(m => new { m.SessionId, m.Status })
            .ToListAsync();

        sessions.Should().Contain(s => s.Status == SessionStatus.COMPLETED && s.PublishedPreviewId.HasValue && s.Fees.Any(f => f.IsPublished));
        sessions.Should().Contain(s => s.Status == SessionStatus.CALCULATED && s.Fees.Any(f => f.PaymentStatus == PaymentStatus.UNPAID));
        sessions.Should().Contain(s => s.Status == SessionStatus.PLAYING && s.RotationStartedAt.HasValue && matches.Any(m => m.SessionId == s.Id && m.Status == MatchStatus.PLAYING));
        sessions.Should().Contain(s => s.Status == SessionStatus.OPEN && s.EarlyBookingEnabled && s.StartTime > DateTime.UtcNow);
        sessions.Should().Contain(s => s.Status == SessionStatus.OPEN && s.MinimumPlayers.HasValue && s.StartTime > DateTime.UtcNow);
        sessions.Should().Contain(s => s.Status == SessionStatus.OPEN && s.Bookings.Any(b => b.Status == BookingStatus.WAITING));
        sessions.Should().Contain(s => s.Status == SessionStatus.OPEN && s.Recruitments.Any(r => r.Status == RecruitmentStatus.ACTIVE));
        sessions.Should().Contain(s => s.Title == "Buổi mẫu đánh giá uy tín" && s.ReputationProcessingStatus == ReputationProcessingStatus.Finalized);
        sessions.SelectMany(s => s.Bookings.Select(b => new { s.DeadlineBooking, b.BookedAt, b.CheckinAt }))
            .Should().OnlyContain(b => b.BookedAt <= b.DeadlineBooking && (!b.CheckinAt.HasValue || b.BookedAt <= b.CheckinAt));
        sessions.Where(s => s.PublishedAt.HasValue)
            .Should().OnlyContain(s => s.PublishedFeeRuleAppliedAt <= s.StartTime && s.PublishedAt >= s.EndTime);
        var completedIds = sessions.Where(s => s.Status == SessionStatus.COMPLETED).Select(s => s.Id).ToArray();
        sessions.Where(s => completedIds.Contains(s.Id)).Should().OnlyContain(s => s.ReputationProcessingStatus == ReputationProcessingStatus.Finalized);
        var reviewedSessions = await db.GroupReviews.Where(r => r.SessionId.HasValue).Select(r => r.SessionId!.Value).Distinct().ToListAsync();
        reviewedSessions.Should().BeEquivalentTo(completedIds);

        var deputyRoles = await db.GroupRoles
            .Include(r => r.RolePermissions)
            .Where(r => r.RoleName == "Phó nhóm")
            .ToListAsync();
        deputyRoles.Should().NotBeEmpty();
        var roleManagePermId = await db.GroupPermissions
            .Where(p => p.PermissionCode == GroupPermissions.Member.RoleManage)
            .Select(p => p.Id)
            .SingleAsync();
        deputyRoles.All(r => r.RolePermissions.Count == GroupPermissions.TotalCount - 1 && r.RolePermissions.All(rp => rp.PermissionId != roleManagePermId)).Should().BeTrue();
    }
}
