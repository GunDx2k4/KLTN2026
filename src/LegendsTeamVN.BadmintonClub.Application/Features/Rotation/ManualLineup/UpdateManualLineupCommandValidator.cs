using FluentValidation;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Rotation.ManualLineup;

public sealed class UpdateManualLineupCommandValidator : AbstractValidator<UpdateManualLineupCommand>
{
    public UpdateManualLineupCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty();
        RuleFor(x => x.MatchId).NotEmpty();
        RuleFor(x => x.ExpectedRotationVersion).NotNull().GreaterThanOrEqualTo(0);
        RuleFor(x => x.TeamA).Must(t => t is { Count: 1 or 2 } && t.All(id => id != Guid.Empty));
        RuleFor(x => x.TeamB).Must(t => t is { Count: 1 or 2 } && t.All(id => id != Guid.Empty));
        RuleFor(x => x).Must(x => x.TeamA is not null && x.TeamB is not null &&
            ((x.TeamA.Count == 2 && x.TeamB.Count == 2) ||
             (x.TeamA.Count == 2 && x.TeamB.Count == 1) ||
             (x.TeamA.Count == 1 && x.TeamB.Count == 2) ||
             (x.TeamA.Count == 1 && x.TeamB.Count == 1)) &&
            x.TeamA.Concat(x.TeamB).Distinct().Count() == x.TeamA.Count + x.TeamB.Count)
            .WithMessage("Đội hình phải là 2 vs 2, 2 vs 1 hoặc 1 vs 1 và không trùng người chơi.");
    }
}
