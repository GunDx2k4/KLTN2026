using FluentValidation;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Rotation.Responses;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Rotation.ManualLineup;

public sealed record ClearManualMatchCommand(
    Guid SessionId,
    Guid MatchId,
    long? ExpectedRotationVersion) : ICommand<RotationResponse>;

public sealed class ClearManualMatchCommandValidator : AbstractValidator<ClearManualMatchCommand>
{
    public ClearManualMatchCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty();
        RuleFor(x => x.MatchId).NotEmpty();
        RuleFor(x => x.ExpectedRotationVersion).NotNull().GreaterThanOrEqualTo(0);
    }
}

public sealed class ClearManualMatchCommandHandler(RotationService rotation)
    : ICommandHandler<ClearManualMatchCommand, RotationResponse>
{
    public Task<Result<RotationResponse>> Handle(ClearManualMatchCommand request, CancellationToken cancellationToken) =>
        rotation.ClearManualMatchAsync(request.SessionId, request.MatchId,
            request.ExpectedRotationVersion, cancellationToken);
}
