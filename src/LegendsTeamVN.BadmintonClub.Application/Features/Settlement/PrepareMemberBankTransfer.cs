using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Settlement.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Settlement;

public sealed record PrepareMemberBankTransferCommand(Guid SessionId, Guid UserId) : ICommand<SessionSettlementResponse>;

public sealed class PrepareMemberBankTransferCommandHandler(ISessionRepository sessions, IPaymentRepository payments,
    ICurrentUserService currentUser, IOptionsMonitor<PaymentsOptions> options, IVietQrPayloadGenerator generator, TimeProvider clock)
    : ICommandHandler<PrepareMemberBankTransferCommand, SessionSettlementResponse>
{
    public async Task<Result<SessionSettlementResponse>> Handle(PrepareMemberBankTransferCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid actor)
            return Result.Failure<SessionSettlementResponse>(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập."));
        var session = await sessions.GetSettlementAsync(request.SessionId, true, ct);
        if (session is null) return Result.Failure<SessionSettlementResponse>(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        if (actor != request.UserId)
            return Result.Failure<SessionSettlementResponse>(Error.Forbidden("Settlement.Forbidden", "Chỉ thành viên mới có thể chọn phương thức thanh toán của mình."));
        if (!options.CurrentValue.Enabled || !options.CurrentValue.WritesEnabled || session.IsDeleted || !session.PublishedPreviewId.HasValue)
            return Result.Failure<SessionSettlementResponse>(Error.Conflict("Payments.SessionUnavailable", "Buổi chơi chưa sẵn sàng thanh toán."));
        var fee = session.Fees.FirstOrDefault(f => f.UserId == request.UserId && !f.IsDeleted);
        if (fee is null) return Result.Failure<SessionSettlementResponse>(Error.NotFound("Settlement.FeeNotFound", "Không tìm thấy khoản thu."));
        var valid = fee.ValidateBankTransferPreparation();
        if (valid.IsFailure) return Result.Failure<SessionSettlementResponse>(valid.Error);
        if (fee.PaymentRequestId.HasValue && fee.PaymentMethod == LegendsTeamVN.BadmintonClub.Domain.Enums.PaymentMethod.BANK_TRANSFER)
        {
            var access = fee.ValidateQrAccess();
            return access.IsFailure ? Result.Failure<SessionSettlementResponse>(access.Error) : Result.Success(SessionSettlementMapper.Map(session));
        }
        var banks = await payments.GetActiveBanksAsync(session.GroupId, true, ct);
        if (banks.Count != 1) return Result.Failure<SessionSettlementResponse>(Error.Conflict("Payments.BankUnavailable", "Nhóm cần đúng một tài khoản ngân hàng hoạt động."));
        var bank = banks[0];
        var snapshot = new PaymentBankSnapshot(bank.Id, bank.BankBin!, bank.BankName, bank.AccountNumber, bank.AccountHolder);
        var payload = generator.Generate(snapshot, fee.Amount, fee.PaymentCode);
        if (payload.IsFailure) return Result.Failure<SessionSettlementResponse>(payload.Error);
        var result = fee.PrepareBankTransfer(snapshot, payload.Value, clock.GetUtcNow().UtcDateTime);
        return result.IsFailure ? Result.Failure<SessionSettlementResponse>(result.Error) : Result.Success(SessionSettlementMapper.Map(session));
    }
}
