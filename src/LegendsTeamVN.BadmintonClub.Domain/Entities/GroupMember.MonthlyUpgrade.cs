using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Domain.Entities;

public enum MonthlyUpgradeDecision
{
    Pending = 1, Approved, Rejected,
    DowngradePending, DowngradeApproved, DowngradeRejected,
    DowngradePendingAfterUpgrade, DowngradeRejectedAfterUpgrade,
    Withdrawn, DowngradeWithdrawn, DowngradeWithdrawnAfterUpgrade
}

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
        MemberType == "MONTHLY" && HasApprovedMonthlyUpgrade() && MonthlyExpiryDate is null;

    public bool HasApprovedMonthlyUpgrade() => MonthlyUpgradeStatus is MonthlyUpgradeDecision.Approved or
        MonthlyUpgradeDecision.DowngradePendingAfterUpgrade or MonthlyUpgradeDecision.DowngradeRejectedAfterUpgrade or
        MonthlyUpgradeDecision.DowngradeWithdrawnAfterUpgrade;

    public bool IsPendingDowngrade() => MonthlyUpgradeStatus is MonthlyUpgradeDecision.DowngradePending or
        MonthlyUpgradeDecision.DowngradePendingAfterUpgrade;

    public Result RequestMonthlyDowngrade(DateTime now)
    {
        if (IsDeleted || Status != ClubMemberStatus.ACTIVE || MemberType != "MONTHLY")
            return InvalidDowngradeMember();
        if (!IsPendingDowngrade()) StartMonthlyDowngrade(true, now);
        return Result.Success();
    }

    public Result ApproveMonthlyDowngrade(Guid? requestId, Guid actor, DateTime now)
    {
        if (requestId.HasValue && (requestId != MonthlyUpgradeRequestId || !IsPendingDowngrade()))
            return MonthlyUpgradeChanged();
        if (IsDeleted || Status != ClubMemberStatus.ACTIVE || MemberType != "MONTHLY")
            return InvalidDowngradeMember();
        if (!IsPendingDowngrade()) StartMonthlyDowngrade(false, now);
        UpdateMemberType("DAILY", null);
        FinishMonthlyUpgrade(MonthlyUpgradeDecision.DowngradeApproved, actor, now);
        return Result.Success();
    }

    public Result RequestMonthlyUpgrade(DateTime now)
    {
        if (IsDeleted || Status != ClubMemberStatus.ACTIVE || MemberType != "DAILY")
            return InvalidUpgradeMember();
        if (MonthlyUpgradeStatus == MonthlyUpgradeDecision.Pending)
            return Result.Success();
        StartMonthlyUpgrade(true, now);
        return Result.Success();
    }

    public bool CanWithdrawMonthlyUpgrade(Guid requestId) =>
        !IsDeleted && Status == ClubMemberStatus.ACTIVE && MonthlyUpgradeRequestedByMember == true &&
        MonthlyUpgradeRequestId == requestId &&
        (MemberType == "DAILY" && IsPendingMonthlyUpgrade(requestId) ||
         MemberType == "MONTHLY" && IsPendingDowngrade());

    public Result WithdrawMonthlyUpgrade(Guid requestId, DateTime now)
    {
        if (MonthlyUpgradeRequestId == requestId && MonthlyUpgradeStatus is MonthlyUpgradeDecision.Withdrawn or
            MonthlyUpgradeDecision.DowngradeWithdrawn or MonthlyUpgradeDecision.DowngradeWithdrawnAfterUpgrade)
            return Result.Success();
        if (!CanWithdrawMonthlyUpgrade(requestId)) return MonthlyUpgradeChanged();
        var status = !IsPendingDowngrade() ? MonthlyUpgradeDecision.Withdrawn : HasApprovedMonthlyUpgrade()
            ? MonthlyUpgradeDecision.DowngradeWithdrawnAfterUpgrade : MonthlyUpgradeDecision.DowngradeWithdrawn;
        FinishMonthlyUpgrade(status, UserId, now);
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

    public Result RejectMonthlyUpgrade(Guid requestId, Guid actor, string? reason, DateTime now, bool downgrade = false)
    {
        if (downgrade ? requestId != MonthlyUpgradeRequestId || !IsPendingDowngrade() : !IsPendingMonthlyUpgrade(requestId))
            return MonthlyUpgradeChanged();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            return Result.Failure(Error.Validation("MonthlyMembership.ReasonRequired", "Nhập lý do từ chối tối đa 1000 ký tự."));
        MonthlyUpgradeRejectionReason = reason.Trim();
        var status = !downgrade ? MonthlyUpgradeDecision.Rejected : HasApprovedMonthlyUpgrade()
            ? MonthlyUpgradeDecision.DowngradeRejectedAfterUpgrade : MonthlyUpgradeDecision.DowngradeRejected;
        FinishMonthlyUpgrade(status, actor, now);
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

    private void StartMonthlyDowngrade(bool fromMember, DateTime now)
    {
        var fromUpgrade = HasApprovedMonthlyUpgrade();
        StartMonthlyUpgrade(fromMember, now);
        MonthlyUpgradeStatus = fromUpgrade ? MonthlyUpgradeDecision.DowngradePendingAfterUpgrade : MonthlyUpgradeDecision.DowngradePending;
    }

    private void FinishMonthlyUpgrade(MonthlyUpgradeDecision status, Guid actor, DateTime now)
    {
        MonthlyUpgradeStatus = status;
        MonthlyUpgradeDecidedAt = now;
        MonthlyUpgradeDecidedBy = actor;
    }

    private static Result InvalidUpgradeMember() =>
        Result.Failure(Error.Conflict("MonthlyMembership.InvalidMember", "Thành viên không đủ tư cách đổi sang gói tháng."));
    private static Result InvalidDowngradeMember() =>
        Result.Failure(Error.Conflict("MonthlyMembership.InvalidMember", "Chỉ hội viên tháng đang hoạt động được hạ gói."));
    private static Result MonthlyUpgradeChanged() =>
        Result.Failure(Error.Conflict("MonthlyMembership.RequestChanged", "Lượt đổi gói đã được xử lý hoặc thay thế."));
}
