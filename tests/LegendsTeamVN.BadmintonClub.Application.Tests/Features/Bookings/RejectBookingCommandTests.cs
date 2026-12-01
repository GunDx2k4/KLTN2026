using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Reject;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Identity.Abstractions;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Bookings;

public sealed class RejectBookingCommandTests
{
    [Fact]
    public async Task RejectWaitingBookingMovesToAbsentReindexesAndNotifiesWithoutReputationPenalty()
    {
        var now = DateTime.UtcNow;
        var hostId = Guid.NewGuid();
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi chơi test", now.AddHours(1), now.AddHours(3), "Sân 1", 1);
        var wait1 = new SessionBooking(session.Id, user1, status: BookingStatus.WAITING, queueOrder: 1);
        var wait2 = new SessionBooking(session.Id, user2, status: BookingStatus.WAITING, queueOrder: 2);
        session.Bookings.Add(wait1);
        session.Bookings.Add(wait2);

        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>()).Returns(session);
        sessions.CanManageAttendanceAsync(session.GroupId, hostId, Arg.Any<CancellationToken>()).Returns(true);
        var bookings = Substitute.For<IBookingRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        currentUser.UserId.Returns(hostId);
        var realtime = Substitute.For<ISessionRealtimePublisher>();
        var notifications = Substitute.For<INotificationRepository>();

        var handler = new RejectBookingCommandHandler(
            sessions,
            bookings,
            currentUser,
            TimeProvider.System,
            sessionRealtimePublisher: realtime,
            notificationRepository: notifications);

        var result = await handler.Handle(new RejectBookingCommand(session.Id, wait1.Id, "Không phù hợp trình độ"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.ABSENT, wait1.Status);
        Assert.Equal(0, wait1.QueueOrder);
        Assert.Equal(BookingStatus.WAITING, wait2.Status);
        Assert.Equal(1, wait2.QueueOrder);
        await realtime.Received(1).BookingUpdatedAsync(session.Id, user1, "REJECTED", Arg.Any<CancellationToken>());
        notifications.Received(1).Add(Arg.Is<Notification>(n =>
            n.UserId == user1 && n.Content.Contains("Không phù hợp trình độ")));
    }

    [Theory]
    [InlineData("forbidden")]
    [InlineData("confirmed")]
    [InlineData("completed")]
    public async Task RejectBookingRejectsInvalidRequestsSafely(string scenario)
    {
        var now = DateTime.UtcNow;
        var hostId = Guid.NewGuid();
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi chơi", now.AddHours(1), now.AddHours(3), "Sân 1", 1);
        if (scenario == "completed") session.UpdateStatus(SessionStatus.COMPLETED);
        var booking = new SessionBooking(
            session.Id,
            Guid.NewGuid(),
            status: scenario == "confirmed" ? BookingStatus.CONFIRMED : BookingStatus.WAITING,
            queueOrder: scenario == "confirmed" ? 0 : 1);
        session.Bookings.Add(booking);

        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>()).Returns(session);
        sessions.CanManageAttendanceAsync(session.GroupId, hostId, Arg.Any<CancellationToken>()).Returns(scenario != "forbidden");
        var bookings = Substitute.For<IBookingRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        currentUser.UserId.Returns(hostId);

        var handler = new RejectBookingCommandHandler(sessions, bookings, currentUser, TimeProvider.System);
        var result = await handler.Handle(new RejectBookingCommand(session.Id, booking.Id), default);

        Assert.True(result.IsFailure);
    }
}
