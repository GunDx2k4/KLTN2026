using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Clubs.MonthlyMembership;

public sealed record MonthlyMembershipPush(Guid GroupId, Guid UpgradeId, Guid RecipientId, bool Reviewer, string Title, string Content)
{
    public const string Kind = "MonthlyMembershipPush";
}

public static class MonthlyMembershipNotification
{
    public static void Add(ILedgerWriteRepository repository, Guid groupId, Guid upgradeId, Guid recipient,
        bool reviewer, string title, string content, DateTime now)
    {
        var push = new MonthlyMembershipPush(groupId, upgradeId, recipient, reviewer, title, content);
        repository.Add(new Notification(recipient, title, content, NotificationType.MONTHLY_MEMBERSHIP, "MonthlyMembershipUpgrade", upgradeId));
        repository.Add(new OutboxMessage(MonthlyMembershipPush.Kind, recipient, JsonSerializer.Serialize(push), now));
    }

}
