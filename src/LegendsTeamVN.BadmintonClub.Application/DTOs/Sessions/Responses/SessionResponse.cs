using LegendsTeamVN.BadmintonClub.Domain.Enums;

namespace LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Responses;

public sealed record SessionResponse(
    Guid Id,
    Guid GroupId,
    string ClubName,
    string Title,
    DateTime StartTime,
    DateTime EndTime,
    string CourtLocation,
    int CourtCount,
    int TargetPlayerPerCourt,
    int MaxPlayers,
    DateTime DeadlineBooking,
    decimal CourtRentalCost,
    SessionStatus Status,
    int ConfirmedCount,
    int WaitingCount,
    bool IsBookedByCurrentUser = false,
    BookingStatus? CurrentUserBookingStatus = null,
    int CurrentUserQueueOrder = 0,
    string? Address = null,
    decimal? Lat = null,
    decimal? Lng = null,
    int? MinimumPlayers = null,
    int? ShortageCheckMinutes = null,
    DateTime? ShortageReminderAt = null,
    bool ShortageReminderSent = false,
    DateTime? NotHeldAt = null,
    bool AdvanceEnabled = false,
    decimal? AdvanceAmount = null,
    int PlayersPerTeam = 2,
    bool EarlyBookingEnabled = false,
    DateTime? PublicBookingOpenAt = null,
    DateTimeOffset? EarlyBookingStartedAt = null,
    int? EarlyBookingMinutes = null
);
