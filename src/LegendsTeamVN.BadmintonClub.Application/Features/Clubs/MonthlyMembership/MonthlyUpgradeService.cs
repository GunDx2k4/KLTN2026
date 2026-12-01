using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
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
    Guid? RequestId, string? Status, DateTime? RequestedAt, string? RejectionReason)
{
    public bool CanUpgrade => Blockers.Count == 0;
}

public sealed record SaveMonthlyUpgradeThresholdsCommand(Guid GroupId, MonthlyUpgradeThresholds Thresholds)
    : ICommand<MonthlyUpgradeThresholds>;
public sealed record ReadMonthlyUpgradeConditionsQuery(Guid GroupId, Guid? UserId, Guid? RequestId = null) : IQuery<MonthlyUpgradeConditions>;
public sealed record ListPendingMonthlyUpgradesQuery(Guid GroupId, int Page = 1) : IQuery<MonthlyUpgradeQueue>;
public sealed record MonthlyUpgradeQueue(IReadOnlyList<MonthlyUpgradeConditions> Items, bool HasNextPage);
public sealed record SubmitMonthlyUpgradeCommand(Guid GroupId) : ICommand<Guid>;
public sealed record ReviewMonthlyUpgradeCommand(Guid GroupId, Guid UserId, Guid? RequestId, bool Approve, string? Reason)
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
        var conditions = await Evaluate(club, evidence, ct);
        if (!conditions.CanUpgrade) return Result.Failure<Guid>(Blocked(conditions));
        if (member.MonthlyUpgradeStatus == MonthlyUpgradeDecision.Pending && member.MonthlyUpgradeRequestId is Guid existing)
            return Result.Success(existing);
        var now = clock.GetUtcNow().UtcDateTime;
        var result = member.RequestMonthlyUpgrade(now);
        if (result.IsFailure) return Result.Failure<Guid>(result.Error);
        var id = member.MonthlyUpgradeRequestId!.Value;
        foreach (var recipient in (await reads.GetReviewerIdsAsync(club.Id, ct)).Distinct().Where(x => x != actor))
            MonthlyMembershipNotification.Add(writes, club.Id, id, recipient, true,
                "Có yêu cầu nâng hội viên tháng", "Mở mục Yêu cầu nâng gói để xem điều kiện.", now);
        return Result.Success(id);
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
        var desired = request.Approve ? MonthlyUpgradeDecision.Approved : MonthlyUpgradeDecision.Rejected;
        if (member.MonthlyUpgradeRequestId is Guid completed && member.MonthlyUpgradeStatus == desired &&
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
            result = member.RejectMonthlyUpgrade(id, actor, request.Reason, now);
        }
        if (result.IsFailure) return Result.Failure<Guid>(result.Error);
        var requestId = member.MonthlyUpgradeRequestId!.Value;
        MonthlyMembershipNotification.Add(writes, request.GroupId, requestId, member.UserId, false,
            request.Approve ? "Đã nâng lên hội viên tháng" : "Yêu cầu nâng hội viên tháng bị từ chối",
            "Mở mục Hội viên tháng để xem kết quả.", now);
        return Result.Success(requestId);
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
        if (userId != actor && !await CanManage(request.GroupId, actor, ct))
            return Result.Failure<MonthlyUpgradeConditions>(Forbidden());
        var club = await reads.FindActiveClubAsync(request.GroupId, ct);
        if (club is null) return Result.Failure<MonthlyUpgradeConditions>(MissingClub());
        var member = target ?? await reads.FindUpgradeMemberAsync(request.GroupId, userId, ct);
        if (member is null || (userId == actor && member.Status != ClubMemberStatus.ACTIVE))
            return Result.Failure<MonthlyUpgradeConditions>(MissingMember());
        return Result.Success(await Evaluate(club, member, ct));
    }

    private async Task<MonthlyUpgradeConditions> Evaluate(ClubGroup club, GroupMember member, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var thresholds = MonthlyUpgradeThresholds.From(club);
        decimal? reputation = member.User.ReputationComputedAt.HasValue ? member.User.ReputationScore : null;
        var attendance = await reads.CountCompletedAttendanceAsync(club.Id, member.UserId, member.JoinedAt, now, ct);
        bool? reputationMet = thresholds.MinimumReputation is int minimum ? reputation >= minimum : null;
        bool? attendanceMet = thresholds.MinimumSessions is int sessions ? attendance >= sessions : null;
        var blockers = new List<string>();
        if (member.Status != ClubMemberStatus.ACTIVE || member.MemberType != "DAILY") blockers.Add("MemberNotEligible");
        if (!member.User.IsActive || member.User.IsDeleted || !await IsAccountAvailable(member.UserId)) blockers.Add("AccountUnavailable");
        if (reputationMet == false) blockers.Add(reputation is null ? "ReputationNotComputed" : "ReputationBelowMinimum");
        if (attendanceMet == false) blockers.Add("AttendanceBelowMinimum");
        if (await writes.HasUnpaidContributionAsync(club.Id, member.UserId, ct)) blockers.Add("UnpaidMonthlyContribution");
        return new(member.UserId, member.User.FullName, thresholds, reputation, attendance, reputationMet, attendanceMet,
            blockers, member.MonthlyUpgradeRequestId, member.MonthlyUpgradeStatus?.ToString(),
            member.MonthlyUpgradeRequestedAt, member.MonthlyUpgradeRejectionReason);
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
      ICommandHandler<ReviewMonthlyUpgradeCommand, Guid>
{
    public Task<Result<MonthlyUpgradeThresholds>> Handle(SaveMonthlyUpgradeThresholdsCommand request, CancellationToken ct) =>
        service.Handle(request, ct);
    public Task<Result<Guid>> Handle(SubmitMonthlyUpgradeCommand request, CancellationToken ct) => service.Handle(request, ct);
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
