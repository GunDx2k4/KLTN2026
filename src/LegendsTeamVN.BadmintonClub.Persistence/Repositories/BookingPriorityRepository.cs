using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Persistence.Repositories;

public sealed class BookingPriorityRepository(BadmintonDbContext db) : IBookingPriorityRepository
{
    public async Task<IReadOnlyDictionary<Guid, int>> GetRanksAsync(Guid groupId, IReadOnlyCollection<Guid> userIds, DateTime utcNow, CancellationToken cancellationToken)
    {
        var month = MonthlyContribution.CurrentMonth(utcNow);
        var ids = userIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, int>();
        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction is not null)
        {
            await db.MonthlyContributions.FromSqlInterpolated($"SELECT * FROM monthly_contribution WHERE id_group = {groupId} AND user_id = ANY({ids}) AND contribution_month = {month} ORDER BY id_monthly_contribution FOR SHARE")
                .AsNoTracking().ToListAsync(cancellationToken);
            await db.GroupMembers.FromSqlInterpolated($"SELECT * FROM group_member WHERE id_group = {groupId} AND id_user = ANY({ids}) ORDER BY id_member FOR SHARE")
                .AsNoTracking().ToListAsync(cancellationToken);
        }
        var memberships = await (from member in db.GroupMembers.AsNoTracking()
            where member.GroupId == groupId && ids.Contains(member.UserId) && !member.IsDeleted && member.Status == ClubMemberStatus.ACTIVE
            join payment in db.MonthlyContributions.AsNoTracking().Where(c => c.GroupId == groupId && c.ContributionMonth == month && !c.IsDeleted)
                on member.UserId equals payment.UserId into payments
            from payment in payments.DefaultIfEmpty()
            select new { Member = member, Payment = payment }).ToListAsync(cancellationToken);
        var result = ids.ToDictionary(id => id, _ => 2);
        foreach (var entry in memberships)
        {
            var rank = BookingPriorityPolicy.IsVip(entry.Member, entry.Payment, groupId, entry.Member.UserId, utcNow) ? 0 : 1;
            result[entry.Member.UserId] = Math.Min(result[entry.Member.UserId], rank);
        }
        return result;
    }
}
