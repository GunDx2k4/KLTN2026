using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Domain.Entities;

public enum MonthlyUpgradeDecision { Pending = 1, Approved, Rejected }

public partial class GroupMember
{
    public Guid? MonthlyUpgradeRequestId { get; private set; }
    public MonthlyUpgradeDecision? MonthlyUpgradeStatus { get; private set; }
    public bool? MonthlyUpgradeRequestedByMember { get; private set; }
    public DateTime? MonthlyUpgradeRequestedAt { get; private set; }
    public DateTime? MonthlyUpgradeDecidedAt { get; private set; }
    public Guid? MonthlyUpgradeDecidedBy { get; private set; }
    public string? MonthlyUpgradeRejectionReason { get; private set; }

    public bool AwaitsFirstMonthlyCollection() =>
        MemberType == "MONTHLY" && MonthlyUpgradeStatus == MonthlyUpgradeDecision.Approved && MonthlyExpiryDate is null;

    public Result RequestMonthlyUpgrade(DateTime now)
    {
        if (IsDeleted || Status != ClubMemberStatus.ACTIVE || MemberType != "DAILY")
            return InvalidUpgradeMember();
        if (MonthlyUpgradeStatus == MonthlyUpgradeDecision.Pending)
            return Result.Success();
        StartMonthlyUpgrade(true, now);
        return Result.Success();
    }

    public Result ApproveMonthlyUpgrade(Guid? requestId, Guid actor, DateTime now)
    {
        if (requestId.HasValue && !IsPendingMonthlyUpgrade(requestId.Value))
            return MonthlyUpgradeChanged();
        if (IsDeleted || Status != ClubMemberStatus.ACTIVE || MemberType != "DAILY")
            return InvalidUpgradeMember();
        if (MonthlyUpgradeStatus != MonthlyUpgradeDecision.Pending)
            StartMonthlyUpgrade(false, now);
        MemberType = "MONTHLY";
        MonthlyMembershipSince = now;
        MonthlyExpiryDate = null;
        FinishMonthlyUpgrade(MonthlyUpgradeDecision.Approved, actor, now);
        return Result.Success();
    }

    public Result RejectMonthlyUpgrade(Guid requestId, Guid actor, string? reason, DateTime now)
    {
        if (!IsPendingMonthlyUpgrade(requestId))
            return MonthlyUpgradeChanged();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            return Result.Failure(Error.Validation("MonthlyMembership.ReasonRequired", "Nhập lý do từ chối tối đa 1000 ký tự."));
        MonthlyUpgradeRejectionReason = reason.Trim();
        FinishMonthlyUpgrade(MonthlyUpgradeDecision.Rejected, actor, now);
        return Result.Success();
    }

    public void ClearMonthlyUpgrade()
    {
        MonthlyUpgradeRequestId = null;
        MonthlyUpgradeStatus = null;
        MonthlyUpgradeRequestedByMember = null;
        MonthlyUpgradeRequestedAt = null;
        MonthlyUpgradeDecidedAt = null;
        MonthlyUpgradeDecidedBy = null;
        MonthlyUpgradeRejectionReason = null;
    }

    private bool IsPendingMonthlyUpgrade(Guid requestId) =>
        requestId == MonthlyUpgradeRequestId && MonthlyUpgradeStatus == MonthlyUpgradeDecision.Pending;

    private void StartMonthlyUpgrade(bool fromMember, DateTime now)
    {
        ClearMonthlyUpgrade();
        MonthlyUpgradeRequestId = Guid.NewGuid();
        MonthlyUpgradeRequestedByMember = fromMember;
        MonthlyUpgradeRequestedAt = now;
        MonthlyUpgradeStatus = MonthlyUpgradeDecision.Pending;
    }

    private void FinishMonthlyUpgrade(MonthlyUpgradeDecision status, Guid actor, DateTime now)
    {
        MonthlyUpgradeStatus = status;
        MonthlyUpgradeDecidedAt = now;
        MonthlyUpgradeDecidedBy = actor;
    }

    private static Result InvalidUpgradeMember() =>
        Result.Failure(Error.Conflict("MonthlyMembership.InvalidMember", "Thành viên không đủ tư cách đổi sang gói tháng."));
    private static Result MonthlyUpgradeChanged() =>
        Result.Failure(Error.Conflict("MonthlyMembership.RequestChanged", "Lượt nâng gói đã được xử lý hoặc thay thế."));
}
