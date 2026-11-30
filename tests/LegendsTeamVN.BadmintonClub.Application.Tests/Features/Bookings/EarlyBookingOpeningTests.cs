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
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.Create;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Requests;
using Microsoft.EntityFrameworkCore;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.Update;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Bookings;

public sealed class EarlyBookingOpeningTests
{
    [Fact]
    public async Task ShorteningElapsedPeriodOpensAndNotifiesRemainingMembers()
    {
        using var db = TestDbContextFactory.Create();
        var created = DateTime.UtcNow;
        var club = new ClubGroup(groupName: "Test club");
        var role = new GroupRole(club.Id, "Member");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var session = new BadmintonSession(club.Id, "Early", created.AddHours(4), created.AddHours(6), "Court",
            courtCount: 1, deadlineBooking: created.AddHours(3));
        Assert.True(session.ConfigureEarlyBooking(true, 120, created, created.AddHours(3), true).IsSuccess);
        db.AddRange(club, role, user, session, new GroupMember(club.Id, user.Id, role.Id, "DAILY"));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var now = created.AddMinutes(3);
        var sessions = TestDbContextFactory.CreateAttendanceSessionRepository(db);
        var update = new UpdateSessionCommandHandler(sessions, new FixedClock(now));
        var request = new UpdateSessionRequest(session.Title, session.StartTime, session.EndTime, session.CourtLocation,
            session.CourtCount, session.MaxPlayers, session.DeadlineBooking, EarlyBookingEnabled: true, EarlyBookingMinutes: 1);
        Assert.True((await update.Handle(new UpdateSessionCommand(session.Id, request), CancellationToken.None)).IsSuccess);
        await db.SaveChangesAsync();
        var saved = await db.BadmintonSessions.SingleAsync(s => s.Id == session.Id);
        Assert.False(saved.IsEarlyBooking(now));
        var open = new ProcessPublicBookingOpeningCommandHandler(sessions, new PublicBookingOpeningRepository(db),
            new NotificationRepository(db), new OutboxRepository(db), new FixedClock(now));
        Assert.True((await open.Handle(new ProcessPublicBookingOpeningCommand(session.Id), CancellationToken.None)).IsSuccess);
        await db.SaveChangesAsync();
        Assert.Single(await db.Notifications.Where(n => n.UserId == user.Id).ToListAsync());
        Assert.Single(await db.OutboxMessages.Where(n => n.DestinationId == user.Id).ToListAsync());
    }

    [Fact]
    public async Task CreationNotifiesOnlyPaidVipAndOpeningNotifiesRemainingMembersOnce()
    {
        using var db = TestDbContextFactory.Create();
        var now = DateTime.UtcNow;
        var club = new ClubGroup(groupName: "Test club");
        var role = new GroupRole(club.Id, "Member");
        var vip = new AppUser(Guid.NewGuid(), "VIP");
        var ordinary = new AppUser(Guid.NewGuid(), "Ordinary");
        var unpaid = new AppUser(Guid.NewGuid(), "Unpaid");
        var inactive = new AppUser(Guid.NewGuid(), "Inactive", isActive: false);
        var booked = new AppUser(Guid.NewGuid(), "Already booked");
        var vipMember = new GroupMember(club.Id, vip.Id, role.Id);
        typeof(GroupMember).GetProperty(nameof(GroupMember.JoinedAt))!.SetValue(vipMember, now.AddYears(-1));
        typeof(GroupMember).GetProperty(nameof(GroupMember.MonthlyMembershipSince))!.SetValue(vipMember, now.AddYears(-1));
        var contribution = MonthlyContribution.Issue(vipMember, new GroupFeeRule(club.Id, monthlyFee: 100000m),
            (short)Gender.Male, MonthlyContribution.CurrentMonth(now), vip.Id, now).Value;
        Assert.True(contribution.ConfirmCollection(vipMember, 100000m, vip.Id, now).IsSuccess);
        db.AddRange(club, role, vip, ordinary, unpaid, inactive, booked, vipMember, contribution,
            new GroupMember(club.Id, ordinary.Id, role.Id, "DAILY"),
            new GroupMember(club.Id, unpaid.Id, role.Id, "MONTHLY"),
            new GroupMember(club.Id, inactive.Id, role.Id, "DAILY"),
            new GroupMember(club.Id, booked.Id, role.Id, "DAILY"));
        await db.SaveChangesAsync();
        var create = new CreateSessionCommandHandler(new SessionRepository(db), new ClubRepository(db),
            new ClubMemberRepository(db), new NotificationRepository(db), priorities: new BookingPriorityRepository(db),
            clock: new FixedClock(now), outbox: new OutboxRepository(db));
        var request = new CreateSessionRequest("Early", now.AddHours(4), now.AddHours(6), "Court",
            DeadlineBooking: now.AddHours(3), EarlyBookingEnabled: true, EarlyBookingMinutes: 30);

        var result = await create.Handle(new CreateSessionCommand(club.Id, request), CancellationToken.None);
        Assert.True(result.IsSuccess);
        await db.SaveChangesAsync();
        Assert.Equal(new[] { vip.Id }, await db.Notifications.Select(n => n.UserId).ToArrayAsync());
        Assert.Equal(new[] { vip.Id }, await db.OutboxMessages.Select(n => n.DestinationId).ToArrayAsync());

        db.SessionBookings.Add(new SessionBooking(result.Value, booked.Id));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var open = new ProcessPublicBookingOpeningCommandHandler(TestDbContextFactory.CreateAttendanceSessionRepository(db),
            new PublicBookingOpeningRepository(db), new NotificationRepository(db), new OutboxRepository(db), new FixedClock(now.AddMinutes(30)));
        Assert.True((await open.Handle(new ProcessPublicBookingOpeningCommand(result.Value), CancellationToken.None)).IsSuccess);
        await db.SaveChangesAsync();
        Assert.True((await open.Handle(new ProcessPublicBookingOpeningCommand(result.Value), CancellationToken.None)).IsSuccess);
        await db.SaveChangesAsync();
        var recipients = await db.Notifications.GroupBy(n => n.UserId).Select(g => new { UserId = g.Key, Count = g.Count() }).ToListAsync();
        Assert.Equal(3, recipients.Count);
        Assert.All(recipients, recipient => Assert.Equal(1, recipient.Count));
        Assert.Contains(recipients, recipient => recipient.UserId == ordinary.Id);
        Assert.Contains(recipients, recipient => recipient.UserId == unpaid.Id);
        Assert.DoesNotContain(recipients, recipient => recipient.UserId == inactive.Id);
        Assert.DoesNotContain(recipients, recipient => recipient.UserId == booked.Id);
    }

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
