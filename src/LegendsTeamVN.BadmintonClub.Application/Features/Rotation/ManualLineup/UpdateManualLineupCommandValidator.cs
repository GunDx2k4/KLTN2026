using FluentValidation;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Rotation.ManualLineup;

public sealed class UpdateManualLineupCommandValidator : AbstractValidator<UpdateManualLineupCommand>
{
    public UpdateManualLineupCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty();
        RuleFor(x => x.MatchId).NotEmpty();
        RuleFor(x => x.ExpectedRotationVersion).NotNull().GreaterThanOrEqualTo(0);
        RuleFor(x => x).Must(x => HasValidTeams(x.TeamA, x.TeamB))
            .WithMessage("Đội hình phải là 2 vs 2, 2 vs 1 hoặc 1 vs 1 và không trùng người chơi.");
    }

    internal static bool HasValidTeams(IReadOnlyList<Guid>? teamA, IReadOnlyList<Guid>? teamB) =>
        teamA is { Count: 1 or 2 } && teamA.All(id => id != Guid.Empty) &&
        teamB is { Count: 1 or 2 } && teamB.All(id => id != Guid.Empty) &&
        ((teamA.Count == 2 && teamB.Count == 2) ||
         (teamA.Count == 2 && teamB.Count == 1) ||
         (teamA.Count == 1 && teamB.Count == 2) ||
         (teamA.Count == 1 && teamB.Count == 1)) &&
        teamA.Concat(teamB).Distinct().Count() == teamA.Count + teamB.Count;
}
