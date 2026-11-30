using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.GetMyBookings;

public sealed class GetMyBookingsQueryHandler(
    IBookingRepository bookingRepository,
    ICurrentUserService currentUserService,
    IBookingPriorityRepository? priorities = null) : IQueryHandler<GetMyBookingsQuery, List<MyBookingResponse>>
{
    public async Task<Result<List<MyBookingResponse>>> Handle(GetMyBookingsQuery request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        if (!userId.HasValue)
        {
            return Result.Failure<List<MyBookingResponse>>(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để xem lịch đã đăng ký."));
        }

        var bookings = await bookingRepository
            .FindAll(b => !b.IsDeleted && !b.Session.IsDeleted && b.UserId == userId.Value && b.Status != BookingStatus.ABSENT)
            .Include(b => b.Session)
                .ThenInclude(s => s.Group)
            .OrderByDescending(b => b.Session.StartTime)
            .ToListAsync(cancellationToken);

        var positions = new Dictionary<Guid, int>();
        if (priorities != null)
        {
            var sessionIds = bookings.Where(b => b.Status == BookingStatus.WAITING).Select(b => b.SessionId).ToArray();
            var waiting = await bookingRepository.FindAll(b => !b.IsDeleted && sessionIds.Contains(b.SessionId) && b.Status == BookingStatus.WAITING).ToListAsync(cancellationToken);
            var now = DateTime.UtcNow;
            foreach (var session in bookings.Where(b => b.Status == BookingStatus.WAITING))
            {
                var candidates = waiting.Where(b => b.SessionId == session.SessionId).ToList();
                var ranks = await priorities.GetRanksAsync(session.Session.GroupId, candidates.Select(b => b.UserId).ToArray(), now, cancellationToken);
                var sorted = candidates.OrderBy(b => ranks.GetValueOrDefault(b.UserId, 2)).ThenBy(b => b.QueueEnteredAt).ThenBy(b => b.Id).ToList();
                positions[session.Id] = sorted.FindIndex(b => b.Id == session.Id) + 1;
            }
        }
        var response = bookings.Select(b => new MyBookingResponse(
            BookingId: b.Id,
            SessionId: b.SessionId,
            SessionTitle: b.Session.Title,
            ClubId: b.Session.GroupId,
            ClubName: b.Session.Group.GroupName,
            ClubAvatarUrl: b.Session.Group.AvatarUrl,
            StartTime: b.Session.StartTime,
            EndTime: b.Session.EndTime,
            CourtLocation: b.Session.CourtLocation,
            SessionStatus: b.Session.Status,
            BookingStatus: b.Status,
            QueueOrder: positions.GetValueOrDefault(b.Id, b.QueueOrder),
            FeePerMember: b.Session.FeePerMember,
            BookedAt: b.BookedAt,
            CheckinAt: b.CheckinAt,
            IsGuest: b.RecruitmentId != null
        )).ToList();

        return Result.Success(response);
    }
}
