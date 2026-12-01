using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using LegendsTeamVN.BadmintonClub.Domain.Exceptions;

namespace LegendsTeamVN.BadmintonClub.Persistence.Repositories;

public sealed class MonthlyMembershipRepository(BadmintonDbContext db, IGroupAuthorizationService authorization) : IMonthlyMembershipRepository
{
    public Task<ClubGroup?> FindActiveClubAsync(Guid groupId, CancellationToken ct) =>
        db.ClubGroups.SingleOrDefaultAsync(g => g.Id == groupId && g.IsActive && !g.IsDeleted, ct);

    public Task<GroupFeeRule?> FindCurrentFeeRuleAsync(Guid groupId, CancellationToken ct) =>
        db.GroupFeeRules.AsNoTracking().Where(r => r.GroupId == groupId)
            .OrderByDescending(r => r.AppliedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);

    public Task<GroupMember?> FindUpgradeMemberAsync(Guid groupId, Guid userId, CancellationToken ct) =>
        db.GroupMembers.AsNoTracking().Include(m => m.User).SingleOrDefaultAsync(m =>
            m.GroupId == groupId && m.UserId == userId && !m.IsDeleted && m.Group.IsActive && !m.Group.IsDeleted, ct);

    public Task<GroupMember?> FindUpgradeRequestAsync(Guid groupId, Guid requestId, CancellationToken ct) =>
        db.GroupMembers.AsNoTracking().Include(m => m.User).SingleOrDefaultAsync(m =>
            m.GroupId == groupId && m.MonthlyUpgradeRequestId == requestId && !m.IsDeleted &&
            m.Group.IsActive && !m.Group.IsDeleted, ct);

    public async Task<IReadOnlyList<GroupMember>> ListPendingUpgradeMembersAsync(Guid groupId, int skip, int take, CancellationToken ct) =>
        await db.GroupMembers.AsNoTracking().Include(m => m.User).Where(m => m.GroupId == groupId && !m.IsDeleted &&
                (m.MonthlyUpgradeStatus == MonthlyUpgradeDecision.Pending ||
                 m.MonthlyUpgradeStatus == MonthlyUpgradeDecision.DowngradePending ||
                 m.MonthlyUpgradeStatus == MonthlyUpgradeDecision.DowngradePendingAfterUpgrade) && m.Status == ClubMemberStatus.ACTIVE)
            .OrderBy(m => m.MonthlyUpgradeRequestedAt).ThenBy(m => m.Id).Skip(skip).Take(take).ToListAsync(ct);

    public Task<int> CountCompletedAttendanceAsync(Guid groupId, Guid userId, DateTime start, DateTime now, CancellationToken ct) =>
        db.SessionBookings.Where(b => !b.IsDeleted && b.UserId == userId && b.Status == BookingStatus.CHECKED_IN &&
                !b.Session.IsDeleted && b.Session.GroupId == groupId && b.Session.Status == SessionStatus.COMPLETED &&
                b.Session.AttendanceCompletedAt != null && b.Session.AttendanceCompletedAt <= now &&
                b.Session.EndTime <= now && b.Session.StartTime >= start)
            .Select(b => b.SessionId).Distinct().CountAsync(ct);
    public async Task<bool> LockIdentityAsync(Guid userId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Khóa tài khoản cần transaction.");
        try
        {
            var rows = await db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM "Identity"."AppUsers" WHERE "Id" = {userId} FOR SHARE""").ToListAsync(ct);
            return rows.Count == 1;
        }
        catch (PostgresException ex) when (ex.SqlState is "55P03" or "40P01" or "40001")
        {
            throw new LedgerWriteConflictException("MonthlyMembership.Busy", "Tài khoản đang được cập nhật, vui lòng thử lại.", ex);
        }
    }
    public async Task<IReadOnlyList<Guid>> GetReviewerIdsAsync(Guid groupId, CancellationToken ct)
    {
        var candidates = await db.GroupMembers.Where(m => m.GroupId == groupId && !m.IsDeleted && m.Status == ClubMemberStatus.ACTIVE &&
            !m.User.IsDeleted && m.User.IsActive && !m.RoleEntity.IsDeleted && m.RoleEntity.GroupId == groupId)
            .Select(m => m.UserId).Distinct().ToListAsync(ct);
        var reviewers = new List<Guid>();
        foreach (var userId in candidates)
            if (await authorization.HasCurrentPermissionAsync(userId, groupId, LegendsTeamVN.BadmintonClub.Domain.Constants.GroupPermissions.Member.RoleManage, ct))
                reviewers.Add(userId);
        return reviewers;
    }
}
