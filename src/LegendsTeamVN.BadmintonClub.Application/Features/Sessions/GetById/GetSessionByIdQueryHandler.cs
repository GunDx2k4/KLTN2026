using LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;
using LegendsTeamVN.BadmintonClub.Application.Features.Recruitments;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Sessions.GetById;

public sealed class GetSessionByIdQueryHandler(
    ISessionRepository sessionRepository,
    ICurrentUserService currentUserService,
    IBookingPriorityRepository? priorities = null,
    IBookingRepository? bookingRepository = null) : IQueryHandler<GetSessionByIdQuery, SessionDetailResponse>
{
    public async Task<Result<SessionDetailResponse>> Handle(GetSessionByIdQuery request, CancellationToken cancellationToken)
    {
        var session = await sessionRepository.FindAll(s => !s.IsDeleted && s.Id == request.SessionId)
            .Include(s => s.Group)
            .Include(s => s.Bookings)
                .ThenInclude(b => b.User)
            .Include(s => s.Recruitments)
            .FirstOrDefaultAsync(cancellationToken);

        if (session is null)
        {
            return Result.Failure<SessionDetailResponse>(Error.NotFound("Session.NotFound", "Không tìm thấy buổi chơi."));
        }

        var currentUserId = currentUserService.UserId;
        var myBooking = currentUserId.HasValue 
            ? session.Bookings.FirstOrDefault(b => !b.IsDeleted && b.UserId == currentUserId.Value && b.Status != BookingStatus.ABSENT)
            : null;

        var confirmedBookings = session.Bookings
            .Where(RecruitmentRules.OccupiesSlot)
            .OrderBy(b => b.BookedAt)
            .Select(b => new SessionBookingResponse(
                b.Id,
                b.SessionId,
                b.UserId,
                b.User?.FullName ?? "Unknown",
                b.User?.AvatarUrl,
                b.User?.PhoneNumber,
                b.User?.SkillLevel.ToString() ?? "NB",
                b.Status,
                b.QueueOrder,
                b.BookedAt,
                b.CheckinAt,
                b.RecruitmentId,
                b.User != null ? b.User.Gender : (short)1
            ))
            .ToList();

        var orderedWaiting = priorities is null
            ? session.Bookings.Where(b => !b.IsDeleted && b.Status == BookingStatus.WAITING).OrderBy(b => b.QueueOrder).ToList()
            : await BookingPriorityService.OrderAsync(session, priorities, DateTime.UtcNow, cancellationToken);
        var reasons = new Dictionary<Guid, string?>();
        Guid? nextEligible = null;
        var canApprove = session.Status == SessionStatus.OPEN && DateTime.UtcNow < session.DeadlineBooking &&
            session.Bookings.Count(b => b.OccupiesSlot()) < session.MaxPlayers;
        if (priorities is not null && bookingRepository is not null)
        {
            foreach (var candidate in orderedWaiting)
            {
                var reason = await BookingPriorityService.GetIneligibilityAsync(session, candidate, bookingRepository, cancellationToken, priorities);
                reasons[candidate.Id] = reason;
                if (canApprove && reason is null && nextEligible is null) nextEligible = candidate.Id;
            }
        }
        var waitingBookings = orderedWaiting
            .Select((b, index) => new SessionBookingResponse(
                b.Id,
                b.SessionId,
                b.UserId,
                b.User?.FullName ?? "Unknown",
                b.User?.AvatarUrl,
                b.User?.PhoneNumber,
                b.User?.SkillLevel.ToString() ?? "NB",
                b.Status,
                priorities is null ? b.QueueOrder : index + 1,
                b.BookedAt,
                b.CheckinAt,
                b.RecruitmentId,
                b.User != null ? b.User.Gender : (short)1,
                reasons.ContainsKey(b.Id) ? nextEligible == b.Id : null,
                reasons.GetValueOrDefault(b.Id)
            ))
            .ToList();

        var courtLocation = session.CourtLocation ?? string.Empty;
        var isCourtPass = session.Title.Contains("PASS SÂN", StringComparison.OrdinalIgnoreCase) ||
                          courtLocation.Contains("PASS SÂN", StringComparison.OrdinalIgnoreCase) ||
                          courtLocation.Contains("[PASS", StringComparison.OrdinalIgnoreCase) ||
                          courtLocation.Contains("(LH:", StringComparison.OrdinalIgnoreCase) ||
                          courtLocation.Contains("LH:", StringComparison.OrdinalIgnoreCase);

        if (isCourtPass && !courtLocation.StartsWith("[PASS SÂN]", StringComparison.OrdinalIgnoreCase))
        {
            courtLocation = $"[PASS SÂN] {courtLocation}".Trim();
        }

        var activeRecruitment = session.Recruitments
            .Where(r => !r.IsDeleted && (r.Status == RecruitmentStatus.ACTIVE || r.Status == RecruitmentStatus.FILLED) && session.Status == SessionStatus.OPEN && session.EndTime > DateTime.UtcNow)
            .OrderByDescending(r => r.BroadcastAt)
            .Select(r => new GuestRecruitmentResponse(
                r.Id,
                r.SessionId,
                session.Group?.GroupName ?? string.Empty,
                courtLocation,
                session.StartTime,
                session.EndTime,
                r.SlotsNeeded,
                RecruitmentRules.RemainingSlots(session, r),
                r.MinSkillLevel,
                isCourtPass && session.CourtRentalCost > 0 ? session.CourtRentalCost : r.SharedCost,
                r.ScanRadiusKm,
                r.Status,
                r.BroadcastAt
            ))
            .FirstOrDefault();

        var sessionDto = new SessionResponse(
            session.Id,
            session.GroupId,
            session.Group?.GroupName ?? string.Empty,
            session.Title,
            session.StartTime,
            session.EndTime,
            courtLocation,
            session.CourtCount,
            session.TargetPlayerPerCourt,
            session.MaxPlayers,
            session.DeadlineBooking,
            session.CourtRentalCost,
            session.Status,
            confirmedBookings.Count,
            waitingBookings.Count,
            myBooking != null,
            myBooking?.Status,
            myBooking?.Status == BookingStatus.WAITING && priorities is not null
                ? orderedWaiting.FindIndex(b => b.Id == myBooking.Id) + 1 : myBooking?.QueueOrder ?? 0,
            session.Address,
            session.Lat,
            session.Lng, session.MinimumPlayers, session.ShortageCheckMinutes,
            session.ShortageReminderAt, session.ShortageReminderSent, session.NotHeldAt, session.AdvanceEnabled, session.AdvanceAmount, session.PlayersPerTeam,
            session.EarlyBookingEnabled, session.PublicBookingOpenAt, session.CreatedOnUtc, session.InitialEarlyBookingMinutes,
            session.CompletedAt
        );

        return Result.Success(new SessionDetailResponse(sessionDto, confirmedBookings, waitingBookings, activeRecruitment));
    }
}
