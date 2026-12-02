using System.Text.Json.Serialization;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using LegendsTeamVN.BadmintonClub.Application.Features.Ledger;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Payments.Outflows;

public sealed record OutflowRequest(Guid RequestId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount, LedgerCategory Category, string Description,
    string RecipientBank, string RecipientAccount, string RecipientName, Guid? SessionId)
{
    public override string ToString() => nameof(OutflowRequest);
}
public sealed record OutflowConfirmation(Guid? OutflowId, Guid? LedgerId, LedgerCategory? Category, string? Description, string Reason);
public sealed record OutflowTransferReport(string Reference);
public sealed record OutflowWriteResult(Guid Id, string Status, Guid? LedgerId = null);
public sealed record OutflowView(Guid Id, string Status, decimal Amount, string Category, string Description, string Code,
    string RecipientBank, string RecipientAccount, string RecipientName, Guid? LedgerId, DateTime CreatedAt, string? ReportedReference)
{
    public static OutflowView From(ClubBankOutflow x) => new(x.Id,
        x.LedgerId.HasValue ? "MATCHED" : x.CancelledAt.HasValue ? "CANCELLED" : "PENDING", x.Amount,
        x.Category.ToString(), x.Description, x.Code, x.RecipientBank, x.RecipientAccount, x.RecipientName, x.LedgerId, x.CreatedAt, x.ReportedReference);
}

public sealed record CreateClubBankOutflowCommand(Guid GroupId, OutflowRequest Input) : ICommand<OutflowWriteResult>;
public sealed record ReportClubBankOutflowCommand(Guid GroupId, Guid Id, OutflowTransferReport Input) : ICommand<OutflowWriteResult>;
public sealed record CancelClubBankOutflowCommand(Guid GroupId, Guid Id) : ICommand<OutflowWriteResult>;
public sealed record ConfirmClubBankOutflowCommand(Guid GroupId, Guid TransactionId, OutflowConfirmation Input) : ICommand<OutflowWriteResult>;

