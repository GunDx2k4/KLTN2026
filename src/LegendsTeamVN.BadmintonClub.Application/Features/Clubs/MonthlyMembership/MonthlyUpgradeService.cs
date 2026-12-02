using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Clubs.MonthlyMembership;

public sealed record MonthlyUpgradeThresholds(int? MinimumReputation, int? MinimumSessions)
{
    public static MonthlyUpgradeThresholds From(ClubGroup club) =>
        new(club.MonthlyUpgradeMinimumReputation, club.MonthlyUpgradeMinimumSessions);
}

public sealed record MonthlyUpgradeConditions(Guid UserId, string DisplayName, MonthlyUpgradeThresholds Thresholds,
    decimal? Reputation, int AttendanceCount, bool? ReputationMet, bool? AttendanceMet, IReadOnlyList<string> Blockers,
    Guid? RequestId, string? Status, DateTime? RequestedAt, string? RejectionReason,
    bool IsMonthlyMember = false, bool IsDowngradeRequest = false, bool CanDowngrade = false,
    decimal? MonthlyFee = null, decimal? CurrentMonthAmountDue = null, bool MonthlyBenefitsActive = false,
    bool CanManagePlan = false, bool CanWithdrawUpgrade = false)
{
    public bool CanUpgrade => Blockers.Count == 0;
}

public sealed record SaveMonthlyUpgradeThresholdsCommand(Guid GroupId, MonthlyUpgradeThresholds Thresholds)
    : ICommand<MonthlyUpgradeThresholds>;
public sealed record ReadMonthlyUpgradeConditionsQuery(Guid GroupId, Guid? UserId, Guid? RequestId = null) : IQuery<MonthlyUpgradeConditions>;
public sealed record ListPendingMonthlyUpgradesQuery(Guid GroupId, int Page = 1) : IQuery<MonthlyUpgradeQueue>;
public sealed record MonthlyUpgradeQueue(IReadOnlyList<MonthlyUpgradeConditions> Items, bool HasNextPage);
public sealed record SubmitMonthlyUpgradeCommand(Guid GroupId, bool Downgrade = false) : ICommand<Guid>;
public sealed record WithdrawMonthlyUpgradeCommand(Guid GroupId, Guid RequestId) : ICommand<Guid>;
public sealed record ReviewMonthlyUpgradeCommand(Guid GroupId, Guid UserId, Guid? RequestId, bool Approve, string? Reason, bool Downgrade = false)
    : ICommand<Guid>;

