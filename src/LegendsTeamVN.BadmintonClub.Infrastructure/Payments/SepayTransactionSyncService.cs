using System.Globalization;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Payments.Responses;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Reconciliation.Webhook;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Payments;

public sealed class SepayTransactionSyncService(
    ISepaySetupRepository repository,
    IPaymentRepository payments,
    IReconciliationRepository reconciliation,
    SepaySetupService setupService,
    ISepayTransactionClient transactionClient,
    IServiceScopeFactory scopes,
    IOptionsMonitor<ReconciliationOptions> options,
    TimeProvider clock,
    ILogger<SepayTransactionSyncService> logger) : ISepayTransactionSyncService
{
    public async Task<SepaySyncResultResponse> SyncClubAsync(Guid groupId, Guid actor, CancellationToken ct)
    {
        if (!await payments.CanManageBankAsync(groupId, actor, ct))
            throw new SepaySetupException("Forbidden", "Bạn không có quyền quản lý ngân hàng của CLB này.", 403);

        var banks = await payments.GetActiveBanksAsync(groupId, false, ct);
        if (banks.Count != 1)
            throw new SepaySetupException("BankRequired", "Hãy cấu hình ngân hàng nhận tiền của CLB trước.");

        var bank = banks[0];
        var connection = await repository.GetConnectionAsync(bank.Id, ct);
        if (connection is not { Status: "CONNECTED" })
            throw new SepaySetupException("NotConnected", "CLB chưa hoàn tất kết nối SePay.");

        return await SyncConnectionInternalAsync(connection, bank, throwOnProviderFailure: true, ct);
    }

    public async Task<int> SyncAllConnectedAsync(CancellationToken ct)
    {
        var connections = await repository.ListConnectedAsync(ct);
        var totalImported = 0;

        foreach (var connection in connections)
        {
            if (ct.IsCancellationRequested) break;
            var bank = await reconciliation.GetBankAsync(connection.BankAccountId, ct);
            if (bank is null || !bank.IsActive) continue;

            var result = await SyncConnectionInternalAsync(connection, bank, throwOnProviderFailure: false, ct);
            totalImported += result.ImportedCount;
        }

        return totalImported;
    }

    private async Task<SepaySyncResultResponse> SyncConnectionInternalAsync(
        ClubSepayConnection connection,
        GroupBankAccount bank,
        bool throwOnProviderFailure,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var lookbackHours = Math.Clamp(options.CurrentValue.PollingLookbackHours, 1, 720);
        var defaultStart = now.AddHours(-lookbackHours);
        var fromUtc = connection.LastSyncedAt is DateTime last && last.AddMinutes(-15) > defaultStart
            ? last.AddMinutes(-15)
            : defaultStart;

        try
        {
            var accessToken = await setupService.GetAccessTokenAsync(connection, ct);
            IReadOnlyList<LegendsTeamVN.BadmintonClub.Domain.Services.PaymentReconciliationEvidence> transactions;
            try
            {
                transactions = await transactionClient.TransactionsAsync(accessToken, bank.AccountNumber, fromUtc, ct, connection.ProviderBankAccountId);
            }
            catch (SepaySetupException exception) when (exception.Code == "AuthorizationRequired")
            {
                logger.LogWarning("SePay từ chối access token khi đồng bộ. Bắt đầu refresh token. ConnectionId={ConnectionId}, CompanyId={CompanyId}, ProviderBankAccountId={ProviderBankAccountId}, ScopeRequired=transaction:read, TraceId={TraceId}.",
                    connection.Id, connection.CompanyId, connection.ProviderBankAccountId, System.Diagnostics.Activity.Current?.TraceId.ToString());
                var refreshedAccessToken = await setupService.RefreshAccessTokenAsync(connection, ct);
                logger.LogInformation("SePay refresh token thành công; thử lại API giao dịch một lần. ConnectionId={ConnectionId}, TraceId={TraceId}.",
                    connection.Id, System.Diagnostics.Activity.Current?.TraceId.ToString());
                transactions = await transactionClient.TransactionsAsync(refreshedAccessToken, bank.AccountNumber, fromUtc, ct, connection.ProviderBankAccountId);
            }
            var companyId = connection.CompanyId.ToString(CultureInfo.InvariantCulture);

            var importedCount = 0;
            var skippedDuplicates = 0;
            var matchedCount = 0;

            foreach (var evidence in transactions.OrderBy(t => t.TransactionTime).ThenBy(t => t.ProviderTransactionId))
            {
                if (evidence.IsOutgoing && (connection.OutflowEnabledAt is not DateTime enabled || evidence.TransactionTime < enabled)) continue;

                var existing = await reconciliation.FindProviderAsync(evidence.ProviderTransactionId, companyId, ct);
                if (existing is not null)
                {
                    skippedDuplicates++;
                    continue;
                }

                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                var ingested = await sender.Send(
                    new IngestSepayEvidenceCommand(bank.Id, companyId, connection.Gateway, evidence),
                    ct);

                if (ingested.IsFailure)
                {
                    logger.LogWarning("Không thể đồng bộ giao dịch SePay {ProviderTransactionId}: {Code}",
                        evidence.ProviderTransactionId, ingested.Error.Code);
                    if (ingested.Error.Code == "Reconciliation.EvidenceCollision") continue;
                    throw new SepaySetupException("SyncIncomplete", "Có giao dịch chưa được đồng bộ. Hãy thử lại.", 503);
                }

                switch (ingested.Value)
                {
                    case SepayEvidenceIngestionOutcome.ImportedMatched:
                        importedCount++;
                        matchedCount++;
                        break;
                    case SepayEvidenceIngestionOutcome.ImportedManualCheck:
                        importedCount++;
                        break;
                    case SepayEvidenceIngestionOutcome.DuplicateSkipped:
                        skippedDuplicates++;
                        break;
                }
            }

            connection.RecordSyncSuccess(now, importedCount);
            await repository.SaveAsync(ct);

            logger.LogInformation(
                "Đã đồng bộ SePay cho CLB {GroupId}: Fetched={Fetched}, Imported={Imported}, Matched={Matched}, Duplicates={Duplicates}.",
                connection.GroupId, transactions.Count, importedCount, matchedCount, skippedDuplicates);

            return new SepaySyncResultResponse(
                connection.Id,
                now,
                "SYNCED",
                transactions.Count,
                importedCount,
                skippedDuplicates,
                matchedCount);
        }
        catch (SepaySetupException ex)
        {
            var syncStatus = ex.Code == "AuthorizationRequired" ? "AUTH_REQUIRED" : "FAILED";
            connection.RecordSyncFailure(now, syncStatus, ex.Message);
            await repository.SaveAsync(ct);

            logger.LogWarning("Đồng bộ SePay lỗi cho kết nối {ConnectionId}: Code={Code}, Status={Status}.",
                connection.Id, ex.Code, syncStatus);

            if (throwOnProviderFailure) throw;

            return new SepaySyncResultResponse(
                connection.Id,
                now,
                syncStatus,
                0,
                0,
                0,
                0,
                ex.Message);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            connection.RecordSyncFailure(now, "FAILED", ex.GetType().Name);
            await repository.SaveAsync(ct);

            logger.LogWarning(ex, "Đồng bộ SePay gặp lỗi hệ thống cho kết nối {ConnectionId}.", connection.Id);
            if (throwOnProviderFailure)
                throw new SepaySetupException("ProviderUnavailable", "Chưa đồng bộ được giao dịch từ SePay. Vui lòng thử lại.", 503);

            return new SepaySyncResultResponse(connection.Id, now, "FAILED", 0, 0, 0, 0, ex.GetType().Name);
        }
    }
}
