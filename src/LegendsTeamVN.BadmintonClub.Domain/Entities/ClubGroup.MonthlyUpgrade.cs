using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Domain.Entities;

public partial class ClubGroup
{
    public int? MonthlyUpgradeMinimumReputation { get; private set; }
    public int? MonthlyUpgradeMinimumSessions { get; private set; }

    public Result SetMonthlyUpgradeThresholds(int? reputation, int? sessions)
    {
        if (reputation is < 0 or > 100 || sessions is <= 0)
            return Result.Failure(Error.Validation("MonthlyMembership.InvalidPolicy", "Ngưỡng uy tín phải từ 0 đến 100 và số buổi tối thiểu phải lớn hơn 0."));

        MonthlyUpgradeMinimumReputation = reputation;
        MonthlyUpgradeMinimumSessions = sessions;
        return Result.Success();
    }
}
