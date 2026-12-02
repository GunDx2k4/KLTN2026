using System.Diagnostics;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Outflows;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Advance;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Exceptions;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Payments.Reconciliation.Webhook;

public enum SepayEvidenceIngestionOutcome
{
    ImportedMatched,
    ImportedManualCheck,
    DuplicateSkipped,
    OutgoingSkipped,
    BankMismatch,
    Collision
}

public sealed record IngestSepayEvidenceCommand(
    Guid BankAccountId,
    string CompanyId,
    string ExpectedGateway,
    PaymentReconciliationEvidence Evidence) : ICommand<SepayEvidenceIngestionOutcome>;

public sealed class IngestSepayEvidenceCommandHandler(
    IReconciliationRepository repository,
    TimeProvider clock,
    IOptionsMonitor<ReconciliationOptions> options,
    ILogger<IngestSepayEvidenceCommandHandler> logger,
    ISessionAdvanceRepository? advances = null,
    ClubBankOutflowReconciliation? outflows = null)
    : ICommandHandler<IngestSepayEvidenceCommand, SepayEvidenceIngestionOutcome>
{
    public async Task<Result<SepayEvidenceIngestionOutcome>> Handle(IngestSepayEvidenceCommand request, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled || !options.CurrentValue.WritesEnabled)
            return Result.Failure<SepayEvidenceIngestionOutcome>(Error.Failure("Reconciliation.Unavailable", "Chưa thể lưu giao dịch, vui lòng thử lại."));

        var bank = await repository.GetBankAsync(request.BankAccountId, ct);
        if (bank is null || PaymentReconciliationPolicy.CheckBank(bank, request.ExpectedGateway, request.Evidence) != PaymentReconciliationDecision.MATCHED)
        {
            logger.LogWarning("Đồng bộ SePay bỏ qua giao dịch {Id} do không khớp tài khoản ngân hàng {BankAccountId}.",
                request.Evidence.ProviderTransactionId, request.BankAccountId);
            return Result.Success(SepayEvidenceIngestionOutcome.BankMismatch);
        }

        return await SepayEvidenceIngestion.IngestAsync(
            repository,
            advances,
            outflows,
            clock,
            logger,
            bank,
            request.CompanyId,
            request.ExpectedGateway,
            request.Evidence,
            ct);
    }
}

public sealed class IngestSepayEvidenceLockBehavior(
    IReconciliationLock locks,
    IServiceScopeFactory scopes,
    ILogger<IngestSepayEvidenceLockBehavior> logger)
    : IPipelineBehavior<IngestSepayEvidenceCommand, Result<SepayEvidenceIngestionOutcome>>
{
    public async Task<Result<SepayEvidenceIngestionOutcome>> Handle(
        IngestSepayEvidenceCommand request,
        RequestHandlerDelegate<Result<SepayEvidenceIngestionOutcome>> next,
        CancellationToken ct)
    {
        var lease = await locks.AcquireAsync(request.Evidence.ProviderTransactionId, ct);
        if (lease is null)
            return Result.Failure<SepayEvidenceIngestionOutcome>(Error.Failure("Reconciliation.Unavailable", "Giao dịch đang được xử lý bởi tiến trình khác."));

        await using (lease)
        {
            try
            {
                return await next(ct);
            }
            catch (ReconciliationWriteConflictException)
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IReconciliationRepository>();
                var stored = await repository.FindProviderAsync(request.Evidence.ProviderTransactionId, request.CompanyId, ct);
                if (stored?.ProviderCompanyId == request.CompanyId && stored.BankAccountId == request.BankAccountId &&
                    PaymentReconciliationPolicy.Compare(request.Evidence, stored.GetEvidence()) == PaymentEvidenceComparison.RETRY)
                {
                    logger.LogInformation("Giao dịch đồng bộ {Id} đã được webhook ghi nhận đồng thời.", request.Evidence.ProviderTransactionId);
                    return Result.Success(SepayEvidenceIngestionOutcome.DuplicateSkipped);
                }

                return Result.Failure<SepayEvidenceIngestionOutcome>(Error.Failure("Reconciliation.Unavailable", "Xung đột tạm thời khi đồng bộ giao dịch."));
            }
        }
    }
}

