using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Outflows;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Reconciliation.Webhook;
using LegendsTeamVN.BadmintonClub.Application.Tests.Common;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Payments;

public sealed class ClubBankOutflowReconciliationTests
{
    [Fact]
    public async Task DuplicateEvidenceRecordsOneExpenseAndKeepsMismatchesForReview()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var group = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var bank = GroupBankAccount.CreatePaymentAccount(group, new(Guid.NewGuid(), "970436", "Vietcombank", "00123456789", "CLB"));
        var connection = ClubSepayConnection.Authorize(bank, 19, "tokens", Guid.NewGuid(), actor, now.AddMinutes(-3));
        connection.SelectBank(bank, 23, bank.AccountNumber, bank.BankBin!, "Vietcombank", true, "secret", now.AddMinutes(-2));
        connection.Connect(31, now.AddMinutes(-1));
        connection.EnableOutflows(31, now.AddMinutes(-1));
        var expense = ClubBankOutflow.Create(group, bank.Id, actor, Guid.NewGuid(), 2000, LedgerCategory.COURT_RENT,
            "Tiền sân", null, "MBBank", "123456789", "Bên nhận", now.AddSeconds(-5));

        var outflows = Substitute.For<IClubBankOutflowRepository>();
        outflows.FindCodeAsync(group, expense.Code, Arg.Any<CancellationToken>()).Returns(expense);
        var setup = Substitute.For<ISepaySetupRepository>();
        setup.GetConnectionAsync(bank.Id, Arg.Any<CancellationToken>()).Returns(connection);
        var ledger = Substitute.For<ILedgerWriteRepository>();
        ledger.LockGroupAsync(group, Arg.Any<CancellationToken>()).Returns(true);
        var reconciliation = Substitute.For<IReconciliationRepository>();
        reconciliation.GetBankAsync(bank.Id, Arg.Any<CancellationToken>()).Returns(bank);
        var stored = new Dictionary<long, BankTransaction>();
        reconciliation.When(x => x.AddTransaction(Arg.Any<BankTransaction>()))
            .Do(call => { var transaction = call.Arg<BankTransaction>(); stored.Add(transaction.ProviderTransactionId!.Value, transaction); });
        reconciliation.FindProviderAsync(Arg.Any<long>(), "19", Arg.Any<CancellationToken>())
            .Returns(call => stored.GetValueOrDefault(call.Arg<long>()));
        var service = new ClubBankOutflowReconciliation(outflows, ledger, setup, new TestOptionsMonitor<LedgerOptions>(new()
        { Enabled = true, WritesEnabled = true }));
        var handler = new IngestSepayEvidenceCommandHandler(reconciliation, TimeProvider.System,
            new TestOptionsMonitor<ReconciliationOptions>(new() { Enabled = true, WritesEnabled = true }),
            NullLogger<IngestSepayEvidenceCommandHandler>.Instance, outflows: service);

        IngestSepayEvidenceCommand Send(long id, decimal amount, string content, DateTime date) =>
            new(bank.Id, "19", "Vietcombank", new(id, "Vietcombank", bank.AccountNumber, null, "out", amount, date, null, content));

        Assert.Equal(SepayEvidenceIngestionOutcome.OutgoingSkipped,
            (await handler.Handle(Send(1, 2000, expense.Code, now.AddMinutes(-2)), default)).Value);
        Assert.Equal(SepayEvidenceIngestionOutcome.ImportedManualCheck,
            (await handler.Handle(Send(2, 1000, expense.Code, now), default)).Value);
        var matching = Send(3, 2000, $"Chuyen khoan {expense.Code}", now);
        Assert.Equal(SepayEvidenceIngestionOutcome.ImportedMatched, (await handler.Handle(matching, default)).Value);
        Assert.Equal(SepayEvidenceIngestionOutcome.DuplicateSkipped, (await handler.Handle(matching, default)).Value);
        Assert.NotNull(expense.LedgerId);
        Assert.Equal(2, stored.Count);
        ledger.Received(1).Add(Arg.Is<GroupLedger>(x => x.Id == expense.LedgerId &&
            x.BankTransactionId == stored[3].Id && x.TransactionType == TransactionType.OUTFLOW &&
            x.Amount == 2000 && x.Category == LedgerCategory.COURT_RENT));
    }

    [ReconciliationIntegrationFact]
    public async Task MigrationStoresVerifiedDebitAndOneLedgerExpense()
    {
        await using var database = await ReconciliationTestDatabase.Create();
        await using var db = database.Open();
        var ids = await PaymentTestDatabase.Seed(db);
        var bank = GroupBankAccount.CreatePaymentAccount(ids.Group, new(Guid.NewGuid(), "970436", "Vietcombank", "00123456789", "CLB"));
        db.Add(bank);
        await db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        var evidence = new PaymentReconciliationEvidence(901, "Vietcombank", bank.AccountNumber, null, "out", 2000, now, "BANK-901", "TIEN SAN");
        var transaction = BankTransaction.Receive(bank.Id, evidence, "19");
        Assert.True(transaction.ConfirmExpense(ids.User, "Đã đối chiếu biên lai", now));
        db.Add(transaction);
        db.Add(GroupLedger.RecordBankExpense(ids.Group, ids.User, transaction, LedgerCategory.COURT_RENT, "Tiền sân", ids.Session, now));
        await db.SaveChangesAsync();
        var expense = await db.GroupLedgers.SingleAsync(x => x.BankTransactionId == transaction.Id);
        Assert.Equal(TransactionType.OUTFLOW, expense.TransactionType);
        Assert.Equal(2000, expense.Amount);
    }
}
