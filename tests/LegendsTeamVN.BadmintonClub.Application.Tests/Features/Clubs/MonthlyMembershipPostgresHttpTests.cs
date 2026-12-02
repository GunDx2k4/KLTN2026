using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Extensions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Ledger.Responses;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Clubs.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Application.Features.Clubs.MonthlyMembership;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Infrastructure.DependencyInjection.Extensions;
using LegendsTeamVN.BadmintonClub.Persistence;
using LegendsTeamVN.BadmintonClub.Persistence.DependencyInjection.Extensions;
using LegendsTeamVN.BadmintonClub.Presentation.Endpoints;
using LegendsTeamVN.Core.Application.Caching;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Identity.Data;
using LegendsTeamVN.Core.Identity.Services;
using LegendsTeamVN.Core.Utilities.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using NSubstitute;
using Xunit;
using IdentityUser = LegendsTeamVN.Core.Identity.Entities.AppUser;
using IdentityRole = LegendsTeamVN.Core.Identity.Entities.AppRole;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Clubs;

public sealed class MonthlyMembershipPostgresFactAttribute : FactAttribute
{
    public MonthlyMembershipPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAVE1_TEST_POSTGRES"))) Skip = "Cần PostgreSQL sandbox Wave 1 riêng.";
    }
}

public sealed class MonthlyMembershipPostgresHttpTests
{
    [MonthlyMembershipPostgresFact]
    public async Task BothFlowsPreserveFinancialAndConcurrencyInvariants()
    {
        var connection = Environment.GetEnvironmentVariable("WAVE1_TEST_POSTGRES")!;
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (settings.Host is not ("127.0.0.1" or "localhost") || settings.Database is not ("wave1test" or "wave1test_v2"))
            throw new InvalidOperationException("Chỉ chấp nhận database wave1test hoặc wave1test_v2 trên localhost.");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        LegendsTeamVN.Core.Presentation.DependencyInjection.Extensions.ServiceCollectionExtensions.AddCorePresentation(builder.Services);
        LegendsTeamVN.Core.Presentation.DependencyInjection.Extensions.SwaggerExtensions.AddCoreSwagger(builder.Services);
        LegendsTeamVN.BadmintonClub.Presentation.DependencyInjection.Extensions.ServiceCollectionExtensions.AddPresentation(builder.Services);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddApplication();
        var clock = new TestClock { Now = DateTime.UtcNow };
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.Configure<LedgerOptions>(o => { o.Enabled = true; o.WritesEnabled = true; });
        var ledgerLock = Substitute.For<ILedgerLock>();
        ledgerLock.AcquireAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(_ => (IAsyncDisposable?)new EmptyLease());
        builder.Services.AddSingleton(ledgerLock);
        var fault = new OutboxFault();
        builder.Services.AddPersistence(new ConnectionStringsOptions { Database = connection, MigrationsAssembly = "LegendsTeamVN.BadmintonClub.Migrator" });
        builder.Services.AddDbContext<BadmintonDbContext>((_, options) => options.AddInterceptors(fault));
        builder.Services.AddDbContext<AppIdentityDbContext>(o => o.UseNpgsql(connection,
            p => p.MigrationsAssembly("LegendsTeamVN.BadmintonClub.Migrator")));
        builder.Services.AddIdentity<IdentityUser, IdentityRole>().AddEntityFrameworkStores<AppIdentityDbContext>();
        builder.Services.AddScoped<IUserManagerService, UserManagerService>();
        builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
        builder.Services.AddSingleton(Substitute.For<ICacheService>());
        builder.Services.AddSessionOperationsAuthentication(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Jwt:Issuer"] = "wave1-tests", ["Jwt:Audience"] = "wave1-tests", ["Jwt:SecretKey"] = new string('w', 64) }).Build());
        builder.Services.AddAuthentication(o => { o.DefaultAuthenticateScheme = "SessionOperationsBearer"; o.DefaultChallengeScheme = "SessionOperationsBearer"; });
        await using var app = builder.Build();
        var host = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var identity = scope.ServiceProvider.GetRequiredService<AppIdentityDbContext>();
            await identity.Database.MigrateAsync();
            await db.Database.MigrateAsync();
            if (settings.Database == "wave1test_v2")
                Assert.True(await db.Database.SqlQuery<bool>($"""
                    SELECT (to_regclass('monthly_membership_policy') IS NULL
                        AND to_regclass('monthly_membership_upgrade') IS NULL
                        AND to_regclass('monthly_membership_upgrade_audit') IS NULL
                        AND to_regclass('monthly_membership_period') IS NULL) AS "Value"
                    """).SingleAsync());
            foreach (var userId in new[] { host, first, second })
                identity.Users.Add(new IdentityUser { Id = userId, UserName = userId.ToString(),
                    NormalizedUserName = userId.ToString().ToUpperInvariant(), SecurityStamp = Guid.NewGuid().ToString() });
            await identity.SaveChangesAsync();
            db.AppUsers.AddRange(new AppUser(host, "Người duyệt"), new AppUser(first, "Thành viên một"), new AppUser(second, "Thành viên hai"));
            await db.SaveChangesAsync();
        }

        app.UseExceptionHandler(); new ClubEndpoint().MapEndpoint(app); new LedgerEndpoint().MapEndpoint(app);
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization(); app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        string TokenFor(Guid id)
        {
            var jwt = new JwtSecurityToken("wave1-tests", "wave1-tests", [new Claim("sub", id.ToString())], expires: DateTime.UtcNow.AddMinutes(10),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('w', 64))), SecurityAlgorithms.HmacSha256));
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }
        void Login(Guid id) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor(id));
        var v2Group = new ClubGroup("V2 sandbox", isActive: true);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var role = new GroupRole(v2Group.Id, "Host");
            var participantRole = new GroupRole(v2Group.Id, "Thành viên");
            var ledgerPermission = await db.GroupPermissions.SingleOrDefaultAsync(p => p.PermissionCode == GroupPermissions.Finance.LedgerManage);
            if (ledgerPermission is null)
            {
                ledgerPermission = new GroupPermission(GroupPermissions.Finance.LedgerManage, "Quản lý sổ quỹ", ModuleGroup.FINANCE);
                db.GroupPermissions.Add(ledgerPermission);
            }
            role.RolePermissions.Add(new RolePermission(role.Id, ledgerPermission.Id));
            db.ClubGroups.Add(v2Group);
            db.GroupRoles.AddRange(role, participantRole);
            db.GroupFeeRules.Add(new GroupFeeRule(v2Group.Id, monthlyFee: 300000m));
            db.GroupMembers.AddRange(new GroupMember(v2Group.Id, host, role.Id, "DAILY"),
                new GroupMember(v2Group.Id, first, participantRole.Id, "DAILY"),
                new GroupMember(v2Group.Id, second, participantRole.Id, "DAILY"));
            await db.SaveChangesAsync();
        }
        var v2 = $"/api/v1/clubs/{v2Group.Id}/monthly-membership/v2";
        Login(host);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(-1, 0))).StatusCode);
        var policyV2 = await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(80, 1));
        Assert.True(policyV2.IsSuccessStatusCode, await policyV2.Content.ReadAsStringAsync());
        var oldFeePlanPath = $"/api/v1/clubs/{v2Group.Id}/members/{second}/fee-plan";
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PutAsJsonAsync(oldFeePlanPath, new { memberType = "MONTHLY" })).StatusCode);
        Login(first);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(null, null))).StatusCode);
        var conditions = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!;
        Assert.False(conditions.CanManagePlan);
        Assert.Equal(100m, conditions.Reputation);
        Assert.True(conditions.ReputationMet);
        Assert.Contains("AttendanceBelowMinimum", conditions.Blockers);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(v2 + "/requests", null)).StatusCode);
        Login(host);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(90, null))).StatusCode);
        var defaultScoreConditions = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + $"/conditions?userId={first}"))!;
        Assert.Equal(100m, defaultScoreConditions.Reputation);
        Assert.True(defaultScoreConditions.ReputationMet);
        Assert.Null(defaultScoreConditions.AttendanceMet);
        Assert.True(defaultScoreConditions.CanUpgrade);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(null, null))).StatusCode);
        Login(first);
        fault.Enabled = true;
        var failedRequest = await client.PostAsync(v2 + "/requests", null);
        fault.Enabled = false;
        Assert.Equal(HttpStatusCode.InternalServerError, failedRequest.StatusCode);
        Assert.Null((await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!.RequestId);
        var concurrentRequests = await Task.WhenAll(client.PostAsync(v2 + "/requests", null), client.PostAsync(v2 + "/requests", null));
        foreach (var response in concurrentRequests)
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var requestIdV2 = await concurrentRequests[0].Content.ReadFromJsonAsync<Guid>();
        Assert.Equal(requestIdV2, await concurrentRequests[1].Content.ReadFromJsonAsync<Guid>());
        Login(host);
        Assert.Equal(requestIdV2, Assert.Single((await client.GetFromJsonAsync<MonthlyUpgradeQueue>(v2 + "/requests"))!.Items).RequestId);
        var approveV2 = new ClubEndpoint.MonthlyUpgradeAction(requestIdV2, true, null);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<AppIdentityDbContext>();
            var account = await identity.Users.SingleAsync(u => u.Id == first);
            account.LockoutEnd = clock.GetUtcNow().AddMinutes(10);
            await identity.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade", approveV2)).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<AppIdentityDbContext>();
            var account = await identity.Users.SingleAsync(u => u.Id == first);
            account.LockoutEnd = null;
            await identity.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(80, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade", approveV2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(v2 + "/policy", new MonthlyUpgradeThresholds(null, null))).StatusCode);
        var reviewsV2 = await Task.WhenAll(
            client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade", approveV2),
            client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade", approveV2));
        foreach (var reviewV2 in reviewsV2)
            Assert.True(reviewV2.IsSuccessStatusCode, await reviewV2.Content.ReadAsStringAsync());
        Login(second);
        var submittedV2 = await client.PostAsync(v2 + "/requests", null);
        Assert.True(submittedV2.IsSuccessStatusCode, await submittedV2.Content.ReadAsStringAsync());
        var rejectedId = await submittedV2.Content.ReadFromJsonAsync<Guid>();
        Login(host);
        var rejection = await client.PostAsJsonAsync(v2 + $"/members/{second}/upgrade",
            new ClubEndpoint.MonthlyUpgradeAction(rejectedId, false, "Chưa phù hợp ở thời điểm này."));
        Assert.True(rejection.IsSuccessStatusCode, await rejection.Content.ReadAsStringAsync());
        Login(second);
        var replacement = await client.PostAsync(v2 + "/requests", null);
        Assert.True(replacement.IsSuccessStatusCode, await replacement.Content.ReadAsStringAsync());
        var newId = await replacement.Content.ReadFromJsonAsync<Guid>();
        Assert.NotEqual(rejectedId, newId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(v2 + $"/requests/{rejectedId}")).StatusCode);
        Login(host);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(v2 + $"/members/{second}/upgrade",
            new ClubEndpoint.MonthlyUpgradeAction(rejectedId, true, null))).StatusCode);
        var directV2 = await client.PostAsJsonAsync(v2 + $"/members/{second}/upgrade", new ClubEndpoint.MonthlyUpgradeAction(null, true, null));
        Assert.True(directV2.IsSuccessStatusCode, await directV2.Content.ReadAsStringAsync());
        Assert.Equal(newId, await directV2.Content.ReadFromJsonAsync<Guid>());
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var promoted = await db.GroupMembers.SingleAsync(m => m.GroupId == v2Group.Id && m.UserId == first);
            Assert.Equal("MONTHLY", promoted.MemberType);
            Assert.Null(promoted.MonthlyExpiryDate);
            Assert.False(BookingPriorityPolicy.IsVip(promoted, null, v2Group.Id, first, clock.Now));
            Assert.Equal(PriceType.DAILY_MEMBER, SettlementAllocationEngine.ResolvePriceType(promoted, clock.Now).Value);
            var upcoming = new BadmintonSession(v2Group.Id, "Kiểm tra cọc V2", clock.Now.AddHours(2),
                clock.Now.AddHours(4), "Sân", courtCount: 1);
            var fixedFee = new GroupFeeRule(v2Group.Id, FeeMode.FIXED, dailyMemberFee: 50000m);
            Assert.Equal(50000m, upcoming.QuoteAdvance(fixedFee, promoted, (short)Gender.Male));
            Assert.False(await db.MonthlyContributions.AnyAsync(c => c.GroupId == v2Group.Id));
            var expected = new[]
            {
                (RequestId: requestIdV2, RecipientId: host, Reviewer: true, Title: "Có yêu cầu nâng hội viên tháng"),
                (RequestId: requestIdV2, RecipientId: first, Reviewer: false, Title: "Đã nâng lên hội viên tháng"),
                (RequestId: rejectedId, RecipientId: host, Reviewer: true, Title: "Có yêu cầu nâng hội viên tháng"),
                (RequestId: rejectedId, RecipientId: second, Reviewer: false, Title: "Yêu cầu nâng hội viên tháng bị từ chối"),
                (RequestId: newId, RecipientId: host, Reviewer: true, Title: "Có yêu cầu nâng hội viên tháng"),
                (RequestId: newId, RecipientId: second, Reviewer: false, Title: "Đã nâng lên hội viên tháng")
            };
            var requestIds = expected.Select(item => (Guid?)item.RequestId).Distinct().ToArray();
            var notices = await db.Notifications.Where(n => requestIds.Contains(n.ReferenceId)).ToListAsync();
            var messages = await db.Set<OutboxMessage>().Where(m => m.Kind == MonthlyMembershipPush.Kind).ToListAsync();
            var pushes = messages.Select(m => (m.DestinationId, Payload: JsonSerializer.Deserialize<MonthlyMembershipPush>(m.Payload)!))
                .Where(m => m.Payload.GroupId == v2Group.Id).ToList();
            Assert.Equal(expected.Length, notices.Count);
            Assert.Equal(expected.Length, pushes.Count);
            foreach (var item in expected)
            {
                var notice = Assert.Single(notices, n => n.ReferenceId == item.RequestId && n.UserId == item.RecipientId);
                Assert.Equal("MonthlyMembershipUpgrade", notice.ReferenceType);
                Assert.Equal(item.Title, notice.Title);
                var push = Assert.Single(pushes, m => m.Payload.UpgradeId == item.RequestId && m.DestinationId == item.RecipientId);
                Assert.Equal(item.RecipientId, push.Payload.RecipientId);
                Assert.Equal(item.Reviewer, push.Payload.Reviewer);
                Assert.Equal(item.Title, push.Payload.Title);
                Assert.Equal(notice.Content, push.Payload.Content);
            }
            var previous = await db.GroupMembers.SingleAsync(m => m.GroupId == v2Group.Id && m.UserId == second);
            var rejoined = new GroupMember(v2Group.Id, second, previous.RoleId, "DAILY");
            db.GroupMembers.Remove(previous);
            await db.SaveChangesAsync();
            db.GroupMembers.Add(rejoined);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(v2 + $"/requests/{newId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(v2 + $"/members/{second}/upgrade",
            new ClubEndpoint.MonthlyUpgradeAction(newId, true, null))).StatusCode);

        var directAction = new ClubEndpoint.MonthlyUpgradeAction(null, true, null);
        var direct = await client.PostAsJsonAsync(v2 + $"/members/{second}/upgrade", directAction);
        Assert.True(direct.IsSuccessStatusCode, await direct.Content.ReadAsStringAsync());
        var directId = await direct.Content.ReadFromJsonAsync<Guid>();
        var directRetry = await client.PostAsJsonAsync(v2 + $"/members/{second}/upgrade", directAction);
        Assert.True(directRetry.IsSuccessStatusCode, await directRetry.Content.ReadAsStringAsync());
        Assert.Equal(directId, await directRetry.Content.ReadFromJsonAsync<Guid>());
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var directNotice = await db.Notifications.SingleAsync(n => n.ReferenceId == directId);
            Assert.Equal(second, directNotice.UserId);
            Assert.Equal("Đã nâng lên hội viên tháng", directNotice.Title);
            var directMessages = await db.Set<OutboxMessage>().Where(m => m.Kind == MonthlyMembershipPush.Kind).ToListAsync();
            var directPush = Assert.Single(directMessages.Select(m => JsonSerializer.Deserialize<MonthlyMembershipPush>(m.Payload)!),
                m => m.UpgradeId == directId);
            Assert.Equal(second, directPush.RecipientId);
            Assert.False(directPush.Reviewer);
        }

        var ledger = $"/api/v1/clubs/{v2Group.Id}/ledger/monthly-contributions";
        var downgradeSubmit = v2 + "/requests?downgrade=true";
        var secondPlan = v2 + $"/members/{second}/upgrade";
        Login(second);
        var monthlyDetails = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!;
        Assert.True(monthlyDetails.IsMonthlyMember);
        Assert.True(monthlyDetails.CanDowngrade);
        Assert.Equal(300000m, monthlyDetails.MonthlyFee);
        Assert.Null(monthlyDetails.CurrentMonthAmountDue);
        Assert.False(monthlyDetails.MonthlyBenefitsActive);
        var duplicateDowngrades = await Task.WhenAll(client.PostAsync(downgradeSubmit, null), client.PostAsync(downgradeSubmit, null));
        foreach (var response in duplicateDowngrades) Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var downgradeId = await duplicateDowngrades[0].Content.ReadFromJsonAsync<Guid>();
        Assert.Equal(downgradeId, await duplicateDowngrades[1].Content.ReadFromJsonAsync<Guid>());
        var approveDowngrade = new ClubEndpoint.MonthlyUpgradeAction(downgradeId, true, null, Downgrade: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(secondPlan, approveDowngrade)).StatusCode);
        Login(host);
        var pendingDowngrade = Assert.Single((await client.GetFromJsonAsync<MonthlyUpgradeQueue>(v2 + "/requests"))!.Items);
        Assert.Equal(downgradeId, pendingDowngrade.RequestId);
        Assert.True(pendingDowngrade.IsDowngradeRequest);
        Assert.Equal("Pending", pendingDowngrade.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(secondPlan, approveDowngrade with { Downgrade = false })).StatusCode);
        var rejectDowngrade = approveDowngrade with { Approve = false, Reason = "Xem lại vào cuối tháng." };
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(secondPlan, rejectDowngrade)).StatusCode);
        var rejectedDowngrade = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + $"/requests/{downgradeId}"))!;
        Assert.True(rejectedDowngrade.IsMonthlyMember);
        Assert.True(rejectedDowngrade.IsDowngradeRequest);
        Assert.Equal("Rejected", rejectedDowngrade.Status);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var member = await db.GroupMembers.SingleAsync(m => m.GroupId == v2Group.Id && m.UserId == second && !m.IsDeleted);
            Assert.True(member.AwaitsFirstMonthlyCollection());
            Assert.Equal(PriceType.DAILY_MEMBER, SettlementAllocationEngine.ResolvePriceType(member, clock.Now).Value);
            var notices = await db.Notifications.Where(n => n.ReferenceId == downgradeId).ToListAsync();
            Assert.Equal(2, notices.Count);
            Assert.Contains(notices, n => n.UserId == host && n.Title == "Có yêu cầu hạ xuống gói theo buổi");
            Assert.Contains(notices, n => n.UserId == second && n.Title == "Yêu cầu hạ xuống gói theo buổi bị từ chối");
        }
        Login(second);
        var newDowngrade = await client.PostAsync(downgradeSubmit, null);
        Assert.True(newDowngrade.IsSuccessStatusCode, await newDowngrade.Content.ReadAsStringAsync());
        var newDowngradeId = await newDowngrade.Content.ReadFromJsonAsync<Guid>();
        Login(host);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(secondPlan, approveDowngrade)).StatusCode);
        var reviews = await Task.WhenAll(
            client.PostAsJsonAsync(secondPlan, approveDowngrade with { RequestId = newDowngradeId }),
            client.PostAsJsonAsync(secondPlan, approveDowngrade with { RequestId = newDowngradeId }));
        foreach (var response in reviews) Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var approvedDowngrade = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + $"/requests/{newDowngradeId}"))!;
        Assert.False(approvedDowngrade.IsMonthlyMember);
        Assert.True(approvedDowngrade.IsDowngradeRequest);
        Assert.Equal("Approved", approvedDowngrade.Status);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var notices = await db.Notifications.Where(n => n.ReferenceId == newDowngradeId).ToListAsync();
            Assert.Equal(2, notices.Count);
            Assert.Contains(notices, n => n.UserId == second && n.Title == "Đã chuyển xuống gói theo buổi");
        }

        var currentMonth = MonthlyContribution.CurrentMonth(clock.Now);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(ledger, new { userId = first, contributionMonth = currentMonth })).StatusCode);
        var firstMonth = currentMonth.AddMonths(1);
        clock.Now = firstMonth.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1);
        var issue = await client.PostAsJsonAsync(ledger, new { userId = first, contributionMonth = firstMonth });
        Assert.True(issue.IsSuccessStatusCode, await issue.Content.ReadAsStringAsync());
        var issueData = (await issue.Content.ReadFromJsonAsync<LedgerWriteResponse>())!;
        var firstFeePlan = $"/api/v1/clubs/{v2Group.Id}/members/{first}/fee-plan";
        var firstConditionsPath = v2 + $"/conditions?userId={first}";
        var firstDirectDowngrade = new ClubEndpoint.MonthlyUpgradeAction(null, true, null, Downgrade: true);
        var unpaidDetails = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(firstConditionsPath))!;
        Assert.Equal(300000m, unpaidDetails.CurrentMonthAmountDue);
        Assert.False(unpaidDetails.CanDowngrade);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade", firstDirectDowngrade)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(firstFeePlan, new { memberType = "DAILY" })).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var member = await db.GroupMembers.SingleAsync(m => m.GroupId == v2Group.Id && m.UserId == first);
            var contribution = await db.MonthlyContributions.SingleAsync(c => c.Id == issueData.MonthlyContributionId);
            Assert.False(BookingPriorityPolicy.IsVip(member, contribution, v2Group.Id, first, clock.Now));
        }
        var collectInputs = new { requestId = Guid.NewGuid(), expectedAmount = 300000m };
        var collectPath = $"{ledger}/{issueData.MonthlyContributionId}/collect";
        var collected = await client.PostAsJsonAsync(collectPath, collectInputs);
        Assert.True(collected.IsSuccessStatusCode, await collected.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(collectPath, collectInputs)).StatusCode);
        var paidDetails = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(firstConditionsPath))!;
        Assert.Equal(0m, paidDetails.CurrentMonthAmountDue);
        Assert.True(paidDetails.MonthlyBenefitsActive);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var member = await db.GroupMembers.SingleAsync(m => m.GroupId == v2Group.Id && m.UserId == first);
            var contribution = await db.MonthlyContributions.SingleAsync(c => c.Id == issueData.MonthlyContributionId);
            Assert.True(BookingPriorityPolicy.IsVip(member, contribution, v2Group.Id, first, clock.Now));
            Assert.Equal(1, await db.GroupLedgers.CountAsync(x => x.MonthlyContributionId == contribution.Id));
        }
        var directDown = await client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade", firstDirectDowngrade);
        Assert.True(directDown.IsSuccessStatusCode, await directDown.Content.ReadAsStringAsync());
        var directDownId = await directDown.Content.ReadFromJsonAsync<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(firstFeePlan, new { memberType = "DAILY" })).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BadmintonDbContext>();
            var member = await db.GroupMembers.SingleAsync(m => m.GroupId == v2Group.Id && m.UserId == first);
            Assert.Equal("DAILY", member.MemberType);
            Assert.Null(member.MonthlyExpiryDate);
            Assert.Equal(directDownId, member.MonthlyUpgradeRequestId);
            Assert.Equal(MonthlyContributionStatus.PAID, (await db.MonthlyContributions.SingleAsync(c => c.Id == issueData.MonthlyContributionId)).Status);
            Assert.Equal(1, await db.Notifications.CountAsync(n => n.ReferenceId == directDownId));
        }
        var hostPlan = v2 + $"/members/{host}/upgrade";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(hostPlan, new ClubEndpoint.MonthlyUpgradeAction(null, true, null))).StatusCode);
        var hostMonthlyDetails = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!;
        Assert.True(hostMonthlyDetails.IsMonthlyMember);
        Assert.True(hostMonthlyDetails.CanManagePlan);
        Assert.True(hostMonthlyDetails.CanDowngrade);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(hostPlan, firstDirectDowngrade)).StatusCode);
        var hostDailyDetails = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!;
        Assert.False(hostDailyDetails.IsMonthlyMember);
        Assert.True(hostDailyDetails.IsDowngradeRequest);
        Assert.Equal("Approved", hostDailyDetails.Status);
        Login(first);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade",
            new ClubEndpoint.MonthlyUpgradeAction(null, true, null))).StatusCode);
        var withdrawnRequest = await client.PostAsync(v2 + "/requests", null);
        Assert.True(withdrawnRequest.IsSuccessStatusCode, await withdrawnRequest.Content.ReadAsStringAsync());
        var withdrawnId = await withdrawnRequest.Content.ReadFromJsonAsync<Guid>();
        Assert.True((await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!.CanWithdrawUpgrade);
        Login(host);
        Assert.False((await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + $"/requests/{withdrawnId}"))!.CanWithdrawUpgrade);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(v2 + $"/requests/{withdrawnId}")).StatusCode);
        Login(first);
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync(v2 + $"/requests/{withdrawnId}")).StatusCode);
        var withdrawnDetails = (await client.GetFromJsonAsync<MonthlyUpgradeConditions>(v2 + "/conditions"))!;
        Assert.Equal("Withdrawn", withdrawnDetails.Status);
        Assert.False(withdrawnDetails.IsMonthlyMember);
        Assert.False(withdrawnDetails.CanWithdrawUpgrade);
        Login(host);
        Assert.DoesNotContain((await client.GetFromJsonAsync<MonthlyUpgradeQueue>(v2 + "/requests"))!.Items,
            item => item.RequestId == withdrawnId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(v2 + $"/members/{first}/upgrade",
            new ClubEndpoint.MonthlyUpgradeAction(withdrawnId, true, null))).StatusCode);
        if (Environment.GetEnvironmentVariable("MONTHLY_V2_FLUTTER_HANDOFF") is { Length: > 0 } handoff)
        {
            Assert.Equal("wave1test_v2", settings.Database);
            var ready = System.Text.Json.JsonSerializer.Serialize(new
            {
                baseUrl = client.BaseAddress!.ToString(),
                clubId = v2Group.Id,
                memberToken = TokenFor(first),
                hostToken = TokenFor(host),
                directUserId = second
            });
            await File.WriteAllTextAsync(handoff, ready);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            while (!File.Exists(handoff + ".done")) await Task.Delay(200, timeout.Token);
        }
        await app.StopAsync();
    }
    private sealed class TestClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }
    private sealed class EmptyLease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    private sealed class OutboxFault : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<OutboxMessage>().Any(e => e.State == EntityState.Added))
                throw new InvalidOperationException("Lỗi Outbox sandbox.");
            return ValueTask.FromResult(result);
        }
    }
}


















