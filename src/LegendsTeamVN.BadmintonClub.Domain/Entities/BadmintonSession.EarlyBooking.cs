using LegendsTeamVN.Core.Utilities.Results;

namespace LegendsTeamVN.BadmintonClub.Domain.Entities;

public partial class BadmintonSession
{
    public bool EarlyBookingEnabled { get; private set; }
    public DateTime? PublicBookingOpenAt { get; private set; }
    public DateTime? PublicBookingNotifiedAt { get; private set; }
    public int EarlyBookingVersion { get; private set; }
    public int? InitialEarlyBookingMinutes { get; private set; }

    public bool IsEarlyBooking(DateTime utcNow) => EarlyBookingEnabled && PublicBookingOpenAt > utcNow;

    public Result ConfigureEarlyBooking(bool enabled, int? minutes, DateTime now, DateTime deadline, bool creating)
    {
        if (now.Kind != DateTimeKind.Utc || deadline.Kind != DateTimeKind.Utc)
            return Result.Failure(Error.Validation("Session.InvalidEarlyBooking", "Thời gian phải sử dụng UTC."));
        if (!creating && !enabled && !EarlyBookingEnabled)
            return Result.Success();
        if (!creating && (!EarlyBookingEnabled || PublicBookingOpenAt is null || PublicBookingOpenAt <= now))
            return Result.Failure(Error.Conflict("Session.AlreadyPublic", "Buổi đã mở đăng ký chung, không thể mở lại giai đoạn ưu tiên."));
        if (enabled)
        {
            if (!minutes.HasValue || minutes.Value <= 0 || minutes.Value > 525600)
                return Result.Failure(Error.Validation("Session.InvalidEarlyBooking", "Thời gian ưu tiên phải là số phút dương hợp lệ."));
            var origin = creating ? now : CreatedOnUtc != default
                ? CreatedOnUtc.UtcDateTime
                : PublicBookingOpenAt!.Value.AddMinutes(-(InitialEarlyBookingMinutes ?? 0));
            var opening = origin.AddMinutes(minutes.Value);
            if (opening >= deadline)
                return Result.Failure(Error.Validation("Session.EarlyBookingDeadline", "Giờ mở đăng ký chung phải trước hạn đăng ký."));
            EarlyBookingEnabled = true;
            PublicBookingOpenAt = !creating && opening <= now ? now : opening;
            InitialEarlyBookingMinutes = minutes.Value;
        }
        else if (!creating)
        {
            EarlyBookingEnabled = false;
            PublicBookingOpenAt = now;
        }
        EarlyBookingVersion++;
        return Result.Success();
    }

    public void MarkPublicBookingNotified(DateTime now) => PublicBookingNotifiedAt = now;
}
