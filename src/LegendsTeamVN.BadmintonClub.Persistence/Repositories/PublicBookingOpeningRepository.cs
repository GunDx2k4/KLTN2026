using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Persistence.Repositories;

public sealed class PublicBookingOpeningRepository(BadmintonDbContext db) : IPublicBookingOpeningRepository
{
    public async Task<IReadOnlyList<Guid>> FindDueAsync(DateTime now, int limit, CancellationToken ct) =>
        await db.BadmintonSessions.AsNoTracking().Where(s => !s.IsDeleted && s.PublicBookingOpenAt != null &&
            s.PublicBookingOpenAt <= now && s.PublicBookingNotifiedAt == null).OrderBy(s => s.PublicBookingOpenAt)
            .ThenBy(s => s.Id).Take(limit).Select(s => s.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> FindRecipientsAsync(Guid sessionId, Guid groupId, CancellationToken ct) =>
        await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId && !m.IsDeleted &&
            m.Status == ClubMemberStatus.ACTIVE && m.User.IsActive && !m.User.IsDeleted && m.Group.IsActive && !m.Group.IsDeleted &&
            !db.SessionBookings.Any(b => b.SessionId == sessionId && b.UserId == m.UserId && !b.IsDeleted && b.Status != BookingStatus.ABSENT) &&
            !db.Notifications.Any(n => n.UserId == m.UserId && n.ReferenceId == sessionId &&
                (n.Title.StartsWith("Lịch chơi mới:") || n.Title == "Buổi chơi đã mở đăng ký")))
            .Select(m => m.UserId).Distinct().ToListAsync(ct);

    public Task<bool> CanDeliverAsync(Guid sessionId, Guid groupId, Guid userId, int version, DateTime now, CancellationToken ct) =>
        db.BadmintonSessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.GroupId == groupId && !s.IsDeleted &&
            s.Status == SessionStatus.OPEN && s.DeadlineBooking > now && s.PublicBookingOpenAt <= now && s.EarlyBookingVersion == version &&
            s.Group.IsActive && !s.Group.IsDeleted &&
            db.GroupMembers.Any(m => m.GroupId == groupId && m.UserId == userId && !m.IsDeleted && m.Status == ClubMemberStatus.ACTIVE && m.User.IsActive && !m.User.IsDeleted) &&
            !db.SessionBookings.Any(b => b.SessionId == sessionId && b.UserId == userId && !b.IsDeleted && b.Status != BookingStatus.ABSENT), ct);

    public Task<bool> CanDeliverEarlyAsync(Guid sessionId, Guid groupId, int version, DateTime now, CancellationToken ct) =>
        db.BadmintonSessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.GroupId == groupId && !s.IsDeleted &&
            s.Status == SessionStatus.OPEN && s.EarlyBookingEnabled && s.PublicBookingOpenAt > now && s.DeadlineBooking > now &&
            s.EarlyBookingVersion == version && s.Group.IsActive && !s.Group.IsDeleted, ct);
}
