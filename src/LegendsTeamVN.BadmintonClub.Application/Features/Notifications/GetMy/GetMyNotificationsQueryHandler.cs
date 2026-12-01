using LegendsTeamVN.BadmintonClub.Application.DTOs.Notifications;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Identity.Abstractions;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Notifications.GetMy;

public sealed class GetMyNotificationsQueryHandler(
    ICurrentUserService currentUserService,
    INotificationRepository notificationRepository,
    IGroupAuthorizationService authorization) : IQueryHandler<GetMyNotificationsQuery, IReadOnlyList<NotificationResponse>>
{
    public async Task<Result<IReadOnlyList<NotificationResponse>>> Handle(GetMyNotificationsQuery request, CancellationToken cancellationToken)
    {
        if (!currentUserService.IsAuthenticated || !currentUserService.UserId.HasValue)
        {
            return Result.Failure<IReadOnlyList<NotificationResponse>>(Error.Unauthorized("User.Unauthorized", "Vui lòng đăng nhập để xem thông báo."));
        }

        var userId = currentUserService.UserId.Value;
        var notifications = await notificationRepository
            .FindAll(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .Take(50)
            .Select(n => new NotificationResponse(
                n.Id,
                n.Title,
                n.Content,
                n.Type.ToString(),
                n.ReferenceType,
                n.ReferenceId,
                n.IsRead,
                n.CreatedAt
            ))
            .ToListAsync(cancellationToken);

        for (var index = 0; index < notifications.Count; index++)
        {
            var notification = notifications[index];
            if (notification.ReferenceType == "MonthlyMembershipUpgrade" && notification.ReferenceId.HasValue)
            {
                var target = await notificationRepository.ResolveMonthlyMembershipGroupIdAsync(notification.ReferenceId.Value, userId, cancellationToken);
                if (target.HasValue && (target.Value.Owner || await authorization.HasCurrentPermissionAsync(userId, target.Value.GroupId,
                    GroupPermissions.Member.RoleManage, cancellationToken)))
                    notifications[index] = notification with { GroupId = target.Value.GroupId };
                continue;
            }
        if (notification.ReferenceType == "GroupLedger" && notification.ReferenceId.HasValue)
            {
                var groupId = await notificationRepository.ResolveLedgerGroupIdAsync(
                    notification.ReferenceId.Value, userId, cancellationToken);
                if (groupId.HasValue)
                    notifications[index] = notification with { GroupId = groupId.Value };
                continue;
            }
            if (notification.Title != "Yêu cầu xác nhận tiền mặt" ||
                notification.ReferenceType != "SessionFee" || !notification.ReferenceId.HasValue)
                continue;

            var sessionId = await notificationRepository.ResolveCashRequestSessionIdAsync(
                notification.ReferenceId.Value, userId, cancellationToken);
            if (sessionId.HasValue)
                notifications[index] = notification with
                {
                    ReferenceType = "SessionSettlement",
                    ReferenceId = sessionId.Value
                };
        }

        return Result.Success<IReadOnlyList<NotificationResponse>>(notifications);
    }
}





