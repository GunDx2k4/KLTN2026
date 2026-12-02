using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Utilities.Results;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.UnitTests.Domain.Sessions;

public sealed class SessionAdvanceTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WaitlistedPlayerNeedsConfirmedDepositOnlyAfterPromotion()
    {
        var (session, advance, receipt) = NewPayment();
        var booking = Assert.Single(session.Bookings);
        booking.UpdateStatus(BookingStatus.WAITING);
        Assert.False(session.CanAdvance(booking.UserId, Now));
        Assert.False(session.RequiresBookingDeposit(booking));

        booking.UpdateStatus(BookingStatus.CONFIRMED);
        Assert.True(session.CanAdvance(booking.UserId, Now));
        Assert.True(session.RequiresBookingDeposit(booking));
        var actor = Guid.NewGuid();
        Assert.Equal("Advance.DepositRequired", session.ChangeAttendance(booking.UserId, BookingStatus.CHECKED_IN, actor, Now).Error.Code);
        Assert.Equal("Advance.DepositRequired", session.AdmitWalkIn(booking.UserId, actor, Now).Error.Code);
        Assert.True(receipt.ConfirmAdvance(advance, session, Now, null));
        Assert.True(session.ChangeAttendance(booking.UserId, BookingStatus.CHECKED_IN, actor, Now).IsSuccess);
    }

    [Theory]
    [InlineData(FeeMode.DYNAMIC)]
    [InlineData(FeeMode.FIXED)]
    public void UsesConfiguredDepositForEitherFeeMode(FeeMode mode)
    {
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi test", Now.AddHours(1), Now.AddHours(3), courtLocation: "Sân");
        var rule = new GroupFeeRule(session.GroupId, mode, dailyMemberFee: 75_000m);
        Assert.True(session.ConfigureAdvance(true, null, rule).IsFailure);
        Assert.True(session.ConfigureAdvance(true, 20_000m, rule).IsSuccess);
        var member = new GroupMember(session.GroupId, Guid.NewGuid(), Guid.NewGuid(), "MONTHLY", Now.AddDays(5));
        Assert.Equal(20_000m, session.QuoteAdvance(rule, member, (short)Gender.Female));
    }

    [Theory]
    [InlineData(70000, 50000, 0)]
    [InlineData(50000, 50000, 0)]
    [InlineData(40000, 40000, 10000)]
    public void AppliesOnlyUpToTheFinalFee(int finalFee, int expectedApplied, int expectedRefund)
    {
        var (session, advance, receipt) = NewPayment();
        Assert.True(receipt.ConfirmAdvance(advance, session, Now, null));
        advance.Allocate(finalFee, "Chốt sổ", Now);
        Assert.Equal(expectedApplied, advance.AppliedAmount);
        Assert.Equal(expectedRefund, advance.RefundDue);
        Assert.Equal(expectedRefund, advance.HeldAmount);
        Assert.False(receipt.ConfirmAdvance(advance, session, Now, null));
    }

    [Fact]
    public void CancellingPreservesTheReceiptUntilAnAssignedTreasurerConfirmsRefund()
    {
        var (session, advance, receipt) = NewPayment();
        Assert.True(receipt.ConfirmAdvance(advance, session, Now, null));
        var income = GroupLedger.RecordAdvance(advance, advance.UserId, receipt.Id, Now);
        session.CloseAdvances("Buổi đã hủy", Now);
        Assert.Equal(SessionAdvanceStatus.REFUND_PENDING, advance.Status);
        Assert.Equal(50_000, advance.HeldAmount);
        Assert.Equal(receipt.Id, income.BankTransactionId);

        var treasurer = Guid.NewGuid();
        Assert.True(advance.ClaimRefund(treasurer).IsFailure);
        Assert.True(advance.SetRefundAccount("Ngân hàng thử", "0123456789", "Người nộp").IsSuccess);
        Assert.True(advance.ClaimRefund(treasurer).IsSuccess);
        Assert.True(advance.ClaimRefund(Guid.NewGuid()).IsFailure);
        Assert.True(advance.CancelRefundProcessing(Guid.NewGuid()).IsFailure);
        Assert.True(advance.CancelRefundProcessing(treasurer).IsSuccess);
        Assert.Equal(SessionAdvanceStatus.REFUND_PENDING, advance.Status);
        Assert.Equal(50_000, advance.HeldAmount);
        Assert.True(advance.ClaimRefund(treasurer).IsSuccess);
        Assert.True(advance.ConfirmRefund(treasurer, 49_000, "REF-01", "Đã chuyển", Now).IsFailure);
        Assert.True(advance.ConfirmRefund(treasurer, 50_000, "REF-01", "Đã chuyển", Now).IsSuccess);
        var payment = GroupLedger.RecordAdvance(advance, treasurer, null, Now);
        Assert.Equal(50_000, payment.Amount);
        Assert.Equal(TransactionType.OUTFLOW, payment.TransactionType);
        Assert.Equal(0, advance.HeldAmount);
        Assert.True(advance.ConfirmRefund(treasurer, 50_000, "REF-01", "Đã chuyển", Now).IsSuccess);
    }

    [Theory]
    [InlineData(FeeMode.DYNAMIC)]
    [InlineData(FeeMode.FIXED)]
    public void RepublishingKeepsDepositAndRecalculatesRefundAndOutstandingAmount(FeeMode mode)
    {
        var (session, advance, receipt) = NewPayment();
        var user = new AppUser(advance.UserId, "Người chơi");
        var member = new GroupMember(session.GroupId, user.Id, Guid.NewGuid(), "DAILY");
        var actor = Guid.NewGuid();
        Assert.True(receipt.ConfirmAdvance(advance, session, Now, null));
        Assert.True(session.ChangeAttendance(user.Id, BookingStatus.CHECKED_IN, actor, session.StartTime).IsSuccess);
        var settledAt = session.EndTime;

        Result PublishFee(decimal price, bool republish, DateTime time) => session.PublishSettlement(
            new GroupFeeRule(session.GroupId, mode, dailyMemberFee: price), [user], [member], new(0, 0, price, 0),
            [], Guid.NewGuid(), new string('a', 64), actor, time, allowRepublish: republish);

        Assert.True(PublishFee(40_000, false, settledAt).IsSuccess);
        var fee = Assert.Single(session.Fees);
        Assert.Equal(40_000m, fee.AdvanceApplied);
        Assert.Equal(0m, fee.Amount);
        Assert.Equal(PaymentStatus.PAID, fee.PaymentStatus);
        Assert.Equal(10_000m, advance.RefundDue);

        Assert.True(PublishFee(70_000, true, settledAt.AddMinutes(1)).IsSuccess);
        Assert.Equal(50_000m, fee.AdvanceApplied);
        Assert.Equal(20_000m, fee.Amount);
        Assert.Equal(PaymentStatus.UNPAID, fee.PaymentStatus);
        Assert.Equal(0m, advance.RefundDue);

        Assert.True(PublishFee(50_000, true, settledAt.AddMinutes(2)).IsSuccess);
        Assert.Equal(50_000m, fee.AdvanceApplied);
        Assert.Equal(0m, fee.Amount);
        Assert.Equal(PaymentStatus.PAID, fee.PaymentStatus);

        Assert.True(PublishFee(70_000, true, settledAt.AddMinutes(3)).IsSuccess);
        fee.ConfirmCashPayment(session, actor, settledAt.AddMinutes(4));
        var changed = PublishFee(80_000, true, settledAt.AddMinutes(5));
        Assert.Equal("Settlement.PaidAdvanceFeeChanged", changed.Error.Code);
        Assert.Equal(20_000m, fee.Amount);
    }

    [Fact]
    public void LateTransferRequiresReviewAndRemainsRefundableAfterCancellation()
    {
        var (session, advance, receipt) = NewPayment();
        Assert.True(session.PrepareRotationDeletion(Now).IsSuccess);
        session.CloseAdvances("Buổi đã hủy", Now);
        Assert.False(receipt.ConfirmAdvance(advance, session, Now, null));
        advance.FlagReview(receipt.Id);
        Assert.True(receipt.ConfirmAdvance(advance, session, Now, Guid.NewGuid()));
        Assert.Equal(SessionAdvanceStatus.REFUND_PENDING, advance.Status);
        Assert.Equal(50_000, advance.RefundDue);
    }

    private static (BadmintonSession, SessionAdvancePayment, BankTransaction) NewPayment()
    {
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi test", Now.AddHours(1), Now.AddHours(3), courtLocation: "Sân");
        var rule = new GroupFeeRule(session.GroupId, FeeMode.DYNAMIC);
        Assert.True(session.ConfigureAdvance(true, 50_000m, rule).IsSuccess);
        var user = Guid.NewGuid();
        session.Bookings.Add(new SessionBooking(session.Id, user));
        var bankId = Guid.NewGuid();
        var advance = new SessionAdvancePayment(session, user, bankId, 50_000,
            "UNG 123456789AAA 123456789BBB", "vietqr");
        session.AdvancePayments.Add(advance);
        var transaction = BankTransaction.Receive(bankId, new PaymentReconciliationEvidence(91, "Test", "1234567",
            null, "in", 50_000, Now, "TEST-091", advance.PaymentCode));
        return (session, advance, transaction);
    }
}
