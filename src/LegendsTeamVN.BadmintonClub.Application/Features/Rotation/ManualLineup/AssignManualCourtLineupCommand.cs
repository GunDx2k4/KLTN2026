using FluentValidation;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Rotation.Responses;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Rotation.ManualLineup;

public sealed record AssignManualCourtLineupCommand(
    Guid SessionId,
    int CourtNumber,
    IReadOnlyList<Guid>? TeamA,
    IReadOnlyList<Guid>? TeamB,
    long? ExpectedRotationVersion) : ICommand<RotationResponse>;

public sealed class AssignManualCourtLineupCommandValidator : AbstractValidator<AssignManualCourtLineupCommand>
{
    public AssignManualCourtLineupCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty();
        RuleFor(x => x.CourtNumber).GreaterThan(0);
        RuleFor(x => x.ExpectedRotationVersion).NotNull().GreaterThanOrEqualTo(0);
        RuleFor(x => x).Must(x => UpdateManualLineupCommandValidator.HasValidTeams(x.TeamA, x.TeamB))
            .WithMessage("Đội hình phải là 2 vs 2, 2 vs 1 hoặc 1 vs 1 và không trùng người chơi.");
    }
}

public sealed class AssignManualCourtLineupCommandHandler(RotationService rotation)
    : ICommandHandler<AssignManualCourtLineupCommand, RotationResponse>
{
    public Task<Result<RotationResponse>> Handle(AssignManualCourtLineupCommand request, CancellationToken cancellationToken) =>
        rotation.AssignManualCourtLineupAsync(request.SessionId, request.CourtNumber, request.TeamA, request.TeamB,
            request.ExpectedRotationVersion, cancellationToken);
}
