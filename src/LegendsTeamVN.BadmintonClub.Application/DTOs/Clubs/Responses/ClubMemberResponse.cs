using LegendsTeamVN.BadmintonClub.Domain.Enums;

namespace LegendsTeamVN.BadmintonClub.Application.DTOs.Clubs.Responses;

public record ClubMemberResponse(
    Guid Id,
    Guid ClubId,
    Guid UserId,
    string? UserName,
    string? Email,
    Guid RoleId,
    string? RoleName,
    ClubMemberStatus Status,
    string? Nickname,
    DateTime JoinedAt,
    int Role = 1,
    string? FullName = null,
    string? AvatarUrl = null,
    string? MemberType = "MONTHLY",
    DateTime? MonthlyExpiryDate = null,
    bool HasActiveMonthlyBenefits = false
);

