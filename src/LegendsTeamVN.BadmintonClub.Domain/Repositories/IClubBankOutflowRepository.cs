using LegendsTeamVN.BadmintonClub.Domain.Entities;

namespace LegendsTeamVN.BadmintonClub.Domain.Repositories;

public interface IClubBankOutflowRepository
{
    Task<ClubBankOutflow?> FindRequestAsync(Guid club, Guid request, CancellationToken ct);
    Task<ClubBankOutflow?> FindAsync(Guid club, Guid id, CancellationToken ct);
    Task<ClubBankOutflow?> FindCodeAsync(Guid club, string code, CancellationToken ct);
    Task<IReadOnlyList<ClubBankOutflow>> ListAsync(Guid club, int page, CancellationToken ct);
    Task<bool> HasDebitEvidenceAsync(ClubBankOutflow outflow, CancellationToken ct);
    Task<BankTransaction?> FindTransactionAsync(Guid club, Guid id, bool tracked, CancellationToken ct);
    Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(Guid club, int page, CancellationToken ct);
    Task<GroupLedger?> FindExpenseAsync(Guid club, Guid ledger, CancellationToken ct);
    Task<Guid?> FindLedgerIdAsync(Guid club, Guid transaction, CancellationToken ct);
    void Add(ClubBankOutflow outflow);
}
