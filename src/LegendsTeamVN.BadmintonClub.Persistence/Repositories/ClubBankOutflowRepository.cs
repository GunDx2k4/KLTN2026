using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Persistence.Repositories;

public sealed class ClubBankOutflowRepository(BadmintonDbContext db) : IClubBankOutflowRepository
{
    private IQueryable<ClubBankOutflow> Outflows(Guid club) =>
        db.Set<ClubBankOutflow>().Where(x => x.GroupId == club);

    private IQueryable<BankTransaction> Transactions(Guid club) =>
        from entry in db.BankTransactions
        join bank in db.GroupBankAccounts on entry.BankAccountId equals (Guid?)bank.Id
        where bank.GroupId == club && !entry.IsDeleted && entry.TransferType == "out"
        select entry;

    public Task<ClubBankOutflow?> FindRequestAsync(Guid club, Guid request, CancellationToken ct) =>
        Outflows(club).SingleOrDefaultAsync(x => x.RequestId == request, ct);

    public Task<ClubBankOutflow?> FindAsync(Guid club, Guid id, CancellationToken ct) =>
        Outflows(club).SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<ClubBankOutflow?> FindCodeAsync(Guid club, string code, CancellationToken ct) =>
        Outflows(club).SingleOrDefaultAsync(x => x.Code == code, ct);

    public async Task<IReadOnlyList<ClubBankOutflow>> ListAsync(Guid club, int page, CancellationToken ct) =>
        await Outflows(club).AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync(ct);

    public Task<bool> HasDebitEvidenceAsync(ClubBankOutflow outflow, CancellationToken ct) =>
        Transactions(outflow.GroupId).AnyAsync(x => x.BankAccountId == outflow.BankAccountId &&
            x.ReconciliationStatus == ReconciliationStatus.MANUAL_CHECK &&
            (outflow.ReportedReference != null && x.ReferenceCode != null && x.ReferenceCode.ToUpper() == outflow.ReportedReference ||
                EF.Functions.ILike(x.TransferContent, "%" + outflow.Code + "%")), ct);

    public Task<BankTransaction?> FindTransactionAsync(Guid club, Guid id, bool tracked, CancellationToken ct) =>
        (tracked ? Transactions(club) : Transactions(club).AsNoTracking()).SingleOrDefaultAsync(x => x.Id == id, ct);

    public async Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(Guid club, int page, CancellationToken ct) =>
        await Transactions(club).AsNoTracking().OrderBy(x => x.ReconciliationStatus != ReconciliationStatus.MANUAL_CHECK)
            .ThenByDescending(x => x.TransactionTime).ThenByDescending(x => x.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync(ct);

    public Task<GroupLedger?> FindExpenseAsync(Guid club, Guid ledger, CancellationToken ct) =>
        db.GroupLedgers.SingleOrDefaultAsync(x => x.Id == ledger && x.GroupId == club &&
            !x.IsDeleted && x.TransactionType == TransactionType.OUTFLOW, ct);

    public Task<Guid?> FindLedgerIdAsync(Guid club, Guid transaction, CancellationToken ct) =>
        db.GroupLedgers.Where(x => x.GroupId == club && !x.IsDeleted && x.BankTransactionId == transaction)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);

    public void Add(ClubBankOutflow outflow) => db.Set<ClubBankOutflow>().Add(outflow);
}