public sealed class MonthlyUpgradeService(IMonthlyMembershipRepository reads, ILedgerWriteRepository writes,
    IGroupAuthorizationService auth, ICurrentUserService current, IUserManagerService identity, TimeProvider clock)
{
    public async Task<Result<MonthlyUpgradeQueue>> Handle(ListPendingMonthlyUpgradesQuery request, CancellationToken ct)
    {
        const int pageSize = 20;
        if (current.UserId is not Guid actor) return Result.Failure<MonthlyUpgradeQueue>(Unauthorized());
        if (!await CanManage(request.GroupId, actor, ct)) return Result.Failure<MonthlyUpgradeQueue>(Forbidden());
        if (request.Page is < 1 or > int.MaxValue / pageSize)
            return Result.Failure<MonthlyUpgradeQueue>(Error.Validation("MonthlyMembership.InvalidPage", "Số trang không hợp lệ."));
        var club = await reads.FindActiveClubAsync(request.GroupId, ct);
        if (club is null) return Result.Failure<MonthlyUpgradeQueue>(MissingClub());
        var rows = await reads.ListPendingUpgradeMembersAsync(club.Id, (request.Page - 1) * pageSize, pageSize + 1, ct);
        var items = new List<MonthlyUpgradeConditions>(Math.Min(pageSize, rows.Count));
        foreach (var row in rows.Take(pageSize))
            items.Add(await Evaluate(club, row, ct));
        return Result.Success(new MonthlyUpgradeQueue(items, rows.Count > pageSize));
    }

    public async Task<Result<Guid>> Handle(SubmitMonthlyUpgradeCommand request, CancellationToken ct)
    {
        if (current.UserId is not Guid actor) return Result.Failure<Guid>(Unauthorized());
        if (!await writes.LockGroupAsync(request.GroupId, ct)) return Result.Failure<Guid>(MissingClub());
        if (!await reads.LockIdentityAsync(actor, ct)) return Result.Failure<Guid>(Forbidden());
        var club = await reads.FindActiveClubAsync(request.GroupId, ct);
        var member = await writes.LockMemberAsync(request.GroupId, actor, ct);
        var evidence = await reads.FindUpgradeMemberAsync(request.GroupId, actor, ct);
        if (club is null) return Result.Failure<Guid>(MissingClub());
        if (member is null || evidence is null) return Result.Failure<Guid>(MissingMember());
        if (request.Downgrade)
        {
            if (!evidence.User.IsActive || evidence.User.IsDeleted || !await IsAccountAvailable(actor))
                return Result.Failure<Guid>(Forbidden());
        }
        else
        {
            var conditions = await Evaluate(club, evidence, ct);
            if (!conditions.CanUpgrade) return Result.Failure<Guid>(Blocked(conditions));
        }
        if ((request.Downgrade ? member.IsPendingDowngrade() : member.MonthlyUpgradeStatus == MonthlyUpgradeDecision.Pending) &&
            member.MonthlyUpgradeRequestId is Guid existing)
            return Result.Success(existing);
        var now = clock.GetUtcNow().UtcDateTime;
        var result = request.Downgrade ? member.RequestMonthlyDowngrade(now) : member.RequestMonthlyUpgrade(now);
        if (result.IsFailure) return Result.Failure<Guid>(result.Error);
        var id = member.MonthlyUpgradeRequestId!.Value;
        foreach (var recipient in (await reads.GetReviewerIdsAsync(club.Id, ct)).Distinct().Where(x => x != actor))
            MonthlyMembershipNotification.Add(writes, club.Id, id, recipient, true,
                request.Downgrade ? "Có yêu cầu hạ xuống gói theo buổi" : "Có yêu cầu nâng hội viên tháng",
                request.Downgrade ? "Mở mục Yêu cầu đổi gói để xem chi tiết." : "Mở mục Yêu cầu nâng gói để xem điều kiện.", now);
        return Result.Success(id);
    }

    public async Task<Result<Guid>> Handle(WithdrawMonthlyUpgradeCommand request, CancellationToken ct)
    {
        if (current.UserId is not Guid actor) return Result.Failure<Guid>(Unauthorized());
        if (!await writes.LockGroupAsync(request.GroupId, ct)) return Result.Failure<Guid>(MissingClub());
        var member = await writes.LockMemberAsync(request.GroupId, actor, ct);
        if (member is null || member.MonthlyUpgradeRequestId != request.RequestId)
            return Result.Failure<Guid>(MissingMember());
        var result = member.WithdrawMonthlyUpgrade(request.RequestId, clock.GetUtcNow().UtcDateTime);
        return result.IsFailure ? Result.Failure<Guid>(result.Error) : Result.Success(request.RequestId);
    }

    public async Task<Result<Guid>> Handle(ReviewMonthlyUpgradeCommand request, CancellationToken ct)
    {
        if (current.UserId is not Guid actor) return Result.Failure<Guid>(Unauthorized());
        if (!await CanManage(request.GroupId, actor, ct)) return Result.Failure<Guid>(Forbidden());
        if (!await writes.LockGroupAsync(request.GroupId, ct)) return Result.Failure<Guid>(MissingClub());
        if (!await reads.LockIdentityAsync(actor, ct) || !await IsAccountAvailable(actor) ||
            !await CanManage(request.GroupId, actor, ct))
            return Result.Failure<Guid>(Forbidden());
        var member = await writes.LockMemberAsync(request.GroupId, request.UserId, ct);
        if (member is null || member.IsDeleted || member.Status != ClubMemberStatus.ACTIVE)
            return Result.Failure<Guid>(MissingMember());
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.Downgrade && request.Approve)
            return await ApproveDowngradeAsync(writes, member, request.RequestId, actor, now, ct);

        var desired = request.Approve ? MonthlyUpgradeDecision.Approved : MonthlyUpgradeDecision.Rejected;
        var alreadyDecided = request.Downgrade
            ? member.MonthlyUpgradeStatus is MonthlyUpgradeDecision.DowngradeRejected or MonthlyUpgradeDecision.DowngradeRejectedAfterUpgrade
            : member.MonthlyUpgradeStatus == desired;
        if (member.MonthlyUpgradeRequestId is Guid completed && alreadyDecided &&
            (completed == request.RequestId || (request.RequestId is null && request.Approve && member.MemberType == "MONTHLY")))
            return Result.Success(completed);

        Result result;
        if (request.Approve)
        {
            if (!await reads.LockIdentityAsync(request.UserId, ct)) return Result.Failure<Guid>(Forbidden());
            var club = await reads.FindActiveClubAsync(request.GroupId, ct);
            var evidence = await reads.FindUpgradeMemberAsync(request.GroupId, request.UserId, ct);
            if (club is null) return Result.Failure<Guid>(MissingClub());
            if (evidence is null) return Result.Failure<Guid>(MissingMember());
            var conditions = await Evaluate(club, evidence, ct);
            if (!conditions.CanUpgrade) return Result.Failure<Guid>(Blocked(conditions));
            result = member.ApproveMonthlyUpgrade(request.RequestId, actor, now);
        }
        else
        {
            if (request.RequestId is not Guid id)
                return Result.Failure<Guid>(Error.Validation("MonthlyMembership.RequestRequired", "Cần mã lượt yêu cầu."));
            result = member.RejectMonthlyUpgrade(id, actor, request.Reason, now, request.Downgrade);
        }
        if (result.IsFailure) return Result.Failure<Guid>(result.Error);
        var requestId = member.MonthlyUpgradeRequestId!.Value;
        MonthlyMembershipNotification.Add(writes, request.GroupId, requestId, member.UserId, false,
            request.Approve ? "Đã nâng lên hội viên tháng" : request.Downgrade
                ? "Yêu cầu hạ xuống gói theo buổi bị từ chối" : "Yêu cầu nâng hội viên tháng bị từ chối",
            "Mở mục Hội viên tháng để xem kết quả.", now);
        return Result.Success(requestId);
    }

    internal static async Task<Result<Guid>> ApproveDowngradeAsync(ILedgerWriteRepository writes, GroupMember member,
        Guid? requestId, Guid actor, DateTime now, CancellationToken ct)
    {
        if (member.MonthlyUpgradeStatus == MonthlyUpgradeDecision.DowngradeApproved &&
            member.MonthlyUpgradeRequestId is Guid completed && (!requestId.HasValue || requestId == completed))
            return Result.Success(completed);
        if (await writes.HasUnpaidContributionAsync(member.GroupId, member.UserId, ct))
            return Result.Failure<Guid>(Error.Conflict("Club.UnpaidMonthlyContribution", "Cần xử lý khoản phí tháng chưa thanh toán trước khi đổi gói."));
        var result = member.ApproveMonthlyDowngrade(requestId, actor, now);
        if (result.IsFailure) return Result.Failure<Guid>(result.Error);
        var id = member.MonthlyUpgradeRequestId!.Value;
        MonthlyMembershipNotification.Add(writes, member.GroupId, id, member.UserId, false,
            "Đã chuyển xuống gói theo buổi", "Mở mục Hội viên tháng để xem kết quả.", now);
        return Result.Success(id);
    }
    public async Task<Result<MonthlyUpgradeThresholds>> Handle(SaveMonthlyUpgradeThresholdsCommand request, CancellationToken ct)
    {
        if (current.UserId is not Guid actor) return Result.Failure<MonthlyUpgradeThresholds>(Unauthorized());
        var permission = GroupPermissions.Member.InfoUpdate;
        if (!await auth.HasCurrentPermissionAsync(actor, request.GroupId, permission, ct))
            return Result.Failure<MonthlyUpgradeThresholds>(Forbidden());
        if (!await writes.LockGroupAsync(request.GroupId, ct))
            return Result.Failure<MonthlyUpgradeThresholds>(MissingClub());
        if (!await reads.LockIdentityAsync(actor, ct) || !await IsAccountAvailable(actor) ||
            !await auth.HasCurrentPermissionAsync(actor, request.GroupId, permission, ct))
            return Result.Failure<MonthlyUpgradeThresholds>(Forbidden());
        var club = await reads.FindActiveClubAsync(request.GroupId, ct);
        if (club is null) return Result.Failure<MonthlyUpgradeThresholds>(MissingClub());
        var result = club.SetMonthlyUpgradeThresholds(request.Thresholds.MinimumReputation, request.Thresholds.MinimumSessions);
        return result.IsFailure ? Result.Failure<MonthlyUpgradeThresholds>(result.Error)
            : Result.Success(MonthlyUpgradeThresholds.From(club));
    }

    public async Task<Result<MonthlyUpgradeConditions>> Handle(ReadMonthlyUpgradeConditionsQuery request, CancellationToken ct)
    {
        if (current.UserId is not Guid actor) return Result.Failure<MonthlyUpgradeConditions>(Unauthorized());
        var target = request.RequestId is Guid id ? await reads.FindUpgradeRequestAsync(request.GroupId, id, ct) : null;
        if (request.RequestId.HasValue && target is null) return Result.Failure<MonthlyUpgradeConditions>(MissingMember());
        var userId = target?.UserId ?? request.UserId ?? actor;
        var canManagePlan = await CanManage(request.GroupId, actor, ct);
        if (userId != actor && !canManagePlan)
            return Result.Failure<MonthlyUpgradeConditions>(Forbidden());
        var club = await reads.FindActiveClubAsync(request.GroupId, ct);
        if (club is null) return Result.Failure<MonthlyUpgradeConditions>(MissingClub());
        var member = target ?? await reads.FindUpgradeMemberAsync(request.GroupId, userId, ct);
        if (member is null || (userId == actor && member.Status != ClubMemberStatus.ACTIVE))
            return Result.Failure<MonthlyUpgradeConditions>(MissingMember());
        var conditions = await Evaluate(club, member, ct);
        var rule = await reads.FindCurrentFeeRuleAsync(club.Id, ct);
        var quote = rule?.CalculateMonthlyContribution(member.User.Gender);
        var now = clock.GetUtcNow().UtcDateTime;
        var contribution = conditions.IsMonthlyMember
            ? await writes.FindMonthAsync(club.Id, userId, MonthlyContribution.CurrentMonth(now), ct)
            : null;
        return Result.Success(conditions with
        {
            MonthlyFee = quote is { IsSuccess: true } ? quote.Value : null,
            CurrentMonthAmountDue = contribution is { IsDeleted: false } ? contribution.GetOutstandingAmount() : null,
            MonthlyBenefitsActive = EffectiveMonthlyMembershipPolicy.IsEffectiveAt(member, contribution, club.Id, userId, now),
            CanManagePlan = canManagePlan,
            CanWithdrawUpgrade = userId == actor && member.MonthlyUpgradeRequestId is Guid requestId &&
                member.CanWithdrawMonthlyUpgrade(requestId)
        });
    }

    private async Task<MonthlyUpgradeConditions> Evaluate(ClubGroup club, GroupMember member, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var thresholds = MonthlyUpgradeThresholds.From(club);
        decimal? reputation = member.User.ReputationScore;
        var attendance = await reads.CountCompletedAttendanceAsync(club.Id, member.UserId, member.JoinedAt, now, ct);
        bool? reputationMet = thresholds.MinimumReputation is int minimum ? reputation >= minimum : null;
        bool? attendanceMet = thresholds.MinimumSessions is int sessions ? attendance >= sessions : null;
        var blockers = new List<string>();
        var monthly = member.MemberType == "MONTHLY";
        var active = member.Status == ClubMemberStatus.ACTIVE;
        if (!active || member.MemberType != "DAILY") blockers.Add("MemberNotEligible");
        var available = member.User.IsActive && !member.User.IsDeleted && await IsAccountAvailable(member.UserId);
        if (!available) blockers.Add("AccountUnavailable");
        if (reputationMet == false) blockers.Add("ReputationBelowMinimum");
        if (attendanceMet == false) blockers.Add("AttendanceBelowMinimum");
        var unpaid = await writes.HasUnpaidContributionAsync(club.Id, member.UserId, ct);
        if (unpaid) blockers.Add("UnpaidMonthlyContribution");
        var status = member.MonthlyUpgradeStatus;
        var downgrade = status is MonthlyUpgradeDecision.DowngradePending or MonthlyUpgradeDecision.DowngradePendingAfterUpgrade or
            MonthlyUpgradeDecision.DowngradeApproved or MonthlyUpgradeDecision.DowngradeRejected or MonthlyUpgradeDecision.DowngradeRejectedAfterUpgrade or
            MonthlyUpgradeDecision.DowngradeWithdrawn or MonthlyUpgradeDecision.DowngradeWithdrawnAfterUpgrade;
        var displayStatus = status switch
        {
            MonthlyUpgradeDecision.DowngradePending or MonthlyUpgradeDecision.DowngradePendingAfterUpgrade => "Pending",
            MonthlyUpgradeDecision.DowngradeApproved => "Approved",
            MonthlyUpgradeDecision.DowngradeRejected or MonthlyUpgradeDecision.DowngradeRejectedAfterUpgrade => "Rejected",
            MonthlyUpgradeDecision.DowngradeWithdrawn or MonthlyUpgradeDecision.DowngradeWithdrawnAfterUpgrade => "Withdrawn",
            _ => status?.ToString()
        };
        return new(member.UserId, member.User.FullName, thresholds, reputation, attendance, reputationMet, attendanceMet,
            blockers, member.MonthlyUpgradeRequestId, displayStatus,
            member.MonthlyUpgradeRequestedAt, member.MonthlyUpgradeRejectionReason, monthly, downgrade, monthly && active && !unpaid);
    }

    private Task<bool> CanManage(Guid groupId, Guid actor, CancellationToken ct) =>
        auth.HasCurrentPermissionAsync(actor, groupId, GroupPermissions.Member.RoleManage, ct);

    private async Task<bool> IsAccountAvailable(Guid userId)
    {
        var account = await identity.FindByIdAsync(userId);
        return account is not null && !(account.LockoutEnd > clock.GetUtcNow());
    }

    private static Error Unauthorized() => Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập.");
    private static Error Forbidden() => Error.Forbidden("MonthlyMembership.Forbidden", "Bạn không có quyền thực hiện thao tác này.");
    private static Error MissingClub() => Error.NotFound("Club.NotFound", "Không tìm thấy câu lạc bộ.");
    private static Error MissingMember() => Error.NotFound("ClubMember.NotFound", "Không tìm thấy thành viên.");
    private static Error Blocked(MonthlyUpgradeConditions conditions) => Error.Conflict("MonthlyMembership.ConditionsChanged",
        $"Thành viên chưa đủ điều kiện nâng gói. Hãy tải lại điều kiện ({string.Join(", ", conditions.Blockers)}).");
}

