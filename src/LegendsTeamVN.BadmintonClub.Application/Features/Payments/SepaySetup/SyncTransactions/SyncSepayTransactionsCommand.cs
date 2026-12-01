using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Payments.Responses;
using LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.Common;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using MediatR;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Payments.SepaySetup.SyncTransactions;

public sealed record SyncClubSepayTransactionsCommand(Guid GroupId) : IRequest<Result<SepaySyncResultResponse>>;

public sealed class SyncClubSepayTransactionsCommandHandler(
    ISepayTransactionSyncService syncService,
    ICurrentUserService currentUser)
    : IRequestHandler<SyncClubSepayTransactionsCommand, Result<SepaySyncResultResponse>>
{
    public Task<Result<SepaySyncResultResponse>> Handle(SyncClubSepayTransactionsCommand request, CancellationToken ct) =>
        SepaySetupResult.RunAsync(currentUser, (actor, token) => syncService.SyncClubAsync(request.GroupId, actor, token), ct);
}
