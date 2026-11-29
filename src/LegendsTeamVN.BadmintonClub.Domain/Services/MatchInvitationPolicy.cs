using LegendsTeamVN.BadmintonClub.Domain.Enums;

namespace LegendsTeamVN.BadmintonClub.Domain.Services;

public sealed record MatchInvitationRoster(Guid SessionId, Guid MatchId, int CourtNumber, DateTime? TimeStart,
    IReadOnlyList<InvitationPlayer> Players);
public sealed record InvitationPlayer(Guid UserId, string Name, SideTeam Team);
public sealed record PersonalInvitation(InvitationPlayer? Teammate, IReadOnlyList<InvitationPlayer> Opponents);

public static class MatchInvitationPolicy
{
    public static PersonalInvitation ForPlayer(MatchInvitationRoster roster, Guid userId)
    {
        if (roster.Players.Count < 2 || roster.Players.Count > 4 ||
            roster.Players.Select(p => p.UserId).Distinct().Count() != roster.Players.Count)
            throw new InvalidOperationException("Stored invitation roster is invalid.");
        var self = roster.Players.Single(p => p.UserId == userId);
        var teammate = roster.Players.SingleOrDefault(p => p.UserId != userId && p.Team == self.Team);
        return new(teammate, roster.Players.Where(p => p.Team != self.Team).ToArray());
    }
}
