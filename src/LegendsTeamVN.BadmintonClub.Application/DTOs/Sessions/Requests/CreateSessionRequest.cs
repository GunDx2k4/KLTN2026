namespace LegendsTeamVN.BadmintonClub.Application.DTOs.Sessions.Requests;

public sealed record CreateSessionRequest(
    string Title,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    string CourtLocation,
    int CourtCount = 1,
    int TargetPlayerPerCourt = 6,
    int? MaxPlayers = null,
    DateTimeOffset? DeadlineBooking = null,
    decimal CourtRentalCost = 0,
    string? Address = null,
    decimal? Lat = null,
    decimal? Lng = null,
    int? MinimumPlayers = null,
    int? ShortageCheckMinutes = null,
    bool? AdvanceEnabled = null,
    decimal? AdvanceAmount = null,
    int PlayersPerTeam = 2,
    bool EarlyBookingEnabled = false,
    int? EarlyBookingMinutes = null
);
