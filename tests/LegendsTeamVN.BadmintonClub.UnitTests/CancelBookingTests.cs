using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Cancel;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Identity.Abstractions;
using Moq;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.UnitTests;

public sealed class CancelBookingTests
{
    private static readonly DateTime Now = new(2026, 10, 17, 12, 0, 0, DateTimeKind.Utc);
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    [Theory]
    [InlineData(SessionStatus.LOCKED)]
    [InlineData(SessionStatus.PLAYING)]
    [InlineData(SessionStatus.CALCULATED)]
    [InlineData(SessionStatus.COMPLETED)]
    public async Task ClosedSessionDoesNotCancelOrPromote(SessionStatus status)
    {
        var (session, official, waiting, repo, handler) = Create(status, Now.AddMinutes(20));
        var result = await handler.Handle(new CancelBookingCommand(session.Id), default);
        Assert.Equal("Session.RegistrationClosed", result.Error.Code);
        Assert.Equal(BookingStatus.CONFIRMED, official.Status);
        Assert.Equal(BookingStatus.WAITING, waiting.Status);
        Assert.Equal(1, waiting.QueueOrder);
        repo.Verify(x => x.Update(It.IsAny<SessionBooking>()), Times.Never);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AtOrAfterDeadlineDoesNotCancelOrPromote(int seconds)
    {
        var (session, official, waiting, repo, handler) = Create(SessionStatus.OPEN, Now.AddSeconds(seconds));
        var result = await handler.Handle(new CancelBookingCommand(session.Id), default);
        Assert.Equal("Session.DeadlinePassed", result.Error.Code);
        Assert.Equal(BookingStatus.CONFIRMED, official.Status);
        Assert.Equal(BookingStatus.WAITING, waiting.Status);
        repo.Verify(x => x.Update(It.IsAny<SessionBooking>()), Times.Never);
    }

    [Fact]
    public async Task OpenSessionBeforeDeadlineStillCancelsAndPromotes()
    {
        var (session, official, waiting, _, handler) = Create(SessionStatus.OPEN, Now.AddSeconds(1));
        var result = await handler.Handle(new CancelBookingCommand(session.Id), default);
        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.ABSENT, official.Status);
        Assert.Equal(BookingStatus.CONFIRMED, waiting.Status);
        Assert.Equal(0, waiting.QueueOrder);
    }

    [Theory]
    [InlineData(false, ReputationCancellationSource.Booking)]
    [InlineData(true, ReputationCancellationSource.Recruitment)]
    public async Task ReleaseUnpaidDepositAfterDeadlineClosesDepositAndPromotesOnlyOnce(
        bool recruited, ReputationCancellationSource source)
    {
        var (session, official, waiting, repo, handler) = Create(SessionStatus.LOCKED, Now.AddMinutes(-1));
        if (recruited)
            official.AssignRecruitment(Guid.NewGuid());
        var advance = AddDeposit(session, official);
        var command = new CancelBookingCommand(session.Id, ReleaseUnpaidDeposit: true);

        Assert.True((await handler.Handle(command, default)).IsSuccess);
        Assert.True((await handler.Handle(command, default)).IsSuccess);
        Assert.Equal(SessionAdvanceStatus.CLOSED, advance.Status);
        Assert.Equal(BookingStatus.ABSENT, official.Status);
        Assert.Equal(BookingStatus.CONFIRMED, waiting.Status);
        Assert.Equal(source, Assert.Single(official.CancellationHistory).Source);
        repo.Verify(x => x.Update(waiting), Times.Once);
    }

    [Fact]
    public async Task ReleaseUnpaidDepositRejectsAnAlreadyVerifiedPayment()
    {
        var (session, official, waiting, repo, handler) = Create(SessionStatus.OPEN, Now.AddMinutes(1));
        var advance = AddDeposit(session, official);
        var receipt = BankTransaction.Receive(advance.BankAccountId, new PaymentReconciliationEvidence(
            91, "Test", "1234567", null, "in", 50_000m, Now, "TEST-091", advance.PaymentCode));
        Assert.True(receipt.ConfirmAdvance(advance, session, Now, null));

        var result = await handler.Handle(new CancelBookingCommand(session.Id, ReleaseUnpaidDeposit: true), default);
        Assert.Equal("Booking.DepositReleaseUnavailable", result.Error.Code);
        Assert.Equal(BookingStatus.CONFIRMED, official.Status);
        Assert.Equal(BookingStatus.WAITING, waiting.Status);
        Assert.Equal(SessionAdvanceStatus.RECEIVED, advance.Status);
        repo.Verify(x => x.Update(It.IsAny<SessionBooking>()), Times.Never);
    }

    private static SessionAdvancePayment AddDeposit(BadmintonSession session, SessionBooking booking)
    {
        var rule = new GroupFeeRule(session.GroupId, FeeMode.DYNAMIC);
        Assert.True(session.ConfigureAdvance(true, 50_000m, rule).IsSuccess);
        var advance = new SessionAdvancePayment(session, booking.UserId, Guid.NewGuid(), 50_000m,
            "UNG 123456789AAA 123456789BBB", "vietqr");
        session.AdvancePayments.Add(advance);
        return advance;
    }

    private static (BadmintonSession, SessionBooking, SessionBooking, Mock<IBookingRepository>, CancelBookingCommandHandler) Create(SessionStatus status, DateTime deadline)
    {
        var actor = Guid.NewGuid();
        var session = new BadmintonSession(Guid.NewGuid(), "Registration test", Now.AddMinutes(30), Now.AddHours(2), "Court", maxPlayers: 1, deadlineBooking: deadline, status: status);
        var official = new SessionBooking(session.Id, actor);
        var waiting = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 1);
        session.Bookings.Add(official);
        session.Bookings.Add(waiting);
        var sessions = new Mock<ISessionRepository>();
        sessions.Setup(x => x.GetAttendanceAsync(session.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var bookings = new Mock<IBookingRepository>();
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(x => x.UserId).Returns(actor);
        return (session, official, waiting, bookings, new CancelBookingCommandHandler(sessions.Object, bookings.Object, current.Object, new FixedClock()));
    }
}
