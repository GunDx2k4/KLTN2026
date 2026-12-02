using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Settlement.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Settlement.MarkMemberPaid;

public sealed record BankReceiptRequest(decimal Amount);

public sealed record ConfirmMemberBankReceiptCommand(Guid SessionId, Guid UserId, BankReceiptRequest Receipt)
    : ICommand<SessionSettlementResponse>;

public sealed class ConfirmMemberBankReceiptCommandHandler(ISessionRepository sessions,
    IReconciliationRepository reconciliation, ICurrentUserService currentUser,
    IOptionsMonitor<ReconciliationOptions> options, TimeProvider clock)
    : ICommandHandler<ConfirmMemberBankReceiptCommand, SessionSettlementResponse>
{
    public async Task<Result<SessionSettlementResponse>> Handle(ConfirmMemberBankReceiptCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid actor)
            return Fail(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập."));

        if (request.Receipt.Amount <= 0)
            return Fail(Error.Validation("Settlement.InvalidBankReceipt", "Số tiền xác nhận phải lớn hơn 0."));

        var session = await sessions.GetSettlementAsync(request.SessionId, true, ct);
        if (session is null || session.IsDeleted || session.Group is not { IsActive: true, IsDeleted: false })
            return Fail(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        if (!await sessions.CanManageFinanceAsync(session.GroupId, actor, ct))
            return Fail(Error.Forbidden("Settlement.Forbidden", "Bạn không có quyền quản lý tài chính nhóm."));

        var fee = session.Fees.SingleOrDefault(x => x.UserId == request.UserId && !x.IsDeleted);
        if (fee is null) return Fail(Error.NotFound("Settlement.FeeNotFound", "Không tìm thấy khoản thu."));
        if (fee.PaymentStatus == PaymentStatus.PAID)
        {
            if (fee.PaymentMethod == PaymentMethod.BANK_TRANSFER && request.Receipt.Amount == fee.Amount &&
                await reconciliation.FindLedgerByFeeIdAsync(fee.Id, ct) is { BankTransactionId: Guid receiptId } &&
                await reconciliation.GetAsync(session.GroupId, receiptId, ct) is { IsManualReceipt: true } receipt &&
                receipt.MatchesFeeReceipt(fee))
                return Result.Success(SessionSettlementMapper.Map(session));
            return Fail(Error.Conflict("Settlement.AlreadyPaid", "Khoản thu đã được xác nhận thanh toán."));
        }
        if (!options.CurrentValue.WritesEnabled)
            return Fail(Error.Conflict("Reconciliation.WritesDisabled", "Xác nhận thanh toán đang tạm dừng."));

        var banks = session.Group.BankAccounts.Where(bank => bank.IsActive).ToArray();
        if (banks is not [{ BankBin: string bin } bank])
            return Fail(Error.Conflict("Payments.BankUnavailable", "CLB cần đúng một tài khoản ngân hàng đang hoạt động."));
        if (await sessions.HasConnectedSepayAsync(bank.Id, ct))
            return Fail(Error.Conflict("Settlement.SepayConnected", "CLB đang kết nối SePay. Hãy kiểm tra giao dịch ở màn đối soát."));
        var snapshot = new PaymentBankSnapshot(bank.Id, bin, bank.BankName, bank.AccountNumber, bank.AccountHolder);
        var confirmed = fee.ConfirmBankReceipt(session, snapshot, request.Receipt.Amount, actor, clock.GetUtcNow().UtcDateTime);
        if (confirmed.IsFailure) return Fail(confirmed.Error);

        var evidence = BankTransaction.RecordManualReceipt(fee, bank, actor);
        reconciliation.AddTransaction(evidence);
        reconciliation.AddLedger(GroupLedger.CreateSessionFeeReceipt(session, fee, evidence));
        return Result.Success(SessionSettlementMapper.Map(session) with { CanConfirmBankReceipt = true });
    }

    private static Result<SessionSettlementResponse> Fail(Error error) => Result.Failure<SessionSettlementResponse>(error);
}
