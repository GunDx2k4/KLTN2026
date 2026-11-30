using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Bookings.GetList;

public sealed class GetSessionBookingsQueryHandler(IBookingRepository bookingRepository, IBookingPriorityRepository? priorities = null)
    : IQueryHandler<GetSessionBookingsQuery, List<SessionBookingResponse>>
{
    public async Task<Result<List<SessionBookingResponse>>> Handle(GetSessionBookingsQuery request, CancellationToken cancellationToken)
    {
        if (priorities != null)
        {
            var entities = await bookingRepository.FindAll(b => !b.IsDeleted && !b.Session.IsDeleted && b.SessionId == request.SessionId && b.Status != BookingStatus.ABSENT)
                .Include(b => b.User).Include(b => b.Session).ToListAsync(cancellationToken);
            if (entities.Count == 0) return Result.Success(new List<SessionBookingResponse>());
            var waiting = entities.Where(b => b.Status == BookingStatus.WAITING).ToList();
            var ranks = await priorities.GetRanksAsync(entities[0].Session.GroupId, waiting.Select(b => b.UserId).ToArray(), DateTime.UtcNow, cancellationToken);
            var positions = waiting.OrderBy(b => ranks.GetValueOrDefault(b.UserId, 2)).ThenBy(b => b.QueueEnteredAt).ThenBy(b => b.Id)
                .Select((b, index) => (b.Id, Position: index + 1)).ToDictionary(x => x.Id, x => x.Position);
            var ordered = entities.OrderBy(b => b.Status == BookingStatus.CONFIRMED ? 0 : 1)
                .ThenBy(b => positions.GetValueOrDefault(b.Id, 0)).ThenBy(b => b.BookedAt)
                .Select(b => new SessionBookingResponse(b.Id, b.SessionId, b.UserId, b.User?.FullName ?? "Unknown",
                    b.User?.AvatarUrl, b.User?.PhoneNumber, b.User?.SkillLevel.ToString() ?? "NB", b.Status,
                    positions.GetValueOrDefault(b.Id, b.QueueOrder), b.BookedAt, b.CheckinAt, b.RecruitmentId,
                    b.User?.Gender ?? (short)1)).ToList();
            return Result.Success(ordered);
        }
        var bookings = await bookingRepository.FindAll(b => !b.IsDeleted && !b.Session.IsDeleted && b.SessionId == request.SessionId && b.Status != BookingStatus.ABSENT)
            .Include(b => b.User)
            .OrderBy(b => b.Status == BookingStatus.CONFIRMED ? 0 : 1)
            .ThenBy(b => b.QueueOrder)
            .ThenBy(b => b.BookedAt)
            .Select(b => new SessionBookingResponse(
                b.Id,
                b.SessionId,
                b.UserId,
                b.User != null ? b.User.FullName : "Unknown",
                b.User != null ? b.User.AvatarUrl : null,
                b.User != null ? b.User.PhoneNumber : null,
                b.User != null ? b.User.SkillLevel.ToString() : "NB",
                b.Status,
                b.QueueOrder,
                b.BookedAt,
                b.CheckinAt,
                b.RecruitmentId,
                b.User != null ? b.User.Gender : (short)1
            ))
            .ToListAsync(cancellationToken);

        return Result.Success(bookings);
    }
}