internal static class SepayEvidenceIngestion
{
    public static async Task<Result<SepayEvidenceIngestionOutcome>> IngestAsync(
        IReconciliationRepository repository,
        ISessionAdvanceRepository? advances,
        ClubBankOutflowReconciliation? outflows,
        TimeProvider clock,
        ILogger logger,
        GroupBankAccount bank,
        string companyId,
        string expectedGateway,
        PaymentReconciliationEvidence evidence,
        CancellationToken ct)
    {
        await repository.LockProviderAsync(evidence.ProviderTransactionId, ct);
        await repository.LockReferenceAsync(evidence.ReferenceCode, ct);

        var stored = await repository.FindProviderAsync(evidence.ProviderTransactionId, companyId, ct);
        if (stored is not null)
        {
            if (stored.ProviderCompanyId == companyId && stored.BankAccountId == bank.Id &&
                PaymentReconciliationPolicy.Compare(evidence, stored.GetEvidence()) == PaymentEvidenceComparison.RETRY)
                return Result.Success(SepayEvidenceIngestionOutcome.DuplicateSkipped);

            logger.LogWarning("Xung đột bằng chứng giao dịch {Id}.", evidence.ProviderTransactionId);
            return Result.Failure<SepayEvidenceIngestionOutcome>(Error.Conflict("Reconciliation.EvidenceCollision", "Định danh giao dịch đã có bằng chứng khác."));
        }

        if (evidence.IsOutgoing && (outflows is null || !await outflows.IsEnabledAsync(bank, companyId, expectedGateway, evidence.TransactionTime, ct)))
            return Result.Success(SepayEvidenceIngestionOutcome.OutgoingSkipped);

        var transaction = BankTransaction.Receive(bank.Id, evidence, companyId);
        IReadOnlyList<BankTransaction> collisions = evidence.ReferenceCode is null ? [] : await repository.FindReferenceAsync(evidence.ReferenceCode, ct);
        if (transaction.HasReferenceCollision(collisions))
        {
            transaction.RequireManualCheck("REFERENCE_COLLISION");
        }
        else if (evidence.IsOutgoing)
        {
            await outflows!.MatchAsync(bank, transaction, clock.GetUtcNow().UtcDateTime, ct);
        }
        else
        {
            var codes = PaymentReconciliationPolicy.ExtractPaymentCodes(evidence.Content);
            var advanceCodes = AdvancePaymentCodes.Extract(evidence.Content);
            if (advanceCodes.Length > 0)
            {
                if (advances is not null && codes.Count == 0 && advanceCodes.Length == 1 &&
                    await advances.FindSessionByCodeAsync(bank.GroupId, advanceCodes[0], ct) is Guid sessionId &&
                    await advances.LoadSessionAsync(sessionId, true, ct) is { } session &&
                    session.AdvancePayments.FirstOrDefault(a => a.PaymentCode == advanceCodes[0]) is { } advance &&
                    advance.BankAccountId == bank.Id)
                {
                    var now = clock.GetUtcNow().UtcDateTime;
                    if (transaction.ConfirmAdvance(advance, session, now, null))
                    {
                        repository.AddLedger(GroupLedger.RecordAdvance(advance, advance.UserId, transaction.Id, now));
                    }
                    else
                    {
                        transaction.RequireManualCheck("ADVANCE_REVIEW");
                        advance.FlagReview(transaction.Id);
                        if (advance.Status == SessionAdvanceStatus.REVIEW)
                            session.Fees.SingleOrDefault(f => f.UserId == advance.UserId)?.SetAdvancePending(true);
                    }
                }
                else
                {
                    transaction.RequireManualCheck("ADVANCE_UNAVAILABLE");
                }

                if (transaction.ReconciliationStatus == ReconciliationStatus.MANUAL_CHECK)
                    transaction.RequestManualReview(bank.GroupId, clock.GetUtcNow().UtcDateTime);
                repository.AddTransaction(transaction);
                return Result.Success(transaction.ReconciliationStatus == ReconciliationStatus.MATCHED
                    ? SepayEvidenceIngestionOutcome.ImportedMatched
                    : SepayEvidenceIngestionOutcome.ImportedManualCheck);
            }

            var feeId = codes.Count == 1 ? await repository.FindFeeByPaymentCodeAsync(bank.GroupId, codes[0], ct) : null;
            if (feeId is Guid id)
            {
                var target = await repository.LoadForConfirmationAsync(bank.GroupId, id, null, evidence.ReferenceCode, ct);
                if (target is { } found)
                {
                    var decision = transaction.Confirm(found.Fee, found.Session, bank, expectedGateway, clock.GetUtcNow().UtcDateTime);
                    if (decision == PaymentReconciliationDecision.MATCHED)
                        repository.AddLedger(GroupLedger.CreateSessionFeeReceipt(found.Session, found.Fee, transaction));
                }
                else
                {
                    transaction.RequireManualCheck("FEE_UNAVAILABLE");
                }
            }
            else
            {
                transaction.RequireManualCheck(codes.Count > 1 ? "MULTIPLE_CODES" : codes.Count == 0 ? "MISSING_CODE" : "FEE_NOT_FOUND");
            }
        }

        if (!evidence.IsOutgoing && transaction.ReconciliationStatus == ReconciliationStatus.MANUAL_CHECK)
            transaction.RequestManualReview(bank.GroupId, clock.GetUtcNow().UtcDateTime);
        repository.AddTransaction(transaction);
        return Result.Success(transaction.ReconciliationStatus == ReconciliationStatus.MATCHED
            ? SepayEvidenceIngestionOutcome.ImportedMatched
            : SepayEvidenceIngestionOutcome.ImportedManualCheck);
    }
}
