using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Confirm;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Identity.Abstractions;
using NSubstitute;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.EarlyBooking;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Vote;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Cancel;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.Update;
using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Requests;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Reputation;

public sealed class BookingPriorityPostgresTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [ReputationIntegrationFact]
    public async Task ShorteningElapsedEarlyPeriodOpensImmediatelyOnPostgres()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var created = DateTime.UtcNow;
        var club = new ClubGroup(groupName: "Early edit");
        var session = new BadmintonSession(club.Id, "Early", created.AddHours(4), created.AddHours(6), "Court",
            courtCount: 1, deadlineBooking: created.AddHours(3));
        Assert.True(session.ConfigureEarlyBooking(true, 120, created, created.AddHours(3), true).IsSuccess);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, session);
            seed.Entry(session).Property(s => s.CreatedOnUtc).CurrentValue = new DateTimeOffset(created);
            await seed.SaveChangesAsync();
        }
        var editedAt = created.AddMinutes(3);
        await using (var db = fixture.Open())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new UpdateSessionCommandHandler(new SessionRepository(db), new FixedClock(editedAt));
            var request = new UpdateSessionRequest(session.Title, session.StartTime, session.EndTime, session.CourtLocation,
                session.CourtCount, session.MaxPlayers, session.DeadlineBooking, EarlyBookingEnabled: true, EarlyBookingMinutes: 1);
            Assert.True((await handler.Handle(new UpdateSessionCommand(session.Id, request), CancellationToken.None)).IsSuccess);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await using var verify = fixture.Open();
        var saved = await verify.BadmintonSessions.SingleAsync(s => s.Id == session.Id);
        Assert.False(saved.IsEarlyBooking(editedAt));
        Assert.True(saved.PublicBookingOpenAt <= editedAt);
    }

    [ReputationIntegrationFact]
    public async Task CapacityIncreaseAndCancellationDoNotDuplicateOrOverfillPromotions()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Concurrent capacity");
        var players = Enumerable.Range(0, 5).Select(i => new AppUser(Guid.NewGuid(), $"Player {i}")).ToArray();
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Queue", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1, maxPlayers: 2, deadlineBooking: now.AddHours(2));
        var bookings = players.Select((user, i) => new SessionBooking(session.Id, user.Id,
            status: i < 2 ? BookingStatus.CONFIRMED : BookingStatus.WAITING, queueOrder: i < 2 ? 0 : i - 1)).ToArray();
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, session);
            seed.AddRange(players);
            seed.AddRange(bookings);
            await seed.SaveChangesAsync();
        }
        async Task Cancel()
        {
            await using var db = fixture.Open();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new CancelBookingCommandHandler(new SessionRepository(db), new BookingRepository(db), CurrentUser(players[0].Id),
                TimeProvider.System, priorities: new BookingPriorityRepository(db), notifications: new NotificationRepository(db), outbox: new OutboxRepository(db));
            Assert.True((await handler.Handle(new CancelBookingCommand(session.Id), CancellationToken.None)).IsSuccess);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        async Task Increase()
        {
            await using var db = fixture.Open();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new UpdateSessionCommandHandler(new SessionRepository(db), TimeProvider.System,
                priorities: new BookingPriorityRepository(db), bookings: new BookingRepository(db),
                notifications: new NotificationRepository(db), outbox: new OutboxRepository(db));
            var request = new UpdateSessionRequest(session.Title, session.StartTime, session.EndTime, session.CourtLocation,
                session.CourtCount, 3, session.DeadlineBooking);
            Assert.True((await handler.Handle(new UpdateSessionCommand(session.Id, request), CancellationToken.None)).IsSuccess);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await Task.WhenAll(Cancel(), Increase());
        await using var verify = fixture.Open();
        Assert.Equal(3, await verify.SessionBookings.CountAsync(b => b.SessionId == session.Id && b.Status == BookingStatus.CONFIRMED));
        Assert.Equal(2, await verify.OutboxMessages.CountAsync(m => m.Kind == "BookingPromotionPush"));
    }

    [ReputationIntegrationFact]
    public async Task ConcurrentCancellationsPromoteOnlyAvailableSlotsAndNotifyOnce()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Concurrent cancellation");
        var players = Enumerable.Range(0, 4).Select(i => new AppUser(Guid.NewGuid(), $"Player {i}")).ToArray();
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Queue", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1, maxPlayers: 2, deadlineBooking: now.AddHours(2));
        var bookings = players.Select((user, i) => new SessionBooking(session.Id, user.Id,
            status: i < 2 ? BookingStatus.CONFIRMED : BookingStatus.WAITING, queueOrder: i < 2 ? 0 : i - 1)).ToArray();
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, session);
            seed.AddRange(players);
            seed.AddRange(bookings);
            await seed.SaveChangesAsync();
        }
        async Task Cancel(Guid userId)
        {
            await using var db = fixture.Open();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new CancelBookingCommandHandler(new SessionRepository(db), new BookingRepository(db), CurrentUser(userId),
                TimeProvider.System, priorities: new BookingPriorityRepository(db), notifications: new NotificationRepository(db), outbox: new OutboxRepository(db));
            var result = await handler.Handle(new CancelBookingCommand(session.Id), CancellationToken.None);
            Assert.True(result.IsSuccess);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await Task.WhenAll(Cancel(players[0].Id), Cancel(players[1].Id));
        await using var verify = fixture.Open();
        Assert.Equal(2, await verify.SessionBookings.CountAsync(b => b.SessionId == session.Id && b.Status == BookingStatus.CONFIRMED));
        Assert.Equal(2, await verify.Notifications.CountAsync(n => n.ReferenceId == session.Id));
        Assert.Equal(2, await verify.OutboxMessages.CountAsync(m => m.Kind == "BookingPromotionPush"));
    }

    [ReputationIntegrationFact]
    public async Task ApprovalPermissionIsScopedToTheSessionsClub()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Owned club");
        var other = new ClubGroup(groupName: "Other club");
        var host = new AppUser(Guid.NewGuid(), "Host");
        var role = new GroupRole(club.Id, "Host");
        var membership = new GroupMember(club.Id, host.Id, role.Id, "DAILY");
        await using var db = fixture.Open();
        db.AddRange(club, other, host, role, membership);
        await db.SaveChangesAsync();
        var sessions = new SessionRepository(db);
        Assert.True(await sessions.CanManageAttendanceAsync(club.Id, host.Id));
        Assert.False(await sessions.CanManageAttendanceAsync(other.Id, host.Id));
        membership.UpdateStatus(ClubMemberStatus.LEAVED);
        await db.SaveChangesAsync();
        Assert.False(await sessions.CanManageAttendanceAsync(club.Id, host.Id));
    }

    [ReputationIntegrationFact]
    public async Task ConcurrentBookingsForSamePlayerCannotOverlap()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Overlap");
        var user = new AppUser(Guid.NewGuid(), "Player");
        var now = DateTime.UtcNow;
        var first = new BadmintonSession(club.Id, "First", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1, deadlineBooking: now.AddHours(2));
        var second = new BadmintonSession(club.Id, "Second", now.AddHours(4), now.AddHours(6), "Court", courtCount: 1, deadlineBooking: now.AddHours(2));
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, user, first, second);
            await seed.SaveChangesAsync();
        }
        async Task<bool> Book(Guid sessionId)
        {
            await using var db = fixture.Open();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new VoteBookingCommandHandler(new SessionRepository(db), new BookingRepository(db), new UserRepository(db),
                CurrentUser(user.Id), priorities: new BookingPriorityRepository(db));
            var result = await handler.Handle(new VoteBookingCommand(sessionId), CancellationToken.None);
            if (result.IsSuccess) await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return result.IsSuccess;
        }
        var results = await Task.WhenAll(Book(first.Id), Book(second.Id));
        Assert.Single(results.Where(x => x));
        await using var verify = fixture.Open();
        Assert.Equal(1, await verify.SessionBookings.CountAsync(b => b.UserId == user.Id && b.Status == BookingStatus.CONFIRMED));
    }

    private static ICurrentUserService CurrentUser(Guid userId)
    {
        var current = Substitute.For<ICurrentUserService>();
        current.UserId.Returns(userId);
        return current;
    }

    [ReputationIntegrationFact]
    public async Task OpeningNotificationRollsBackWithSessionTransaction()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Rollback");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var role = new GroupRole(club.Id, "Member");
        var member = new GroupMember(club.Id, user.Id, role.Id, "DAILY");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Early", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1, deadlineBooking: now.AddHours(2));
        Assert.True(session.ConfigureEarlyBooking(true, 30, now.AddHours(-1), now.AddHours(2), true).IsSuccess);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, user, role, member, session);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlInterpolatedAsync($"UPDATE badminton_session SET public_booking_open_at = {now.AddMinutes(-30)} WHERE id_session = {session.Id}");
        }
        await using (var db = fixture.Open())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new ProcessPublicBookingOpeningCommandHandler(new SessionRepository(db), new PublicBookingOpeningRepository(db),
                new NotificationRepository(db), new OutboxRepository(db), TimeProvider.System);
            Assert.True((await handler.Handle(new ProcessPublicBookingOpeningCommand(session.Id), CancellationToken.None)).IsSuccess);
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        await using var verify = fixture.Open();
        Assert.Equal(0, await verify.Notifications.CountAsync(n => n.ReferenceId == session.Id));
        Assert.Equal(0, await verify.OutboxMessages.CountAsync(m => m.DestinationId == user.Id));
        Assert.Null((await verify.BadmintonSessions.SingleAsync(s => s.Id == session.Id)).PublicBookingNotifiedAt);
    }

    [ReputationIntegrationFact]
    public async Task PublicPushIsSuppressedAfterSessionOrMembershipChanges()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Delivery state");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var role = new GroupRole(club.Id, "Member");
        var member = new GroupMember(club.Id, user.Id, role.Id, "DAILY");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Early", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1, deadlineBooking: now.AddHours(2));
        Assert.True(session.ConfigureEarlyBooking(true, 30, now.AddHours(-1), now.AddHours(2), true).IsSuccess);
        await using var db = fixture.Open();
        db.AddRange(club, user, role, member, session);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE badminton_session SET public_booking_open_at = {now.AddMinutes(-30)} WHERE id_session = {session.Id}");
        var repository = new PublicBookingOpeningRepository(db);
        Assert.True(await repository.CanDeliverAsync(session.Id, club.Id, user.Id, session.EarlyBookingVersion, now, CancellationToken.None));
        member.UpdateStatus(ClubMemberStatus.LEAVED);
        await db.SaveChangesAsync();
        Assert.False(await repository.CanDeliverAsync(session.Id, club.Id, user.Id, session.EarlyBookingVersion, now, CancellationToken.None));
        member.UpdateStatus(ClubMemberStatus.ACTIVE);
        session.UpdateStatus(SessionStatus.LOCKED);
        await db.SaveChangesAsync();
        Assert.False(await repository.CanDeliverAsync(session.Id, club.Id, user.Id, session.EarlyBookingVersion, now, CancellationToken.None));
    }

    [ReputationIntegrationFact]
    public async Task EarlyBookingStartsWhenCreationTransactionCommits()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var now = DateTime.UtcNow;
        var club = new ClubGroup(groupName: "Commit clock");
        var session = new BadmintonSession(club.Id, "Early", now.AddHours(4), now.AddHours(6), "Court", courtCount: 1, deadlineBooking: now.AddHours(3));
        Assert.True(session.ConfigureEarlyBooking(true, 60, now, now.AddHours(3), true).IsSuccess);
        await using (var db = fixture.Open())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.AddRange(club, session);
            await db.SaveChangesAsync();
            await Task.Delay(250);
            var beforeCommit = DateTime.UtcNow;
            await transaction.CommitAsync();
            await using var verify = fixture.Open();
            var saved = await verify.BadmintonSessions.SingleAsync(s => s.Id == session.Id);
            Assert.True(saved.PublicBookingOpenAt >= beforeCommit.AddMinutes(60));
            Assert.True(saved.PublicBookingOpenAt < DateTime.UtcNow.AddMinutes(60).AddSeconds(5));
        }
    }

    [ReputationIntegrationFact]
    public async Task PriorityRepositoryRecognizesOnlyPaidCurrentMembership()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var now = DateTime.UtcNow;
        var club = new ClubGroup(groupName: "Paid membership");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var role = new GroupRole(club.Id, "Member");
        var member = new GroupMember(club.Id, user.Id, role.Id, "MONTHLY");
        typeof(GroupMember).GetProperty(nameof(GroupMember.JoinedAt))!.SetValue(member, now.AddYears(-1));
        typeof(GroupMember).GetProperty(nameof(GroupMember.MonthlyMembershipSince))!.SetValue(member, now.AddYears(-1));
        var issue = MonthlyContribution.Issue(member, new GroupFeeRule(club.Id, monthlyFee: 300000m),
            (short)Gender.Male, MonthlyContribution.CurrentMonth(now), user.Id, now);
        Assert.True(issue.IsSuccess);
        var contribution = issue.Value;
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, user, role, member, contribution);
            await seed.SaveChangesAsync();
        }
        await using (var db = fixture.Open())
        {
            var ranks = await new BookingPriorityRepository(db).GetRanksAsync(club.Id, [user.Id], now, CancellationToken.None);
            Assert.Equal(1, ranks[user.Id]);
            var storedMember = await db.GroupMembers.SingleAsync(m => m.Id == member.Id);
            var storedContribution = await db.MonthlyContributions.SingleAsync(c => c.Id == contribution.Id);
            Assert.True(storedContribution.ConfirmCollection(storedMember, 300000m, user.Id, now).IsSuccess);
            await db.SaveChangesAsync();
        }
        await using var verify = fixture.Open();
        var paidRanks = await new BookingPriorityRepository(verify).GetRanksAsync(club.Id, [user.Id], now, CancellationToken.None);
        Assert.Equal(0, paidRanks[user.Id]);
    }

    [ReputationIntegrationFact]
    public async Task PriorityDecisionLocksMembershipAgainstConcurrentChange()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Priority membership");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var role = new GroupRole(club.Id, "Member");
        var member = new GroupMember(club.Id, user.Id, role.Id, "DAILY");
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, user, role, member);
            await seed.SaveChangesAsync();
        }
        await using var first = fixture.Open();
        await using var second = fixture.Open();
        await using var transaction = await first.Database.BeginTransactionAsync();
        var ranks = await new BookingPriorityRepository(first).GetRanksAsync(club.Id, [user.Id], DateTime.UtcNow, CancellationToken.None);
        Assert.Equal(1, ranks[user.Id]);
        var changing = await second.GroupMembers.SingleAsync(m => m.Id == member.Id);
        changing.UpdateMemberType("MONTHLY", DateTime.UtcNow.AddMonths(1));
        var save = second.SaveChangesAsync();
        await Task.Delay(100);
        Assert.False(save.IsCompleted);
        await transaction.CommitAsync();
        await save.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [ReputationIntegrationFact]
    public async Task ConcurrentOpeningWorkersCreateOneNotificationPerMember()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Early opening");
        var user = new AppUser(Guid.NewGuid(), "Member");
        var role = new GroupRole(club.Id, "Member");
        var member = new GroupMember(club.Id, user.Id, role.Id, "DAILY");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Early", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1, deadlineBooking: now.AddHours(2));
        Assert.True(session.ConfigureEarlyBooking(true, 30, now.AddHours(-1), now.AddHours(2), true).IsSuccess);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, user, role, member, session);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlInterpolatedAsync($"UPDATE badminton_session SET public_booking_open_at = {now.AddMinutes(-30)} WHERE id_session = {session.Id}");
        }

        async Task Process()
        {
            await using var db = fixture.Open();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var handler = new ProcessPublicBookingOpeningCommandHandler(new SessionRepository(db), new PublicBookingOpeningRepository(db),
                new NotificationRepository(db), new OutboxRepository(db), TimeProvider.System);
            Assert.True((await handler.Handle(new ProcessPublicBookingOpeningCommand(session.Id), CancellationToken.None)).IsSuccess);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await Task.WhenAll(Process(), Process());
        await using var verify = fixture.Open();
        Assert.Equal(1, await verify.Notifications.CountAsync(n => n.UserId == user.Id && n.ReferenceId == session.Id));
        Assert.Equal(1, await verify.OutboxMessages.CountAsync(m => m.DestinationId == user.Id && m.Kind == PublicBookingPush.Kind));
    }

    [ReputationIntegrationFact]
    public async Task ConcurrentApprovalHandlersDoNotExceedCapacity()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Concurrent approvals");
        var first = new AppUser(Guid.NewGuid(), "First");
        var second = new AppUser(Guid.NewGuid(), "Second");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Concurrent", now.AddHours(3), now.AddHours(5), "Court", maxPlayers: 1);
        var a = new SessionBooking(session.Id, first.Id, status: BookingStatus.WAITING, queueOrder: 1);
        var b = new SessionBooking(session.Id, second.Id, status: BookingStatus.WAITING, queueOrder: 2);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, first, second, session, a, b);
            await seed.SaveChangesAsync();
        }

        async Task<bool> Approve(Guid bookingId)
        {
            await using var db = fixture.Open();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var realSessions = new SessionRepository(db);
            var sessions = Substitute.For<ISessionRepository>();
            sessions.GetAttendanceAsync(session.Id, true, Arg.Any<CancellationToken>())
                .Returns(call => realSessions.GetAttendanceAsync(session.Id, true, call.ArgAt<CancellationToken>(2)));
            sessions.CanManageAttendanceAsync(club.Id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
            var actor = Substitute.For<ICurrentUserService>();
            actor.UserId.Returns(Guid.NewGuid());
            var handler = new ConfirmBookingCommandHandler(sessions, new BookingRepository(db), new UserRepository(db), actor,
                priorities: new BookingPriorityRepository(db));
            var result = await handler.Handle(new ConfirmBookingCommand(session.Id, bookingId), CancellationToken.None);
            if (result.IsSuccess) await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return result.IsSuccess;
        }

        var results = await Task.WhenAll(Approve(a.Id), Approve(b.Id));
        Assert.Single(results.Where(x => x));
        await using var verify = fixture.Open();
        Assert.Equal(1, await verify.SessionBookings.CountAsync(x => x.SessionId == session.Id && x.Status == BookingStatus.CONFIRMED));
    }

    [ReputationIntegrationFact]
    public async Task MigrationPreservesLegacyQueueOrder()
    {
        await using var fixture = await ReputationTestDatabase.Create(migrate: false);
        await using var db = fixture.Open();
        var migrator = db.GetService<IMigrator>();
        var previous = db.Database.GetMigrations().TakeWhile(x => !x.EndsWith("AddBookingQueueEnteredAt")).Last();
        await migrator.MigrateAsync(previous);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE session_booking ADD COLUMN queue_entered_at timestamp with time zone NOT NULL DEFAULT now()");
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE badminton_session ADD COLUMN early_booking_enabled boolean NOT NULL DEFAULT false, ADD COLUMN early_booking_version integer NOT NULL DEFAULT 0, ADD COLUMN public_booking_open_at timestamp with time zone, ADD COLUMN public_booking_notified_at timestamp with time zone, ADD COLUMN initial_early_booking_minutes integer");
        var club = new ClubGroup(groupName: "Legacy queue");
        var first = new AppUser(Guid.NewGuid(), "First");
        var second = new AppUser(Guid.NewGuid(), "Second");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Legacy", now.AddHours(3), now.AddHours(5), "Court", courtCount: 1);
        var laterPosition = new SessionBooking(session.Id, second.Id, status: BookingStatus.WAITING, queueOrder: 2);
        var earlierPosition = new SessionBooking(session.Id, first.Id, status: BookingStatus.WAITING, queueOrder: 1);
        db.AddRange(club, first, second, session, laterPosition, earlierPosition);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE session_booking DROP COLUMN queue_entered_at");
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE badminton_session DROP COLUMN early_booking_enabled, DROP COLUMN early_booking_version, DROP COLUMN public_booking_open_at, DROP COLUMN public_booking_notified_at, DROP COLUMN initial_early_booking_minutes");
        await migrator.MigrateAsync();
        var waiting = await db.SessionBookings.OrderBy(b => b.QueueEnteredAt).Select(b => b.Id).ToListAsync();
        Assert.Equal(new[] { earlierPosition.Id, laterPosition.Id }, waiting);
        var restoredSession = await db.BadmintonSessions.SingleAsync(s => s.Id == session.Id);
        Assert.False(restoredSession.EarlyBookingEnabled);
        Assert.Null(restoredSession.PublicBookingOpenAt);
    }

    [ReputationIntegrationFact]
    public async Task SessionLockSerializesCompetingPromotions()
    {
        await using var fixture = await ReputationTestDatabase.Create();
        var club = new ClubGroup(groupName: "Priority test");
        var first = new AppUser(Guid.NewGuid(), "First");
        var second = new AppUser(Guid.NewGuid(), "Second");
        var now = DateTime.UtcNow;
        var session = new BadmintonSession(club.Id, "Priority", now.AddHours(3), now.AddHours(5), "Court", maxPlayers: 1);
        var a = new SessionBooking(session.Id, first.Id, status: BookingStatus.WAITING, queueOrder: 1);
        var b = new SessionBooking(session.Id, second.Id, status: BookingStatus.WAITING, queueOrder: 2);
        await using (var seed = fixture.Open())
        {
            seed.AddRange(club, first, second, session, a, b);
            await seed.SaveChangesAsync();
        }
        await using var db1 = fixture.Open();
        await using var db2 = fixture.Open();
        await using var transaction1 = await db1.Database.BeginTransactionAsync();
        await using var transaction2 = await db2.Database.BeginTransactionAsync();
        var locked = await new SessionRepository(db1).GetAttendanceAsync(session.Id, true);
        var competing = new SessionRepository(db2).GetAttendanceAsync(session.Id, true);
        await Task.Delay(100);
        Assert.False(competing.IsCompleted);
        locked!.Bookings.Single(x => x.Id == a.Id).UpdateStatus(BookingStatus.CONFIRMED);
        await db1.SaveChangesAsync();
        await transaction1.CommitAsync();
        var after = await competing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, after!.Bookings.Count(x => x.OccupiesSlot()));
        Assert.Equal(after.MaxPlayers, after.Bookings.Count(x => x.OccupiesSlot()));
        await transaction2.RollbackAsync();
    }
}
