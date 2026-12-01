using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Sessions.GetListByClub;

public sealed class GetSessionsByClubQueryHandler(
    ISessionRepository sessionRepository,
    ICurrentUserService currentUserService,
    IBookingPriorityRepository? priorities = null) : IQueryHandler<GetSessionsByClubQuery, List<SessionResponse>>
{
    public async Task<Result<List<SessionResponse>>> Handle(GetSessionsByClubQuery request, CancellationToken cancellationToken)
    {
        var currentUserId = currentUserService.UserId;

        var sessions = await sessionRepository.FindAll(s => !s.IsDeleted && s.GroupId == request.ClubId)
            .Include(s => s.Group)
            .Include(s => s.Bookings)
            .OrderByDescending(s => s.StartTime)
            .ToListAsync(cancellationToken);

        var waiting = sessions.SelectMany(s => s.Bookings).Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING).ToList();
        var ranks = priorities is null || waiting.Count == 0 ? null : await priorities.GetRanksAsync(request.ClubId,
            waiting.Select(b => b.UserId).Distinct().ToArray(), DateTime.UtcNow, cancellationToken);
        var result = sessions.Select(s =>
        {
            var confirmedCount = s.Bookings.Count(b => !b.IsDeleted && b.Status is BookingStatus.CONFIRMED or BookingStatus.CHECKED_IN);
            var waitingCount = s.Bookings.Count(b => !b.IsDeleted && b.Status == BookingStatus.WAITING);
            var myBooking = currentUserId.HasValue 
                ? s.Bookings.FirstOrDefault(b => !b.IsDeleted && b.UserId == currentUserId.Value && b.Status != BookingStatus.ABSENT)
                : null;

            return new SessionResponse(
                s.Id,
                s.GroupId,
                s.Group?.GroupName ?? string.Empty,
                s.Title,
                s.StartTime,
                s.EndTime,
                s.CourtLocation,
                s.CourtCount,
                s.TargetPlayerPerCourt,
                s.MaxPlayers,
                s.DeadlineBooking,
                s.CourtRentalCost,
                s.Status,
                confirmedCount,
                waitingCount,
                myBooking != null,
                myBooking?.Status,
                myBooking?.Status == BookingStatus.WAITING && ranks is not null
                    ? s.Bookings.Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING)
                        .OrderBy(b => ranks.GetValueOrDefault(b.UserId, 2)).ThenBy(b => b.QueueEnteredAt).ThenBy(b => b.Id)
                        .ToList().FindIndex(b => b.Id == myBooking.Id) + 1 : myBooking?.QueueOrder ?? 0,
                s.Address,
                s.Lat,
                s.Lng, s.MinimumPlayers, s.ShortageCheckMinutes,
                s.ShortageReminderAt, s.ShortageReminderSent, s.NotHeldAt, s.AdvanceEnabled, s.AdvanceAmount, s.PlayersPerTeam,
                s.EarlyBookingEnabled, s.PublicBookingOpenAt, s.CreatedOnUtc, s.InitialEarlyBookingMinutes,
                s.CompletedAt
            );
        }).ToList();

        return Result.Success(result);
    }
}
