using LegendsTeamVN.BadmintonClub.Application.DTOs.Ledger.Requests;
using System.Data;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Ledger.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Persistence.Repositories;

public sealed class LedgerReadRepository(BadmintonDbContext db, TimeProvider clock) : ILedgerReadRepository
{
    public Task<bool> HasLedgerAsync(Guid clubId, Guid ledgerId, CancellationToken ct) =>
        db.GroupLedgers.AnyAsync(l => l.GroupId == clubId && l.Id == ledgerId && !l.IsDeleted, ct);

    public Task<bool> HasPermissionAsync(Guid clubId, Guid userId, string permission, CancellationToken ct) =>
        db.GroupMembers.AsNoTracking().AnyAsync(m => m.GroupId == clubId && m.UserId == userId &&
            !m.IsDeleted && m.Status == ClubMemberStatus.ACTIVE && (m.MemberType == "MONTHLY" || m.MemberType == "DAILY") &&
            m.User.IsActive && !m.User.IsDeleted && m.Group.IsActive && !m.Group.IsDeleted &&
            m.RoleEntity.GroupId == clubId && !m.RoleEntity.IsDeleted &&
            m.RoleEntity.RolePermissions.Any(r => r.Permission.PermissionCode == permission), ct);

    private IQueryable<GroupLedger> Ledger(Guid clubId) => db.GroupLedgers.AsNoTracking().Where(l => l.GroupId == clubId && !l.IsDeleted);

    private static IQueryable<GroupLedger> Filter(IQueryable<GroupLedger> query, LedgerReadFilter filter)
    {
        if (filter.FromUtc.HasValue) query = query.Where(l => l.CreatedAt >= filter.FromUtc.Value);
        if (filter.ToUtc.HasValue) query = query.Where(l => l.CreatedAt < filter.ToUtc.Value);
        if (filter.Type.HasValue) query = query.Where(l => l.TransactionType == filter.Type.Value);
        if (filter.Category.HasValue) query = query.Where(l => l.Category == filter.Category.Value);
        return query;
    }

    private IQueryable<DebtRow> Debts(Guid clubId, Guid? userId, LedgerReadFilter filter)
    {
        var sessions = db.SessionFees.AsNoTracking().Where(f => !f.IsDeleted && !f.Session.IsDeleted &&
            f.Session.GroupId == clubId && f.IsPublished && f.PaymentStatus == PaymentStatus.UNPAID && f.Amount > 0);
        if (userId.HasValue) sessions = sessions.Where(f => f.UserId == userId.Value);
        var monthly = db.MonthlyContributions.AsNoTracking().Where(m => !m.IsDeleted && m.GroupId == clubId &&
            m.Status == MonthlyContributionStatus.UNPAID);
        if (userId.HasValue) monthly = monthly.Where(m => m.UserId == userId.Value);
        if (filter.FromUtc.HasValue)
        {
            sessions = sessions.Where(f => f.PublishedAt >= filter.FromUtc.Value);
            monthly = monthly.Where(m => m.IssuedAt >= filter.FromUtc.Value);
        }
        if (filter.ToUtc.HasValue)
        {
            sessions = sessions.Where(f => f.PublishedAt < filter.ToUtc.Value);
            monthly = monthly.Where(m => m.IssuedAt < filter.ToUtc.Value);
        }
        if (filter.ContributionMonth.HasValue)
        {
            monthly = monthly.Where(m => m.ContributionMonth == filter.ContributionMonth.Value);
            sessions = sessions.Where(f => false);
        }
        var sessionRows = sessions.Select(f => new DebtRow { DebtType = "SESSION_FEE", SourceId = f.Id, UserId = f.UserId,
            DisplayName = f.User.FullName, SessionId = f.SessionId, ContributionMonth = null, AmountDue = f.Amount });
        var monthRows = from m in monthly join u in db.AppUsers on m.UserId equals u.Id
                        select new DebtRow { DebtType = "MONTHLY_FUND", SourceId = m.Id, UserId = m.UserId, DisplayName = u.FullName,
                            SessionId = null, ContributionMonth = m.ContributionMonth, AmountDue = m.AmountDue };
        return filter.DebtType switch
        {
            "SESSION_FEE" => sessionRows,
            "MONTHLY_FUND" => monthRows,
            _ => sessionRows.Concat(monthRows)
        };
    }

