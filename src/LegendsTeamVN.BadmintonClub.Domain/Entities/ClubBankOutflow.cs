using System.Text.RegularExpressions;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Domain.Entities;

namespace LegendsTeamVN.BadmintonClub.Domain.Entities;

public partial class ClubBankOutflow : Entity<Guid>
{
    public Guid GroupId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public Guid ActorId { get; private set; }
    public Guid RequestId { get; private set; }
    public Guid? SessionId { get; private set; }
    public Guid? LedgerId { get; private set; }
    public string Code { get; private set; } = "";
    public string Description { get; private set; } = "";
    public string RecipientBank { get; private set; } = "";
    public string RecipientAccount { get; private set; } = "";
    public string RecipientName { get; private set; } = "";
    public string? ReportedReference { get; private set; }
    public decimal Amount { get; private set; }
    public LedgerCategory Category { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }

    protected ClubBankOutflow() { }

    public static bool IsExpenseCategory(LedgerCategory category) =>
        category is LedgerCategory.COURT_RENT or LedgerCategory.SHUTTLE_EXPENSE or LedgerCategory.OTHER;

    public static bool ValidAmount(decimal amount) =>
        LedgerBalance.IsValidAmount(amount) && amount == decimal.Truncate(amount);

    [GeneratedRegex(@"(?<![\p{L}\p{N}])CLBCHI[0-9A-F]{16}(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    public static string[] ReadCodes(string content) =>
        CodePattern().Matches(content).Select(x => x.Value.ToUpperInvariant()).ToArray();

    public static ClubBankOutflow Create(Guid group, Guid bank, Guid actor, Guid request, decimal amount,
        LedgerCategory category, string description, Guid? session, string recipientBank, string recipientAccount,
        string recipientName, DateTime now)
    {
        var id = Guid.NewGuid();
        return new()
        {
            Id = id, GroupId = group, BankAccountId = bank, ActorId = actor, RequestId = request,
            Amount = amount, Category = category, Description = description, SessionId = session,
            RecipientBank = recipientBank, RecipientAccount = recipientAccount, RecipientName = recipientName,
            Code = $"CLBCHI{id:N}"[..22].ToUpperInvariant(), CreatedAt = now
        };
    }

    public bool Matches(BankTransaction transaction) =>
        LedgerId is null && CancelledAt is null && transaction.BankAccountId == BankAccountId &&
        transaction.TransferType == "out" && string.IsNullOrEmpty(transaction.SubAccount) && transaction.AmountReceived == Amount &&
        transaction.TransactionTime >= CreatedAt.AddMinutes(-1);

    public bool MatchesReportedReference(BankTransaction transaction) =>
        ReportedReference is null || string.Equals(transaction.ReferenceCode, ReportedReference, StringComparison.OrdinalIgnoreCase);

    public void Report(string reference)
    {
        ReportedReference = reference;
    }

    public void Complete(GroupLedger ledger)
    {
        LedgerId = ledger.Id;
    }

    public void Cancel(Guid actor, DateTime now)
    {
        CancelledAt = now;
        CancelledBy = actor;
    }
}
