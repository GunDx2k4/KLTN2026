using FluentAssertions;
using LegendsTeamVN.BadmintonClub.Application.Tests.Common;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Persistence.Services;
using LegendsTeamVN.Core.Application.Caching;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Clubs;

public class TenantPermissionTests
{
    [Fact]
    public async Task HasPermissionAsync_WhenUserIsHostInGroupA_ShouldHaveAllPermissions()
    {
        // Arrange
        using var dbContext = TestDbContextFactory.Create();
        var cacheService = Substitute.For<ICacheService>();
        var logger = Substitute.For<ILogger<GroupAuthorizationService>>();
        var service = new GroupAuthorizationService(dbContext, cacheService, logger);

        var userId = Guid.NewGuid();
        var groupAId = Guid.NewGuid();

        var hostRole = new GroupRole(groupAId, "Host");
        var hostMember = new GroupMember(groupAId, userId, hostRole.Id, status: ClubMemberStatus.ACTIVE);

        dbContext.GroupRoles.Add(hostRole);
        dbContext.GroupMembers.Add(hostMember);
        await dbContext.SaveChangesAsync();

        // Act
        var hasFinancePermission = await service.HasPermissionAsync(userId, groupAId, GroupPermissions.Finance.LedgerView);
        var hasMemberManage = await service.HasPermissionAsync(userId, groupAId, GroupPermissions.Member.RoleManage);

        // Assert
        hasFinancePermission.Should().BeTrue();
        hasMemberManage.Should().BeTrue();
    }

    [Fact]
    public async Task HasPermissionAsync_WhenUserIsRegularMemberInGroupB_ShouldNotHaveAdminOrFinancePermissions()
    {
        // Arrange
        using var dbContext = TestDbContextFactory.Create();
        var cacheService = Substitute.For<ICacheService>();
        var logger = Substitute.For<ILogger<GroupAuthorizationService>>();
        var service = new GroupAuthorizationService(dbContext, cacheService, logger);

        var userId = Guid.NewGuid();
        var groupBId = Guid.NewGuid();

        var memberRole = new GroupRole(groupBId, "Thành viên");
        var regularMember = new GroupMember(groupBId, userId, memberRole.Id, status: ClubMemberStatus.ACTIVE);

        dbContext.GroupRoles.Add(memberRole);
        dbContext.GroupMembers.Add(regularMember);
        await dbContext.SaveChangesAsync();

        // Act: Kiểm tra quyền tài chính / quản trị nâng cao
        var hasFinancePermission = await service.HasPermissionAsync(userId, groupBId, GroupPermissions.Finance.LedgerView);
        var hasRoleManage = await service.HasPermissionAsync(userId, groupBId, GroupPermissions.Member.RoleManage);
        
        // Mọi thành viên ACTIVE vẫn có quyền xem cơ bản (SessionView, MemberView)
        var hasSessionView = await service.HasPermissionAsync(userId, groupBId, GroupPermissions.Operations.SessionView);

        // Assert: Thành viên thường không có quyền tài chính và quản lý vai trò
        hasFinancePermission.Should().BeFalse();
        hasRoleManage.Should().BeFalse();
        hasSessionView.Should().BeTrue();
    }

    [Fact]
    public async Task HasPermissionAsync_WhenSameUserIsInGroupAAsHostAndGroupBAsMember_ShouldHaveDifferentPermissionsPerGroup()
    {
        // Arrange
        using var dbContext = TestDbContextFactory.Create();
        var cacheService = Substitute.For<ICacheService>();
        var logger = Substitute.For<ILogger<GroupAuthorizationService>>();
        var service = new GroupAuthorizationService(dbContext, cacheService, logger);

        var userId = Guid.NewGuid();
        var groupAId = Guid.NewGuid();
        var groupBId = Guid.NewGuid();

        // Trong Nhóm A: User là Host
        var hostRole = new GroupRole(groupAId, "Host");
        var hostMember = new GroupMember(groupAId, userId, hostRole.Id, status: ClubMemberStatus.ACTIVE);

        // Trong Nhóm B: Cùng User đó chỉ là Thành viên thông thường
        var memberRole = new GroupRole(groupBId, "Thành viên");
        var regularMember = new GroupMember(groupBId, userId, memberRole.Id, status: ClubMemberStatus.ACTIVE);

        dbContext.GroupRoles.AddRange(hostRole, memberRole);
        dbContext.GroupMembers.AddRange(hostMember, regularMember);
        await dbContext.SaveChangesAsync();

        // Act & Assert đối với Nhóm A: Có toàn quyền quản trị
        var canManageRolesInGroupA = await service.HasPermissionAsync(userId, groupAId, GroupPermissions.Member.RoleManage);
        var canManageLedgerInGroupA = await service.HasPermissionAsync(userId, groupAId, GroupPermissions.Finance.LedgerManage);
        canManageRolesInGroupA.Should().BeTrue();
        canManageLedgerInGroupA.Should().BeTrue();

        // Act & Assert đối với Nhóm B: Bị từ chối quyền quản trị, chỉ có quyền xem cơ bản
        var canManageRolesInGroupB = await service.HasPermissionAsync(userId, groupBId, GroupPermissions.Member.RoleManage);
        var canManageLedgerInGroupB = await service.HasPermissionAsync(userId, groupBId, GroupPermissions.Finance.LedgerManage);
        var canViewSessionsInGroupB = await service.HasPermissionAsync(userId, groupBId, GroupPermissions.Operations.SessionView);
        canManageRolesInGroupB.Should().BeFalse();
        canManageLedgerInGroupB.Should().BeFalse();
        canViewSessionsInGroupB.Should().BeTrue();
    }
    [Fact]
    public async Task CurrentPermissionIgnoresStaleCacheAndTracksRoleChanges()
    {
        using var db = TestDbContextFactory.Create();
        var cache = Substitute.For<ICacheService>();
        cache.GetAsync<List<string>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<string> { GroupPermissions.Member.RoleManage });
        var service = new GroupAuthorizationService(db, cache, Substitute.For<ILogger<GroupAuthorizationService>>());
        var group = new ClubGroup("Câu lạc bộ", isActive: true);
        var user = new AppUser(Guid.NewGuid(), "Thành viên");
        var role = new GroupRole(group.Id, "Thành viên");
        var member = new GroupMember(group.Id, user.Id, role.Id, "DAILY");
        var permission = new GroupPermission(GroupPermissions.Member.RoleManage, "Quản lý", ModuleGroup.MEMBER);
        db.ClubGroups.Add(group);
        db.AppUsers.Add(user);
        db.GroupRoles.Add(role);
        db.GroupMembers.Add(member);
        db.GroupPermissions.Add(permission);
        await db.SaveChangesAsync();
        Assert.True(await service.HasPermissionAsync(user.Id, group.Id, GroupPermissions.Member.RoleManage));
        Assert.False(await service.HasCurrentPermissionAsync(user.Id, group.Id, GroupPermissions.Member.RoleManage));
        var grant = new RolePermission(role.Id, permission.Id);
        db.RolePermissions.Add(grant);
        await db.SaveChangesAsync();
        Assert.True(await service.HasCurrentPermissionAsync(user.Id, group.Id, GroupPermissions.Member.RoleManage));
        db.RolePermissions.Remove(grant);
        await db.SaveChangesAsync();
        Assert.False(await service.HasCurrentPermissionAsync(user.Id, group.Id, GroupPermissions.Member.RoleManage));
        Assert.True(await service.HasPermissionAsync(user.Id, group.Id, GroupPermissions.Member.RoleManage));
    }
}



