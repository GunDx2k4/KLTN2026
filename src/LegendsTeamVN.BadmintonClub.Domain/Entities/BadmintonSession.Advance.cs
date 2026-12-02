using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Domain.Entities;

public partial class BadmintonSession
{
    public bool AdvanceEnabled { get; private set; }
    public decimal? AdvanceAmount { get; private set; }
    public virtual ICollection<SessionAdvancePayment> AdvancePayments { get; private set; } = new List<SessionAdvancePayment>();

    public Result ConfigureAdvance(bool enabled, decimal? amount, GroupFeeRule? rule)
    {
        if (!enabled && AdvancePayments.Any()) return Result.Failure(Error.Conflict("Advance.ConfigInUse", "Buổi đã có khoản ứng. Hãy giữ cấu hình đến khi chốt buổi."));
        var keepLegacyFixedAmount = AdvanceEnabled && AdvanceAmount is null && amount is null && rule?.FeeMode == FeeMode.FIXED;
        if (enabled && (rule is null || !keepLegacyFixedAmount &&
                (!amount.HasValue || !ValidAdvanceAmount(amount.Value))))
            return Result.Failure(Error.Validation("Advance.InvalidAmount", "Cần biểu phí và số tiền đặt cọc hợp lệ."));
        if (enabled && amount != AdvanceAmount && AdvancePayments.Any(a => !a.IsDeleted))
            return Result.Failure(Error.Conflict("Advance.ConfigInUse", "Buổi đã có khoản ứng nên chưa thể đổi số tiền đặt cọc."));
        AdvanceEnabled = enabled;
        AdvanceAmount = enabled ? amount : null;
        return Result.Success();
    }

    public bool CanAdvance(Guid user, DateTime now) => AdvanceEnabled && !IsDeleted && StartTime > now &&
        Status is SessionStatus.OPEN or SessionStatus.LOCKED && Bookings.Any(b =>
            IsActiveAdvanceBooking(b, user) && !IsExemptFromAdvance(b));

    public bool HasActiveAdvanceBooking(Guid user) => Bookings.Any(b => IsActiveAdvanceBooking(b, user));

    private bool IsActiveAdvanceBooking(SessionBooking booking, Guid user) =>
        booking.UserId == user && !booking.IsDeleted && (AdvanceAmount.HasValue || booking.RecruitmentId is null) &&
        booking.Status is BookingStatus.CONFIRMED or BookingStatus.CHECKED_IN;

    private bool IsExemptFromAdvance(SessionBooking booking)
    {
        var mode = Group?.FeeRules
            .OrderByDescending(r => r.AppliedAt).ThenByDescending(r => r.Id).FirstOrDefault()?.FeeMode;
        if (mode != FeeMode.DYNAMIC) return false;
        var isGuest = Group?.Members.Any(m => !m.IsDeleted && m.Status == ClubMemberStatus.ACTIVE &&
            m.UserId == booking.UserId && m.MemberType != "GUEST") != true;
        return IsFreeGuest(FeeMode.DYNAMIC, isGuest, booking, LatestActiveRecruitment());
    }

    public bool RequiresBookingDeposit(SessionBooking booking) =>
        AdvanceEnabled && AdvanceAmount.HasValue &&
        booking.Status is BookingStatus.CONFIRMED or BookingStatus.NO_SHOW && !IsExemptFromAdvance(booking) &&
        !AdvancePayments.Any(a => !a.IsDeleted && a.UserId == booking.UserId && a.Status == SessionAdvanceStatus.RECEIVED);

    public bool CanReleaseUnpaidBooking(SessionBooking booking, DateTime now) =>
        booking.SessionId == Id && !booking.IsDeleted &&
        booking.Status == BookingStatus.CONFIRMED && !booking.ReputationComputedAt.HasValue &&
        CanAdvance(booking.UserId, now) && RequiresBookingDeposit(booking);

    public bool HasReturnedDeposit(Guid user) =>
        AdvancePayments.Any(a => !a.IsDeleted && a.UserId == user &&
            a.Status is SessionAdvanceStatus.REFUND_PENDING or SessionAdvanceStatus.REFUNDED);

    public decimal QuoteAdvance(GroupFeeRule rule, GroupMember member, short gender)
    {
        if (AdvanceAmount is decimal amount) return amount;
        if (member.MemberType == "MONTHLY" && member.MonthlyExpiryDate >= StartTime && rule.FeeMode == FeeMode.FIXED)
            return 0m;
        if (rule.FeeMode == FeeMode.DYNAMIC) return AdvanceAmount.GetValueOrDefault();
        var net = Math.Max(0, rule.DailyMemberFee - (gender == (short)Gender.Female ? rule.FemaleDiscountDaily : 0));
        return rule.RoundRule > 0 ? decimal.Ceiling(net / rule.RoundRule) * rule.RoundRule : 0m;
    }

    public static bool ValidAdvanceAmount(decimal amount) =>
        LedgerBalance.IsValidAmount(amount) && amount <= 9999999999999m && amount == decimal.Truncate(amount);

    public void CloseAdvances(string reason, DateTime now, Guid? userId = null)
    {
        foreach (var advance in AdvancePayments.Where(a => !a.IsDeleted && (!userId.HasValue || a.UserId == userId)))
            advance.Close(reason, now);
    }
}
