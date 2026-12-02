using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Outflows;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.Advance;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Payments.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Payments.Reconciliation.Webhook;

public sealed class ProcessSepayWebhookCommandHandler(IReconciliationRepository repository, ISepayWebhookCredentials credentials, TimeProvider clock,
    IOptionsMonitor<ReconciliationOptions> options, ILogger<ProcessSepayWebhookCommandHandler> logger, ISessionAdvanceRepository? advances = null,
    ClubBankOutflowReconciliation? outflows = null)
    : ICommandHandler<ProcessSepayWebhookCommand, SepayWebhookResponse>
{
    public async Task<Result<SepayWebhookResponse>> Handle(ProcessSepayWebhookCommand request, CancellationToken ct)
    {
        if (request.Verified is not { } verified)
            return Result.Failure<SepayWebhookResponse>(Error.Unauthorized("Reconciliation.Unverified", "Webhook chưa được xác thực."));
        if (!options.CurrentValue.Enabled || !options.CurrentValue.WritesEnabled) return SepayWebhookSecurityBehavior.Unavailable();
        var currentCredential = await credentials.GetAsync(request.BankAccountId, ct);
        if (currentCredential is null || currentCredential.ConnectionId != verified.ConnectionId ||
            currentCredential.CompanyId != verified.CompanyId || currentCredential.Gateway != verified.Gateway)
            return SepayWebhookSecurityBehavior.Unavailable();
        var bank = await repository.GetBankAsync(request.BankAccountId, ct);
        if (bank is null || PaymentReconciliationPolicy.CheckBank(bank, verified.Gateway, verified.Evidence) != PaymentReconciliationDecision.MATCHED)
            return Result.Failure<SepayWebhookResponse>(Error.Unauthorized("Reconciliation.BankBinding", "Tài khoản nhận đã thay đổi."));

        var ingested = await SepayEvidenceIngestion.IngestAsync(
            repository,
            advances,
            outflows,
            clock,
            logger,
            bank,
            verified.CompanyId,
            verified.Gateway,
            verified.Evidence,
            ct);

        return ingested.IsFailure
            ? Result.Failure<SepayWebhookResponse>(ingested.Error)
            : Result.Success(new SepayWebhookResponse(true));
    }
}
