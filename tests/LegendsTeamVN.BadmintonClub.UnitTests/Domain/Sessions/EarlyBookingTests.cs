using LegendsTeamVN.BadmintonClub.Domain.Entities;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.UnitTests.Domain.Sessions;

public sealed class EarlyBookingTests
{
    [Fact]
    public void OpensExactlyAtServerTimeAndCannotBeReenabled()
    {
        var now = new DateTime(2026, 11, 29, 2, 0, 0, DateTimeKind.Utc);
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1);
        Assert.True(session.ConfigureEarlyBooking(true, 120, now, now.AddHours(3), true).IsSuccess);
        Assert.True(session.IsEarlyBooking(now.AddMinutes(119)));
        Assert.False(session.IsEarlyBooking(now.AddMinutes(120)));
        Assert.True(session.ConfigureEarlyBooking(true, 10, now.AddMinutes(120), now.AddHours(3), false).IsFailure);
    }

    [Fact]
    public void TurningOffEarlyOpensImmediatelyAndCannotReopenPriority()
    {
        var now = new DateTime(2026, 11, 29, 2, 0, 0, DateTimeKind.Utc);
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1);
        Assert.True(session.ConfigureEarlyBooking(true, 120, now, now.AddHours(3), true).IsSuccess);
        Assert.True(session.ConfigureEarlyBooking(false, null, now.AddMinutes(5), now.AddHours(3), false).IsSuccess);
        Assert.False(session.IsEarlyBooking(now.AddMinutes(5)));
        Assert.Equal(now.AddMinutes(5), session.PublicBookingOpenAt);
        Assert.True(session.ConfigureEarlyBooking(true, 10, now.AddMinutes(6), now.AddHours(3), false).IsFailure);
    }

    [Fact]
    public void OpeningAtDeadlineIsRejected()
    {
        var now = new DateTime(2026, 11, 29, 2, 0, 0, DateTimeKind.Utc);
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1);
        Assert.True(session.ConfigureEarlyBooking(true, 120, now, now.AddHours(2), true).IsFailure);
        Assert.False(session.EarlyBookingEnabled);
    }
}
