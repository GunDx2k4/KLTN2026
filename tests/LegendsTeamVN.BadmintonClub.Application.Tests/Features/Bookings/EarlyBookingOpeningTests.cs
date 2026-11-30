using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.EarlyBooking;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using NSubstitute;
using Xunit;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Vote;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Recruitments.Join;
using LegendsTeamVN.BadmintonClub.Application.Tests.Common;
using LegendsTeamVN.BadmintonClub.Persistence.Repositories;
using LegendsTeamVN.BadmintonClub.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Domain.Enums;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Bookings;

public sealed class EarlyBookingOpeningTests
{
    [Fact]
    public async Task EarlyPushIsSuppressedWhenVipStatusExpiresBeforeDelivery()
    {
        var sessionId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var message = new OutboxMessage(PublicBookingPush.Kind, userId,
            JsonSerializer.Serialize(new PublicBookingPush(sessionId, groupId, 1, "title", "content", true)), DateTime.UtcNow);
        message.Claim(lease, DateTime.UtcNow);
        var outbox = Substitute.For<IOutboxRepository>();
        outbox.ClaimAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(message);
        var openings = Substitute.For<IPublicBookingOpeningRepository>();
        openings.CanDeliverEarlyAsync(sessionId, groupId, 1, Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(true);
        var priorities = Substitute.For<IBookingPriorityRepository>();
        priorities.GetRanksAsync(groupId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [userId] = 1 }));
        var sender = Substitute.For<INotificationService>();
        await using var provider = new ServiceCollection().AddSingleton(outbox).AddSingleton(openings)
            .AddSingleton(priorities).AddSingleton(sender).BuildServiceProvider();
        var worker = new PublicBookingNotificationWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<PublicBookingNotificationWorker>.Instance);

        await worker.DeliverOnceAsync(CancellationToken.None);

        await sender.DidNotReceiveWithAnyArgs().SendMulticastNotificationAsync(default!, default!, default!, default, default);
        await outbox.Received(1).CompleteAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FullSessionAcceptsRecruitmentApplicantIntoWaitingList()
    {
        using var db = TestDbContextFactory.Create();
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1, maxPlayers: 1, deadlineBooking: now.AddHours(3));
        var recruitment = new GuestRecruitment(session.Id, 1, status: RecruitmentStatus.FILLED);
        var applicant = new AppUser(Guid.NewGuid(), "Applicant");
        db.AddRange(session, recruitment, applicant, new SessionBooking(session.Id, Guid.NewGuid()));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var current = Substitute.For<ICurrentUserService>();
        current.UserId.Returns(applicant.Id);
        var handler = new JoinRecruitmentCommandHandler(new RecruitmentRepository(db), TestDbContextFactory.CreateAttendanceSessionRepository(db),
            new BookingRepository(db), new UserRepository(db), current, priorities: new BookingPriorityRepository(db));

        var result = await handler.Handle(new JoinRecruitmentCommand(recruitment.Id), CancellationToken.None);
        await db.SaveChangesAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.WAITING, result.Value.Status);
        Assert.Equal(1, result.Value.QueueOrder);
    }

    [Fact]
    public async Task WorkerDiscardsOutdatedOpeningBeforePush()
    {
        var sessionId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var message = new OutboxMessage(PublicBookingPush.Kind, userId,
            JsonSerializer.Serialize(new PublicBookingPush(sessionId, groupId, 1, "title", "content")), DateTime.UtcNow);
        message.Claim(lease, DateTime.UtcNow);
        var outbox = Substitute.For<IOutboxRepository>();
        outbox.ClaimAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(message);
        var openings = Substitute.For<IPublicBookingOpeningRepository>();
        openings.CanDeliverAsync(sessionId, groupId, userId, 1, Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(false);
        var sender = Substitute.For<INotificationService>();
        await using var provider = new ServiceCollection().AddSingleton(outbox).AddSingleton(openings).AddSingleton(sender).BuildServiceProvider();
        var worker = new PublicBookingNotificationWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<PublicBookingNotificationWorker>.Instance);

        await worker.DeliverOnceAsync(CancellationToken.None);

        await sender.DidNotReceiveWithAnyArgs().SendMulticastNotificationAsync(default!, default!, default!, default, default);
        await outbox.Received(1).CompleteAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GuestRecruitmentCannotBypassEarlyPeriod()
    {
        using var db = TestDbContextFactory.Create();
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1, deadlineBooking: now.AddHours(3));
        Assert.True(session.ConfigureEarlyBooking(true, 60, now, now.AddHours(3), true).IsSuccess);
        var recruitment = new GuestRecruitment(session.Id, 2);
        db.AddRange(session, recruitment);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var user = Substitute.For<ICurrentUserService>();
        var userId = Guid.NewGuid();
        user.UserId.Returns(userId);
        var priorities = Substitute.For<IBookingPriorityRepository>();
        priorities.GetRanksAsync(session.GroupId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [userId] = 2 }));
        var handler = new JoinRecruitmentCommandHandler(new RecruitmentRepository(db), TestDbContextFactory.CreateAttendanceSessionRepository(db),
            new BookingRepository(db), new UserRepository(db), user, priorities: priorities);

        var result = await handler.Handle(new JoinRecruitmentCommand(recruitment.Id), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("Booking.EarlyMembersOnly", result.Error.Code);
    }

    [Fact]
    public async Task RegularMemberCannotBookDuringEarlyPeriod()
    {
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1, deadlineBooking: now.AddHours(3));
        Assert.True(session.ConfigureEarlyBooking(true, 60, now, now.AddHours(3), true).IsSuccess);
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>()).Returns(session);
        var user = Substitute.For<ICurrentUserService>();
        var userId = Guid.NewGuid();
        user.UserId.Returns(userId);
        var priorities = Substitute.For<IBookingPriorityRepository>();
        priorities.GetRanksAsync(session.GroupId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int> { [userId] = 1 }));
        var handler = new VoteBookingCommandHandler(sessions, Substitute.For<IBookingRepository>(), Substitute.For<IUserRepository>(), user, priorities: priorities);

        var result = await handler.Handle(new VoteBookingCommand(session.Id), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("Booking.EarlyMembersOnly", result.Error.Code);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task OpeningIsProcessedOnlyOnce()
    {
        var now = new DateTime(2026, 11, 29, 2, 0, 0, DateTimeKind.Utc);
        var session = new BadmintonSession(Guid.NewGuid(), "Buổi", now.AddHours(4), now.AddHours(6), "Sân", courtCount: 1);
        Assert.True(session.ConfigureEarlyBooking(true, 30, now, now.AddHours(3), true).IsSuccess);
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>()).Returns(session);
        var openings = Substitute.For<IPublicBookingOpeningRepository>();
        openings.FindRecipientsAsync(session.Id, session.GroupId, Arg.Any<CancellationToken>()).Returns(new[] { Guid.NewGuid() });
        var notifications = Substitute.For<INotificationRepository>();
        var outbox = Substitute.For<IOutboxRepository>();
        var handler = new ProcessPublicBookingOpeningCommandHandler(sessions, openings, notifications, outbox, new FixedClock(now.AddMinutes(30)));

        Assert.True((await handler.Handle(new ProcessPublicBookingOpeningCommand(session.Id), CancellationToken.None)).IsSuccess);
        Assert.True((await handler.Handle(new ProcessPublicBookingOpeningCommand(session.Id), CancellationToken.None)).IsSuccess);
        notifications.Received(1).Add(Arg.Any<Notification>());
        outbox.Received(1).Add(Arg.Any<OutboxMessage>());
    }
}
