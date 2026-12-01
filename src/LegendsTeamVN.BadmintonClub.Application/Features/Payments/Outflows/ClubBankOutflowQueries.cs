using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Payments.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Payments.Outflows;

public sealed record ListClubBankOutflowsQuery(Guid GroupId, int Page) : IQuery<IReadOnlyList<OutflowView>>;
public sealed record GetClubBankOutflowQuery(Guid GroupId, Guid Id) : IQuery<OutflowView>;
public sealed record ListClubBankOutflowReconciliationsQuery(Guid GroupId, int Page) : IQuery<IReadOnlyList<ReconciliationResponse>>;
public sealed record GetClubBankOutflowReconciliationQuery(Guid GroupId, Guid Id) : IQuery<ReconciliationResponse>;

public sealed class ClubBankOutflowQueryHandler(IClubBankOutflowRepository repository,
    ILedgerReadRepository access, ICurrentUserService current)
    : IQueryHandler<ListClubBankOutflowsQuery, IReadOnlyList<OutflowView>>,
      IQueryHandler<GetClubBankOutflowQuery, OutflowView>,
      IQueryHandler<ListClubBankOutflowReconciliationsQuery, IReadOnlyList<ReconciliationResponse>>,
      IQueryHandler<GetClubBankOutflowReconciliationQuery, ReconciliationResponse>
{
    public async Task<Result<IReadOnlyList<OutflowView>>> Handle(ListClubBankOutflowsQuery request, CancellationToken ct)
    {
        if (!await Allowed(request.GroupId, ct)) return Denied<IReadOnlyList<OutflowView>>();
        if (!ValidPage(request.Page)) return InvalidPage<IReadOnlyList<OutflowView>>();
        return Result.Success<IReadOnlyList<OutflowView>>((await repository.ListAsync(request.GroupId, request.Page, ct))
            .Select(OutflowView.From).ToArray());
    }

    public async Task<Result<OutflowView>> Handle(GetClubBankOutflowQuery request, CancellationToken ct)
    {
        if (!await Allowed(request.GroupId, ct)) return Denied<OutflowView>();
        return await repository.FindAsync(request.GroupId, request.Id, ct) is { } outflow
            ? Result.Success(OutflowView.From(outflow)) : Missing<OutflowView>();
    }

    public async Task<Result<IReadOnlyList<ReconciliationResponse>>> Handle(ListClubBankOutflowReconciliationsQuery request, CancellationToken ct)
    {
        if (!await Allowed(request.GroupId, ct)) return Denied<IReadOnlyList<ReconciliationResponse>>();
        if (!ValidPage(request.Page)) return InvalidPage<IReadOnlyList<ReconciliationResponse>>();
        return Result.Success<IReadOnlyList<ReconciliationResponse>>((await repository.ListTransactionsAsync(request.GroupId, request.Page, ct))
            .Select(ReconciliationResponse.From).ToArray());
    }

    public async Task<Result<ReconciliationResponse>> Handle(GetClubBankOutflowReconciliationQuery request, CancellationToken ct)
    {
        if (!await Allowed(request.GroupId, ct)) return Denied<ReconciliationResponse>();
        return await repository.FindTransactionAsync(request.GroupId, request.Id, false, ct) is { } tx
            ? Result.Success(ReconciliationResponse.From(tx)) : Missing<ReconciliationResponse>();
    }

    private async Task<bool> Allowed(Guid groupId, CancellationToken ct) =>
        current.UserId is Guid actor && await access.HasPermissionAsync(groupId, actor, GroupPermissions.Finance.LedgerManage, ct);

    private static bool ValidPage(int page) => page is > 0 and <= int.MaxValue / 50;
    private static Result<T> Denied<T>() => Result.Failure<T>(Error.Forbidden("Ledger.Forbidden", "Bạn không có quyền quản lý sổ quỹ."));
    private static Result<T> Missing<T>() => Result.Failure<T>(Error.NotFound("Ledger.OutflowNotFound", "Không tìm thấy khoản chi hoặc giao dịch."));
    private static Result<T> InvalidPage<T>() => Result.Failure<T>(Error.Validation("Ledger.InvalidPage", "Số trang vượt giới hạn."));
}
