using System.Globalization;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Payments.Outflows;

public sealed class ClubBankOutflowReconciliation(IClubBankOutflowRepository outflows,
    ILedgerWriteRepository ledger, ISepaySetupRepository connections, IOptionsMonitor<LedgerOptions> flags)
{
    public async Task<bool> IsEnabledAsync(GroupBankAccount bank, string companyId, string gateway, DateTime transactionTime, CancellationToken ct) =>
        bank.IsActive && await connections.GetConnectionAsync(bank.Id, ct) is
            { Status: "CONNECTED", OutflowEnabledAt: DateTime enabled } connection &&
        connection.CompanyId.ToString(CultureInfo.InvariantCulture) == companyId && connection.Gateway == gateway &&
        transactionTime >= enabled;

    public async Task<bool> MatchAsync(GroupBankAccount bank, BankTransaction transaction, DateTime now, CancellationToken ct)
    {
        if (!await ledger.LockGroupAsync(bank.GroupId, ct))
        {
            transaction.RequireManualCheck("OUTFLOW_CLUB_UNAVAILABLE");
            return false;
        }

        if (!flags.CurrentValue.Enabled || !flags.CurrentValue.WritesEnabled)
        {
            transaction.RequireManualCheck("LEDGER_WRITES_DISABLED");
            return false;
        }

        var codes = ClubBankOutflow.ReadCodes(transaction.TransferContent);
        var outflow = codes.Length == 1 ? await outflows.FindCodeAsync(bank.GroupId, codes[0], ct) : null;
        if (outflow is null || !outflow.Matches(transaction) || !outflow.MatchesReportedReference(transaction))
        {
            transaction.RequireManualCheck(codes.Length == 0 ? "OUTFLOW_MISSING_CODE" :
                codes.Length > 1 ? "OUTFLOW_MULTIPLE_CODES" : "OUTFLOW_NO_MATCH");
            return false;
        }

        Record(ledger, outflow, transaction, null, null, now);
        return true;
    }

    internal static Guid Record(ILedgerWriteRepository ledger, ClubBankOutflow outflow, BankTransaction transaction,
        Guid? actor, string? note, DateTime now)
    {
        if (!transaction.ConfirmExpense(actor, note, now))
            throw new InvalidOperationException("Giao dịch tiền ra đã được đối soát.");
        var entry = GroupLedger.RecordBankExpense(outflow.GroupId, actor ?? outflow.ActorId, transaction,
            outflow.Category, outflow.Description, outflow.SessionId, now);
        outflow.Complete(entry);
        ledger.Add(entry);
        return entry.Id;
    }
}
