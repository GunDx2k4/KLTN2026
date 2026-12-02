using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Reconciliation.Webhook;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Infrastructure.Payments;
using LegendsTeamVN.Core.Utilities.Results;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Payments;

public sealed class SepayTransactionSyncServiceTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestOptions<T>(T value) : IOptionsMonitor<T> where T : class
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    [Fact]
    public async Task SyncAllConnectedImportsMissingTransactionsSkipsDuplicatesAndRecordsSyncState()
    {
        var now = new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        var protection = new EphemeralDataProtectionProvider();
        var protector = protection.CreateProtector("SePay.Secrets.v1");

        var bank = GroupBankAccount.CreatePaymentAccount(
            Guid.NewGuid(),
            new PaymentBankSnapshot(Guid.NewGuid(), "970422", "MBBank", "0399063596", "NGUYEN CONG HOAN"));
        var tokensJson = protector.Protect(JsonSerializer.Serialize(new SepayTokens("access-token", "refresh-token", now.UtcDateTime.AddHours(1))));
        var connection = ClubSepayConnection.Authorize(bank, 999, tokensJson, Guid.NewGuid(), Guid.NewGuid(), now.UtcDateTime.AddDays(-2));
        connection.SelectBank(bank, 19, "0399063596", "970422", "MBBank", true, protector.Protect("secret"), now.UtcDateTime.AddDays(-2));
        connection.Connect(1, now.UtcDateTime.AddDays(-2));

        var duplicateEvidence = new PaymentReconciliationEvidence(103567756, "MBBank", "0399063596", null, "in", 3000m,
            new DateTime(2026, 11, 29, 14, 18, 0, DateTimeKind.Utc), "FT26334702842266", "CLB 40F389C9A9A4 01A1779EDC67");
        var missingEvidence1 = new PaymentReconciliationEvidence(103856707, "MBBank", "0399063596", null, "in", 3000m,
            new DateTime(2026, 11, 30, 15, 22, 0, DateTimeKind.Utc), "FT26334420391993", "MBVCB.17299034462.570531.CLB C4");
        var missingEvidence2 = new PaymentReconciliationEvidence(103956421, "MBBank", "0399063596", null, "in", 2000m,
            new DateTime(2026, 12, 1, 4, 26, 0, DateTimeKind.Utc), "FT26335768391905", "CLB 067FA994F9CC 01A12D8EEF2E");
        var outgoingEvidence = new PaymentReconciliationEvidence(103570026, "MBBank", "0399063596", null, "out", 6000m,
            new DateTime(2026, 11, 29, 14, 27, 0, DateTimeKind.Utc), "FT26334975658108", "NGUYEN CONG HOAN chuyen tien");

        var setupRepo = Substitute.For<ISepaySetupRepository>();
        setupRepo.ListConnectedAsync(Arg.Any<CancellationToken>()).Returns([connection]);

        var paymentRepo = Substitute.For<IPaymentRepository>();
        var recRepo = Substitute.For<IReconciliationRepository>();
        recRepo.GetBankAsync(bank.Id, Arg.Any<CancellationToken>()).Returns(bank);
        recRepo.FindProviderAsync(103567756, "999", Arg.Any<CancellationToken>())
            .Returns(BankTransaction.Receive(bank.Id, duplicateEvidence, "999"));
        recRepo.FindProviderAsync(103856707, "999", Arg.Any<CancellationToken>()).Returns((BankTransaction?)null);
        recRepo.FindProviderAsync(103956421, "999", Arg.Any<CancellationToken>()).Returns((BankTransaction?)null);

        var oauthClient = Substitute.For<ISepayOAuthClient>();
        var txClient = Substitute.For<ISepayTransactionClient>();
        txClient.TransactionsAsync("access-token", "0399063596", Arg.Any<DateTime?>(), Arg.Any<CancellationToken>(), Arg.Any<long?>())
            .Returns([duplicateEvidence, missingEvidence1, missingEvidence2, outgoingEvidence]);

        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Is<IngestSepayEvidenceCommand>(c => c.Evidence.ProviderTransactionId == 103856707), Arg.Any<CancellationToken>())
            .Returns(Result.Success(SepayEvidenceIngestionOutcome.ImportedManualCheck));
        sender.Send(Arg.Is<IngestSepayEvidenceCommand>(c => c.Evidence.ProviderTransactionId == 103956421), Arg.Any<CancellationToken>())
            .Returns(Result.Success(SepayEvidenceIngestionOutcome.ImportedMatched));

        var services = new ServiceCollection();
        services.AddScoped(_ => sender);
        using var provider = services.BuildServiceProvider();

        var redis = Substitute.For<IConnectionMultiplexer>();
        var options = new TestOptions<ReconciliationOptions>(new ReconciliationOptions
        {
            Enabled = true,
            WritesEnabled = true,
            PollingEnabled = true,
            PollingLookbackHours = 72
        });
        var clock = new FixedClock(now);
        var setupService = new SepaySetupService(setupRepo, paymentRepo, recRepo, oauthClient, protection, redis, options, clock, NullLogger<SepaySetupService>.Instance);
        var syncService = new SepayTransactionSyncService(setupRepo, paymentRepo, recRepo, setupService, txClient,
            provider.GetRequiredService<IServiceScopeFactory>(), options, clock, NullLogger<SepayTransactionSyncService>.Instance);

        var imported = await syncService.SyncAllConnectedAsync(CancellationToken.None);

        Assert.Equal(2, imported);
        Assert.Equal("SYNCED", connection.LastSyncStatus);
        Assert.Equal(now.UtcDateTime, connection.LastSyncedAt);
        Assert.Equal(2, connection.LastSyncedTransactionsCount);
        Assert.Null(connection.LastSyncError);
        await sender.Received(1).Send(Arg.Is<IngestSepayEvidenceCommand>(c => c.Evidence.ProviderTransactionId == 103856707), Arg.Any<CancellationToken>());
        await sender.Received(1).Send(Arg.Is<IngestSepayEvidenceCommand>(c => c.Evidence.ProviderTransactionId == 103956421), Arg.Any<CancellationToken>());
        await sender.DidNotReceive().Send(Arg.Is<IngestSepayEvidenceCommand>(c => c.Evidence.ProviderTransactionId == 103567756), Arg.Any<CancellationToken>());
        await setupRepo.Received(1).SaveAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SyncAllConnectedRecordsAuthRequiredWithoutThrowingWhenScopeMissing()
    {
        var now = new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        var protection = new EphemeralDataProtectionProvider();
        var protector = protection.CreateProtector("SePay.Secrets.v1");

        var bank = GroupBankAccount.CreatePaymentAccount(
            Guid.NewGuid(),
            new PaymentBankSnapshot(Guid.NewGuid(), "970422", "MBBank", "0399063596", "NGUYEN CONG HOAN"));
        var tokensJson = protector.Protect(JsonSerializer.Serialize(new SepayTokens("access-token", "refresh-token", now.UtcDateTime.AddHours(1))));
        var connection = ClubSepayConnection.Authorize(bank, 999, tokensJson, Guid.NewGuid(), Guid.NewGuid(), now.UtcDateTime.AddDays(-2));
        connection.SelectBank(bank, 19, "0399063596", "970422", "MBBank", true, protector.Protect("secret"), now.UtcDateTime.AddDays(-2));
        connection.Connect(1, now.UtcDateTime.AddDays(-2));

        var setupRepo = Substitute.For<ISepaySetupRepository>();
        setupRepo.ListConnectedAsync(Arg.Any<CancellationToken>()).Returns([connection]);

        var paymentRepo = Substitute.For<IPaymentRepository>();
        var recRepo = Substitute.For<IReconciliationRepository>();
        recRepo.GetBankAsync(bank.Id, Arg.Any<CancellationToken>()).Returns(bank);

        var oauthClient = Substitute.For<ISepayOAuthClient>();
        var txClient = Substitute.For<ISepayTransactionClient>();
        txClient.TransactionsAsync("access-token", "0399063596", Arg.Any<DateTime?>(), Arg.Any<CancellationToken>(), Arg.Any<long?>())
            .Returns<IReadOnlyList<PaymentReconciliationEvidence>>(_ => throw new SepaySetupException("AuthorizationRequired", "Thiếu quyền transaction:read", 503));

        var app = SepayApplicationSettings.Create();
        app.Configure("client", protector.Protect("secret"), "https://api.example.com", "https://app.example.com", true, Guid.NewGuid(), now.UtcDateTime);
        setupRepo.GetApplicationAsync(Arg.Any<CancellationToken>()).Returns(app);
        oauthClient.RefreshAsync("client", "secret", "refresh-token", Arg.Any<CancellationToken>())
            .Returns<SepayTokens>(_ => throw new SepaySetupException("AuthorizationRequired", "Authorization required", 503));

        using var provider = new ServiceCollection().BuildServiceProvider();
        var redis = Substitute.For<IConnectionMultiplexer>();
        var options = new TestOptions<ReconciliationOptions>(new ReconciliationOptions { Enabled = true, WritesEnabled = true });
        var clock = new FixedClock(now);
        var setupService = new SepaySetupService(setupRepo, paymentRepo, recRepo, oauthClient, protection, redis, options, clock, NullLogger<SepaySetupService>.Instance);
        var syncService = new SepayTransactionSyncService(setupRepo, paymentRepo, recRepo, setupService, txClient,
            provider.GetRequiredService<IServiceScopeFactory>(), options, clock, NullLogger<SepayTransactionSyncService>.Instance);

        var imported = await syncService.SyncAllConnectedAsync(CancellationToken.None);

        Assert.Equal(0, imported);
        Assert.Equal("AUTH_REQUIRED", connection.LastSyncStatus);
        Assert.NotNull(connection.LastSyncError);
        await setupRepo.Received(1).SaveAsync(Arg.Any<CancellationToken>());
    }
}