public sealed class MonthlyUpgradeCommandHandler(MonthlyUpgradeService service)
    : ICommandHandler<SaveMonthlyUpgradeThresholdsCommand, MonthlyUpgradeThresholds>,
      ICommandHandler<SubmitMonthlyUpgradeCommand, Guid>,
      ICommandHandler<WithdrawMonthlyUpgradeCommand, Guid>,
      ICommandHandler<ReviewMonthlyUpgradeCommand, Guid>
{
    public Task<Result<MonthlyUpgradeThresholds>> Handle(SaveMonthlyUpgradeThresholdsCommand request, CancellationToken ct) =>
        service.Handle(request, ct);
    public Task<Result<Guid>> Handle(SubmitMonthlyUpgradeCommand request, CancellationToken ct) => service.Handle(request, ct);
    public Task<Result<Guid>> Handle(WithdrawMonthlyUpgradeCommand request, CancellationToken ct) => service.Handle(request, ct);
    public Task<Result<Guid>> Handle(ReviewMonthlyUpgradeCommand request, CancellationToken ct) => service.Handle(request, ct);
}

public sealed class MonthlyUpgradeQueryHandler(MonthlyUpgradeService service)
    : IQueryHandler<ReadMonthlyUpgradeConditionsQuery, MonthlyUpgradeConditions>,
      IQueryHandler<ListPendingMonthlyUpgradesQuery, MonthlyUpgradeQueue>
{
    public Task<Result<MonthlyUpgradeConditions>> Handle(ReadMonthlyUpgradeConditionsQuery request, CancellationToken ct) =>
        service.Handle(request, ct);
    public Task<Result<MonthlyUpgradeQueue>> Handle(ListPendingMonthlyUpgradesQuery request, CancellationToken ct) =>
        service.Handle(request, ct);
}
