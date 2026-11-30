using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Confirm;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Identity.Abstractions;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Bookings;

public sealed class BookingPriorityServiceTests
{
    [Fact]
    public async Task ManualApprovalSkipsVipWithOverlappingBooking()
    {
        var session = new BadmintonSession(groupId: Guid.NewGuid(), title: "Buổi chơi", startTime: DateTime.UtcNow.AddHours(4), endTime: DateTime.UtcNow.AddHours(6), courtLocation: "Sân", maxPlayers: 4, deadlineBooking: DateTime.UtcNow.AddHours(2));
        var regular = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 1);
        var vip = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 2);
        session.Bookings.Add(regular);
        session.Bookings.Add(vip);
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>()).Returns(session);
        sessions.CanManageAttendanceAsync(session.GroupId, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        var user = Substitute.For<ICurrentUserService>();
        user.UserId.Returns(Guid.NewGuid());
        var priorities = Substitute.For<IBookingPriorityRepository>();
        priorities.GetRanksAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [regular.UserId] = 1, [vip.UserId] = 0 }));
        var bookings = Substitute.For<IBookingRepository>();
        bookings.HasOverlappingBookingAsync(vip.UserId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), session.Id, Arg.Any<CancellationToken>()).Returns(true);
        var handler = new ConfirmBookingCommandHandler(sessions, bookings, Substitute.For<IUserRepository>(), user, priorities: priorities);

        var result = await handler.Handle(new ConfirmBookingCommand(session.Id, regular.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.WAITING, vip.Status);
        Assert.Equal(BookingStatus.CONFIRMED, regular.Status);
    }

    [Fact]
    public async Task ManualApprovalCannotSkipAnEligibleVip()
    {
        var session = new BadmintonSession(groupId: Guid.NewGuid(), title: "Buổi chơi", startTime: DateTime.UtcNow.AddHours(4), endTime: DateTime.UtcNow.AddHours(6), courtLocation: "Sân", maxPlayers: 4, deadlineBooking: DateTime.UtcNow.AddHours(2));
        var regular = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 1);
        var vip = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 2);
        session.Bookings.Add(regular);
        session.Bookings.Add(vip);
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>()).Returns(session);
        sessions.CanManageAttendanceAsync(session.GroupId, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        var user = Substitute.For<ICurrentUserService>();
        user.UserId.Returns(Guid.NewGuid());
        var priorities = Substitute.For<IBookingPriorityRepository>();
        priorities.GetRanksAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [regular.UserId] = 1, [vip.UserId] = 0 }));
        var bookingRepo = Substitute.For<IBookingRepository>();
        var handler = new ConfirmBookingCommandHandler(sessions, bookingRepo, Substitute.For<IUserRepository>(), user, priorities: priorities);

        var result = await handler.Handle(new ConfirmBookingCommand(session.Id, regular.Id), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("Booking.QueueChanged", result.Error.Code);
        Assert.Equal(BookingStatus.WAITING, regular.Status);
    }

    [Fact]
    public async Task WaitingOrderReevaluatesMembershipAndKeepsFifoWithinRank()
    {
        var session = new BadmintonSession(groupId: Guid.NewGuid(), title: "Buổi chơi", startTime: DateTime.UtcNow.AddHours(4), endTime: DateTime.UtcNow.AddHours(6), courtLocation: "Sân", courtCount: 1, targetPlayerPerCourt: 4, maxPlayers: 4, deadlineBooking: DateTime.UtcNow.AddHours(2), status: SessionStatus.OPEN);
        var regular = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 1);
        var vip = new SessionBooking(session.Id, Guid.NewGuid(), status: BookingStatus.WAITING, queueOrder: 2);
        session.Bookings.Add(regular);
        session.Bookings.Add(vip);
        var repository = Substitute.For<IBookingPriorityRepository>();
        IReadOnlyDictionary<Guid, int> ranks = new Dictionary<Guid, int> { [regular.UserId] = 1, [vip.UserId] = 0 };
        repository.GetRanksAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(ranks));

        var first = await BookingPriorityService.OrderAsync(session, repository, DateTime.UtcNow, CancellationToken.None);
        Assert.Equal(vip.Id, first[0].Id);
        ranks = new Dictionary<Guid, int> { [regular.UserId] = 1, [vip.UserId] = 1 };
        var second = await BookingPriorityService.OrderAsync(session, repository, DateTime.UtcNow, CancellationToken.None);
        Assert.Equal(regular.Id, second[0].Id);
    }
}