    public async Task<LedgerOverviewResponse> GetOverviewAsync(Guid clubId, LedgerReadFilter filter, CancellationToken ct)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var asOf = clock.GetUtcNow().UtcDateTime;
        var all = Ledger(clubId);
        var inflow = await all.Where(l => l.TransactionType == TransactionType.INFLOW).SumAsync(l => l.Amount, ct);
        var outflow = await all.Where(l => l.TransactionType == TransactionType.OUTFLOW).SumAsync(l => l.Amount, ct);
        var period = Filter(all, filter);
        var periodIn = await period.Where(l => l.TransactionType == TransactionType.INFLOW).SumAsync(l => l.Amount, ct);
        var periodOut = await period.Where(l => l.TransactionType == TransactionType.OUTFLOW).SumAsync(l => l.Amount, ct);
        var sessionDebt = await db.SessionFees.Where(f => !f.IsDeleted && !f.Session.IsDeleted && f.Session.GroupId == clubId &&
            f.IsPublished && f.PaymentStatus == PaymentStatus.UNPAID && f.Amount > 0).SumAsync(f => f.Amount, ct);
        var monthlyDebt = await db.MonthlyContributions.Where(m => m.GroupId == clubId && !m.IsDeleted &&
            m.Status == MonthlyContributionStatus.UNPAID).SumAsync(m => m.AmountDue, ct);
        var reserved = await db.SessionAdvancePayments.Where(a => a.GroupId == clubId && !a.IsDeleted).SumAsync(a => a.HeldAmount, ct);
        var pendingExpenses = await db.Set<ClubBankOutflow>().Where(x => x.GroupId == clubId &&
            x.LedgerId == null && x.CancelledAt == null).SumAsync(x => x.Amount, ct);
        var pendingDebits = await (from tx in db.BankTransactions
            join bank in db.GroupBankAccounts on tx.BankAccountId equals (Guid?)bank.Id
            where bank.GroupId == clubId && !tx.IsDeleted && tx.TransferType == "out" &&
                tx.ReconciliationStatus == ReconciliationStatus.MANUAL_CHECK
            select tx.Id).CountAsync(ct);
        var balance = new LedgerBalance(inflow, outflow, reserved + pendingExpenses);
        await snapshot.CommitAsync(ct);
        return new(balance.AvailableBalance, periodIn, periodOut, sessionDebt, monthlyDebt, checked(sessionDebt + monthlyDebt), asOf, new(true, false, false), checked(inflow - outflow), reserved, pendingExpenses, pendingDebits);
    }

    public async Task<LedgerPageResponse<LedgerTransactionResponse>> ListTransactionsAsync(Guid clubId, Guid userId, LedgerReadFilter filter, CancellationToken ct)
    {
        var query = Filter(Ledger(clubId), filter);
        if (filter.ContributionMonth.HasValue)
            query = query.Where(l => db.MonthlyContributions.Any(m => m.Id == l.MonthlyContributionId &&
                m.GroupId == clubId && m.ContributionMonth == filter.ContributionMonth.Value));
        if (filter.OnlyMine) query = query.Where(l => l.TransactionType == TransactionType.INFLOW &&
            ((l.FeeId != null && db.SessionFees.Any(f => f.Id == l.FeeId && f.UserId == userId && f.Session.GroupId == clubId)) ||
             (l.MonthlyContributionId != null && db.MonthlyContributions.Any(m => m.Id == l.MonthlyContributionId && m.GroupId == clubId && m.UserId == userId)) ||
             (l.AdvanceId != null && db.SessionAdvancePayments.Any(a => a.Id == l.AdvanceId && a.GroupId == clubId && a.UserId == userId))));
        var pending = db.Set<ClubBankOutflow>().AsNoTracking().Where(x => x.GroupId == clubId && x.LedgerId == null && x.CancelledAt == null);
        if (filter.OnlyMine || filter.ContributionMonth.HasValue || filter.Type == TransactionType.INFLOW) pending = pending.Where(x => false);
        if (filter.FromUtc.HasValue) pending = pending.Where(x => x.CreatedAt >= filter.FromUtc.Value);
        if (filter.ToUtc.HasValue) pending = pending.Where(x => x.CreatedAt < filter.ToUtc.Value);
        if (filter.Category.HasValue) pending = pending.Where(x => x.Category == filter.Category.Value);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var combined = query.Select(l => new { l.Id, l.CreatedAt, Pending = false })
            .Concat(pending.Select(x => new { x.Id, x.CreatedAt, Pending = true }));
        var count = await combined.CountAsync(ct);
        var page = await combined.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToListAsync(ct);
        var ledgerIds = page.Where(x => !x.Pending).Select(x => x.Id).ToArray();
        var pendingIds = page.Where(x => x.Pending).Select(x => x.Id).ToArray();
        var rows = await query.Where(l => ledgerIds.Contains(l.Id))
            .Select(l => new LedgerTransactionResponse(l.Id, l.ActorId,
                l.FeeId != null ? db.SessionFees.Where(f => f.Id == l.FeeId && f.Session.GroupId == clubId).Select(f => (Guid?)f.UserId).FirstOrDefault() :
                    l.MonthlyContributionId != null ? db.MonthlyContributions.Where(m => m.Id == l.MonthlyContributionId && m.GroupId == clubId).Select(m => (Guid?)m.UserId).FirstOrDefault() :
                    db.SessionAdvancePayments.Where(a => a.Id == l.AdvanceId && a.GroupId == clubId).Select(a => (Guid?)a.UserId).FirstOrDefault(),
                l.SessionId, l.FeeId, l.MonthlyContributionId, l.TransactionType.ToString(), l.Category.ToString(), l.Amount,
                l.TransactionType == TransactionType.INFLOW && l.BankTransactionId != null
                    ? db.BankTransactions.Where(t => t.Id == l.BankTransactionId).Select(t => t.TransferContent).FirstOrDefault() ?? l.Description
                    : l.Description,
                l.CreatedAt, db.LedgerAttachments.Any(a => a.LedgerId == l.Id),
                l.TransactionType == TransactionType.OUTFLOW && l.BankTransactionId != null,
                l.FeeId != null ? db.SessionFees.Where(f => f.Id == l.FeeId && f.Session.GroupId == clubId).Select(f => f.User.FullName).FirstOrDefault() :
                    l.MonthlyContributionId != null ? (from m in db.MonthlyContributions join u in db.AppUsers on m.UserId equals u.Id
                        where m.Id == l.MonthlyContributionId && m.GroupId == clubId select u.FullName).FirstOrDefault() :
                    (from a in db.SessionAdvancePayments join u in db.AppUsers on a.UserId equals u.Id
                        where a.Id == l.AdvanceId && a.GroupId == clubId select u.FullName).FirstOrDefault())).ToListAsync(ct);
        var pendingRows = await pending.Where(x => pendingIds.Contains(x.Id)).ToListAsync(ct);
        var items = rows.Concat(pendingRows.Select(x => new LedgerTransactionResponse(x.Id, x.ActorId, null, x.SessionId,
            null, null, "OUTFLOW", x.Category.ToString(), x.Amount, x.Description, x.CreatedAt, false, true, null, "PENDING")))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.LedgerId).ToArray();
        await snapshot.CommitAsync(ct);
        return new(items, count, filter.Page, filter.PageSize);
    }

    public async Task<LedgerPageResponse<LedgerDebtResponse>> ListDebtsAsync(Guid clubId, Guid userId, LedgerReadFilter filter, CancellationToken ct)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var query = Debts(clubId, filter.OnlyMine ? userId : null, filter);
        var count = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.DebtType).ThenBy(x => x.SourceId)
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToListAsync(ct);
        await snapshot.CommitAsync(ct);
        return new(rows.Select(x => new LedgerDebtResponse(x.DebtType, x.SourceId, x.UserId, x.DisplayName, x.SessionId, x.ContributionMonth, x.AmountDue)).ToArray(), count, filter.Page, filter.PageSize);
    }

    private sealed class DebtRow
    {
        public string DebtType { get; init; } = "";
        public Guid SourceId { get; init; }
        public Guid UserId { get; init; }
        public string? DisplayName { get; init; }
        public Guid? SessionId { get; init; }
        public DateOnly? ContributionMonth { get; init; }
        public decimal AmountDue { get; init; }
    }

    public async Task<LedgerPageResponse<MonthlyContributionCandidateResponse>> ListMonthlyCandidatesAsync(Guid clubId, LedgerReadFilter filter, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var month = filter.ContributionMonth ?? MonthlyContribution.CurrentMonth(now);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var query = db.GroupMembers.AsNoTracking().Where(m => m.GroupId == clubId && !m.IsDeleted && m.Status == ClubMemberStatus.ACTIVE &&
            m.MemberType == "MONTHLY" && !m.User.IsDeleted && m.User.IsActive);
        if (filter.MidMonthMembersOnly)
        {
            query = from member in query
                    where member.MonthlyMembershipSince.HasValue
                    let vietnamStart = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(
                        member.MonthlyMembershipSince!.Value, "Asia/Ho_Chi_Minh")
                    where vietnamStart.Day > 1 || vietnamStart > vietnamStart.Date
                    select member;
        }
        if (!string.IsNullOrWhiteSpace(filter.Search)) query = query.Where(m => m.User.FullName.Contains(filter.Search));
        var count = await query.CountAsync(ct);
        var members = await query.OrderBy(m => m.UserId).Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize)
            .Select(m => new { Member = m, m.User.FullName, m.User.Gender }).ToListAsync(ct);
        var userIds = members.Select(m => m.Member.UserId).ToArray();
        var contributions = await db.MonthlyContributions.AsNoTracking().Where(m => m.GroupId == clubId && m.ContributionMonth == month && userIds.Contains(m.UserId)).ToDictionaryAsync(m => m.UserId, ct);
        var awaitingUserIds = members.Where(x => x.Member.AwaitsFirstMonthlyCollection()).Select(x => x.Member.UserId).ToArray();
        var unpaidFirstFeeUserIds = awaitingUserIds.Length == 0 ? new HashSet<Guid>() :
            (await db.MonthlyContributions.AsNoTracking().Where(c => c.GroupId == clubId && !c.IsDeleted &&
                c.Status == MonthlyContributionStatus.UNPAID && awaitingUserIds.Contains(c.UserId))
                .Select(c => c.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        var rule = await db.GroupFeeRules.AsNoTracking().Where(r => r.GroupId == clubId).OrderByDescending(r => r.AppliedAt).FirstOrDefaultAsync(ct);
        var rows = members.Select(m =>
        {
            contributions.TryGetValue(m.Member.UserId, out var obligation);
            var amount = obligation?.AmountDue;
            if (obligation is null && rule is not null)
            {
                var quote = rule.CalculateMonthlyContribution(m.Gender);
                if (quote.IsSuccess) amount = quote.Value;
            }
            var eligibility = MonthlyContribution.CheckEligibility(m.Member, month, now);
            var payable = amount.HasValue && amount > 0;
            var blockedByFirstFee = obligation is null && unpaidFirstFeeUserIds.Contains(m.Member.UserId);
            var canIssue = obligation is null && eligibility.IsSuccess && payable && !blockedByFirstFee;
            var canCollect = obligation is { IsDeleted: false, Status: MonthlyContributionStatus.UNPAID } && eligibility.IsSuccess;
            var reason = obligation?.IsDeleted == true ? "Nghĩa vụ tháng cần được đối chiếu." : eligibility.IsFailure ? eligibility.Error.Message :
                blockedByFirstFee ? "Cần xử lý nghĩa vụ hội viên tháng chưa thu trước khi lập kỳ mới." : !payable ? "Chưa có biểu phí tháng hợp lệ." :
                obligation?.Status == MonthlyContributionStatus.PAID ? "Nghĩa vụ tháng đã được thanh toán." : null;
            return new MonthlyContributionCandidateResponse(m.Member.UserId, m.FullName, month, m.Member.MonthlyExpiryDate,
                obligation?.Id, obligation?.Status.ToString() ?? "NOT_ISSUED", amount, canIssue, canCollect,
                reason, m.Member.MonthlyMembershipSince);
        }).ToArray();
        await snapshot.CommitAsync(ct);
        return new(rows, count, filter.Page, filter.PageSize);
    }

    public Task<LedgerAttachmentResponse?> GetAttachmentAsync(Guid clubId, Guid ledgerId, CancellationToken ct) =>
        (from a in db.LedgerAttachments.AsNoTracking()
         join l in db.GroupLedgers.AsNoTracking() on a.LedgerId equals l.Id
         where l.GroupId == clubId && l.Id == ledgerId && !l.IsDeleted
         select new LedgerAttachmentResponse(a.Content, a.ContentType, a.OriginalFileName)).SingleOrDefaultAsync(ct);
}