public sealed class ClubBankOutflowCommandHandler(
    LedgerWriteSupport support, ILedgerWriteRepository ledger, IClubBankOutflowRepository outflows,
    IPaymentRepository payments, ISepaySetupRepository sepay, IOptionsMonitor<ReconciliationOptions> options,
    TimeProvider clock)
    : ICommandHandler<CreateClubBankOutflowCommand, OutflowWriteResult>,
      ICommandHandler<ReportClubBankOutflowCommand, OutflowWriteResult>,
      ICommandHandler<CancelClubBankOutflowCommand, OutflowWriteResult>,
      ICommandHandler<ConfirmClubBankOutflowCommand, OutflowWriteResult>
{
    public async Task<Result<OutflowWriteResult>> Handle(CreateClubBankOutflowCommand request, CancellationToken ct)
    {
        var access = await support.BeginAsync(request.GroupId, ct);
        if (access.IsFailure) return Result.Failure<OutflowWriteResult>(access.Error);

        var input = request.Input;
        var description = input.Description?.Trim() ?? "";
        var recipientBank = input.RecipientBank?.Trim() ?? "";
        var recipient = input.RecipientAccount?.Trim() ?? "";
        var name = input.RecipientName?.Trim() ?? "";
        if (input.RequestId == Guid.Empty || !ClubBankOutflow.ValidAmount(input.Amount) ||
            !ClubBankOutflow.IsExpenseCategory(input.Category) || description.Length is 0 or > 1000 ||
            recipientBank.Length is 0 or > 80 || name.Length is 0 or > 100 ||
            recipient.Length is < 5 or > 34 || !recipient.All(char.IsAsciiDigit))
            return Invalid("Thông tin khoản chi hoặc tài khoản nhận không hợp lệ.");

        var existing = await outflows.FindRequestAsync(request.GroupId, input.RequestId, ct);
        if (existing is not null)
        {
            if (existing.ActorId != access.Value || existing.Amount != input.Amount || existing.Category != input.Category ||
                existing.Description != description || existing.SessionId != input.SessionId ||
                existing.RecipientBank != recipientBank || existing.RecipientAccount != recipient || existing.RecipientName != name)
                return Conflict("Mã yêu cầu đã được dùng với nội dung khác.");
            return Success(existing);
        }

        if (input.SessionId is Guid session && !await ledger.SessionBelongsToGroupAsync(request.GroupId, session, ct))
            return Invalid("Buổi chơi không thuộc CLB.");
        if (!options.CurrentValue.Enabled || !options.CurrentValue.WritesEnabled)
            return Conflict("Đối soát SePay đang tạm dừng.");
        var banks = await payments.GetActiveBanksAsync(request.GroupId, false, ct);
        if (banks.Count != 1 || await sepay.GetConnectionAsync(banks[0].Id, ct) is not { Status: "CONNECTED", OutflowEnabledAt: not null })
            return Conflict("CLB cần kết nối SePay để đối soát khoản chi.");

        var balance = await ledger.GetBalanceAsync(request.GroupId, ct);
        var available = balance.CheckExpense(input.Amount);
        if (available.IsFailure) return Result.Failure<OutflowWriteResult>(available.Error);

        var outflow = ClubBankOutflow.Create(request.GroupId, banks[0].Id, access.Value, input.RequestId,
            input.Amount, input.Category, description, input.SessionId, recipientBank, recipient, name, clock.GetUtcNow().UtcDateTime);
        outflows.Add(outflow);
        return Success(outflow);
    }

    public async Task<Result<OutflowWriteResult>> Handle(ReportClubBankOutflowCommand request, CancellationToken ct)
    {
        var access = await support.BeginAsync(request.GroupId, ct);
        if (access.IsFailure) return Result.Failure<OutflowWriteResult>(access.Error);
        var reference = request.Input.Reference?.Trim().ToUpperInvariant() ?? "";
        if (reference.Length is 0 or > 100 || reference.Any(char.IsControl))
            return Invalid("Mã tham chiếu ngân hàng không hợp lệ.");
        var outflow = await outflows.FindAsync(request.GroupId, request.Id, ct);
        if (outflow is null) return Missing();
        if (outflow.CancelledAt.HasValue || outflow.LedgerId.HasValue)
            return Conflict("Khoản chi đã kết thúc.");
        outflow.Report(reference);
        return Success(outflow);
    }

    public async Task<Result<OutflowWriteResult>> Handle(CancelClubBankOutflowCommand request, CancellationToken ct)
    {
        var access = await support.BeginAsync(request.GroupId, ct);
        if (access.IsFailure) return Result.Failure<OutflowWriteResult>(access.Error);
        var outflow = await outflows.FindAsync(request.GroupId, request.Id, ct);
        if (outflow is null) return Missing();
        if (outflow.LedgerId.HasValue) return Conflict("Khoản chi đã ghi sổ.");
        if (outflow.CancelledAt.HasValue) return Success(outflow);
        if (await outflows.HasDebitEvidenceAsync(outflow, ct))
            return Conflict("Đã nhận được giao dịch liên quan. Hãy kiểm tra khoản chi trước khi hủy.");
        outflow.Cancel(access.Value, clock.GetUtcNow().UtcDateTime);
        return Success(outflow);
    }

    public async Task<Result<OutflowWriteResult>> Handle(ConfirmClubBankOutflowCommand request, CancellationToken ct)
    {
        var access = await support.BeginAsync(request.GroupId, ct);
        if (access.IsFailure) return Result.Failure<OutflowWriteResult>(access.Error);
        var input = request.Input;
        var note = input.Reason?.Trim() ?? "";
        var targets = (input.OutflowId.HasValue ? 1 : 0) + (input.LedgerId.HasValue ? 1 : 0) + (input.Category.HasValue ? 1 : 0);
        if (targets != 1 || note.Length is 0 or > 2000) return Invalid("Chọn một nguồn ghi chi và nhập lý do đối soát.");

        var tx = await outflows.FindTransactionAsync(request.GroupId, request.TransactionId, true, ct);
        if (tx is null) return Missing();
        if (tx.ReconciliationStatus == ReconciliationStatus.MATCHED)
        {
            var recordedId = await outflows.FindLedgerIdAsync(request.GroupId, tx.Id, ct);
            var requestedId = input.OutflowId is Guid target
                ? (await outflows.FindAsync(request.GroupId, target, ct))?.LedgerId : input.LedgerId;
            return recordedId.HasValue && (recordedId == requestedId || input.Category.HasValue &&
                tx.ReconciledBy == access.Value && tx.ReconciliationNote == note &&
                await outflows.FindExpenseAsync(request.GroupId, recordedId.Value, ct) is { } expense &&
                expense.Category == input.Category && expense.Description == input.Description?.Trim())
                ? Result.Success(new OutflowWriteResult(tx.Id, "MATCHED", recordedId))
                : Conflict("Giao dịch đã được đối soát.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (input.OutflowId is Guid id)
        {
            var outflow = await outflows.FindAsync(request.GroupId, id, ct);
            if (outflow is null || !outflow.Matches(tx)) return Conflict("Giao dịch không khớp khoản chi đang chờ.");
            return Result.Success(new OutflowWriteResult(tx.Id, "MATCHED",
                ClubBankOutflowReconciliation.Record(ledger, outflow, tx, access.Value, note, now)));
        }

        if (input.LedgerId is Guid ledgerId)
        {
            var existing = await outflows.FindExpenseAsync(request.GroupId, ledgerId, ct);
            if (existing is null || !tx.ConfirmExpense(access.Value, note, now) || !existing.LinkBankExpense(tx))
                return Conflict("Bút toán không khớp hoặc đã có giao dịch ngân hàng.");
            return Result.Success(new OutflowWriteResult(tx.Id, "MATCHED", existing.Id));
        }

        var description = input.Description?.Trim() ?? "";
        if (input.Category is not LedgerCategory category || !ClubBankOutflow.IsExpenseCategory(category) ||
            description.Length is 0 or > 1000) return Invalid("Hạng mục hoặc nội dung khoản chi không hợp lệ.");
        if (!tx.ConfirmExpense(access.Value, note, now)) return Conflict("Giao dịch không thể ghi chi.");
        var entry = GroupLedger.RecordBankExpense(request.GroupId, access.Value, tx, category, description, null, now);
        ledger.Add(entry);
        return Result.Success(new OutflowWriteResult(tx.Id, "MATCHED", entry.Id));
    }

    private static Result<OutflowWriteResult> Success(ClubBankOutflow x) =>
        Result.Success(new OutflowWriteResult(x.Id, OutflowView.From(x).Status, x.LedgerId));
    private static Result<OutflowWriteResult> Invalid(string message) =>
        Result.Failure<OutflowWriteResult>(Error.Validation("Ledger.InvalidExpense", message));
    private static Result<OutflowWriteResult> Conflict(string message) =>
        Result.Failure<OutflowWriteResult>(Error.Conflict("Ledger.OutflowConflict", message));
    private static Result<OutflowWriteResult> Missing() =>
        Result.Failure<OutflowWriteResult>(Error.NotFound("Ledger.OutflowNotFound", "Không tìm thấy khoản chi hoặc giao dịch."));
}
