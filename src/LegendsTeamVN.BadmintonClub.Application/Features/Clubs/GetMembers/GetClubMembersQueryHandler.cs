using LegendsTeamVN.BadmintonClub.Application.DTOs.Clubs.Responses;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Clubs.GetMembers;

public sealed class GetClubMembersQueryHandler(
    IClubRepository clubRepository,
    IClubMemberRepository clubMemberRepository,
    IUserManagerService userManagerService,
    IBookingPriorityRepository priorities,
    TimeProvider clock) : IQueryHandler<GetClubMembersQuery, List<ClubMemberResponse>>
{
    public async Task<Result<List<ClubMemberResponse>>> Handle(GetClubMembersQuery request, CancellationToken cancellationToken)
    {
        var clubExists = await clubRepository.FindAll(c => c.Id == request.ClubId)
            .AnyAsync(cancellationToken);

        if (!clubExists)
        {
            return Result.Failure<List<ClubMemberResponse>>(Error.NotFound("Club.NotFound", "Không tìm thấy câu lạc bộ."));
        }

        var members = await clubMemberRepository.FindAll(m => m.GroupId == request.ClubId, m => m.RoleEntity, m => m.User)
            .OrderBy(m => m.JoinedAt)
            .ToListAsync(cancellationToken);

        var userIds = members.Select(m => m.UserId).Distinct().ToList();
        var ranks = await priorities.GetRanksAsync(request.ClubId, userIds, clock.GetUtcNow().UtcDateTime, cancellationToken);
        var users = await userManagerService.GetUsersQueryable()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.UserName, u.Email })
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        var result = members.Select(m =>
        {
            users.TryGetValue(m.UserId, out var user);
            var fullName = !string.IsNullOrWhiteSpace(m.User?.FullName)
                ? m.User.FullName
                : user?.UserName;
            var avatarUrl = m.User?.AvatarUrl;

            return new ClubMemberResponse(
                Id: m.Id,
                ClubId: m.GroupId,
                UserId: m.UserId,
                UserName: user?.UserName,
                Email: user?.Email,
                RoleId: m.RoleId,
                RoleName: m.RoleEntity?.RoleName,
                Status: m.Status,
                Nickname: m.Nickname,
                JoinedAt: m.JoinedAt,
                Role: m.RoleEntity?.GetRoleCode() ?? 1,
                FullName: fullName,
                AvatarUrl: avatarUrl,
                MemberType: m.MemberType,
                MonthlyExpiryDate: m.MonthlyExpiryDate,
                HasActiveMonthlyBenefits: ranks.TryGetValue(m.UserId, out var rank) && rank == 0
            );
        }).ToList();

        return Result.Success(result);
    }
}

