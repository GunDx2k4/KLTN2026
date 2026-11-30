using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Requests;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.Update;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using Moq;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.UnitTests;

public sealed class SessionScheduleUpdateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    [Fact]
    public async Task CanExtendExpiredDeadlineBeforeSessionStarts()
    {
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi chơi", Now.AddHours(2).UtcDateTime,
            Now.AddHours(4).UtcDateTime, "Sân", deadlineBooking: Now.AddMinutes(-10).UtcDateTime);
        var repo = new Mock<ISessionRepository>();
        repo.Setup(x => x.GetAttendanceAsync(session.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var request = new UpdateSessionRequest(session.Title, session.StartTime, session.EndTime, session.CourtLocation,
            session.CourtCount, session.MaxPlayers, Now.AddHours(1));
        var result = await new UpdateSessionCommandHandler(repo.Object, new Clock()).Handle(new(session.Id, request), default);
        Assert.True(result.IsSuccess);
        Assert.Equal(Now.AddHours(1).UtcDateTime, session.DeadlineBooking);
    }

    [Fact]
    public async Task MovingStartReschedulesShortageChecks()
    {
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi chơi", Now.AddMinutes(20).UtcDateTime,
            Now.AddHours(2).UtcDateTime, "Sân", deadlineBooking: Now.AddMinutes(-10).UtcDateTime);
        Assert.True(session.ConfigureShortage(4, 120, session.MaxPlayers, false).IsSuccess);
        session.ScheduleShortageCheck();
        session.ProcessShortage(Now.UtcDateTime);
        Assert.True(session.ShortageFinalChecked);
        var repo = new Mock<ISessionRepository>();
        repo.Setup(x => x.GetAttendanceAsync(session.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var request = new UpdateSessionRequest(session.Title, Now.AddHours(4), Now.AddHours(6),
            session.CourtLocation, session.CourtCount, session.MaxPlayers, Now.AddHours(3));
        var result = await new UpdateSessionCommandHandler(repo.Object, new Clock()).Handle(new(session.Id, request), default);
        Assert.True(result.IsSuccess);
        Assert.False(session.ShortageFinalChecked);
        Assert.False(session.ShortageInitialChecked);
        Assert.Equal(Now.AddHours(2).UtcDateTime, session.NextShortageCheckAt);
    }

    [Theory]
    [InlineData(-1, 120, 240, SessionStatus.OPEN)]
    [InlineData(120, 120, 240, SessionStatus.OPEN)]
    [InlineData(30, 120, 100, SessionStatus.OPEN)]
    [InlineData(30, 120, 240, SessionStatus.PLAYING)]
    public async Task InvalidSchedulesAreRejectedWithoutChangingSession(int deadlineMinutes, int startMinutes, int endMinutes, SessionStatus status)
    {
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi chơi", Now.AddHours(2).UtcDateTime,
            Now.AddHours(4).UtcDateTime, "Sân", deadlineBooking: Now.AddMinutes(-10).UtcDateTime, status: status);
        var repo = new Mock<ISessionRepository>();
        repo.Setup(x => x.GetAttendanceAsync(session.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var request = new UpdateSessionRequest(session.Title, Now.AddMinutes(startMinutes), Now.AddMinutes(endMinutes),
            session.CourtLocation, session.CourtCount, session.MaxPlayers, Now.AddMinutes(deadlineMinutes));
        var result = await new UpdateSessionCommandHandler(repo.Object, new Clock()).Handle(new(session.Id, request), default);
        Assert.Equal("Session.InvalidSchedule", result.Error.Code);
        Assert.Equal(Now.AddMinutes(-10).UtcDateTime, session.DeadlineBooking);
        repo.Verify(x => x.Update(It.IsAny<BadmintonSession>()), Times.Never);
    }
}
