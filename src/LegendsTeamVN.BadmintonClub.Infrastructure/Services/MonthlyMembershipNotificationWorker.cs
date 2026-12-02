using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Clubs.MonthlyMembership;
using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Services;

public sealed class MonthlyMembershipNotificationWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<MonthlyMembershipNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        do
        {
            try { await DeliverOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Không xử lý được thông báo hội viên tháng."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task DeliverOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var outbox = services.GetRequiredService<IOutboxRepository>();
        var message = await outbox.ClaimAsync([MonthlyMembershipPush.Kind], clock.GetUtcNow().UtcDateTime, ct);
        if (message?.LeaseId is not Guid lease) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var push = JsonSerializer.Deserialize<MonthlyMembershipPush>(message.Payload) ?? throw new InvalidOperationException("Thiếu dữ liệu thông báo.");
            if (push.RecipientId != message.DestinationId || push.GroupId == Guid.Empty || push.UpgradeId == Guid.Empty)
                throw new InvalidOperationException("Dữ liệu thông báo không hợp lệ.");
            var repository = services.GetRequiredService<IMonthlyMembershipRepository>();
            var member = await repository.FindUpgradeRequestAsync(push.GroupId, push.UpgradeId, timeout.Token);
            var authorized = push.Reviewer
                ? await services.GetRequiredService<IGroupAuthorizationService>().HasCurrentPermissionAsync(push.RecipientId, push.GroupId, GroupPermissions.Member.RoleManage, timeout.Token)
                : member?.UserId == push.RecipientId;
            if (authorized && !push.Reviewer)
            {
                authorized = await CanReceiveResult(repository, push, member?.Id, timeout.Token);
            }
            if (authorized && member is not null && member.MonthlyUpgradeStatus is not
                (MonthlyUpgradeDecision.Withdrawn or MonthlyUpgradeDecision.DowngradeWithdrawn or MonthlyUpgradeDecision.DowngradeWithdrawnAfterUpgrade))
            {
                var tokens = await services.GetRequiredService<IDeviceRepository>().GetActiveTokensAsync(push.RecipientId, timeout.Token);
                var data = new Dictionary<string, string> { ["type"] = "MONTHLY_MEMBERSHIP", ["groupId"] = push.GroupId.ToString(),
                    ["upgradeId"] = push.UpgradeId.ToString(), ["eventId"] = message.Id.ToString() };
                foreach (var batch in tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Chunk(500))
                {
                    if (push.Reviewer && !await services.GetRequiredService<IGroupAuthorizationService>()
                        .HasCurrentPermissionAsync(push.RecipientId, push.GroupId, GroupPermissions.Member.RoleManage, timeout.Token)) break;
                    if (!push.Reviewer)
                    {
                        if (!await CanReceiveResult(repository, push, member?.Id, timeout.Token)) break;
                    }
                    if (await services.GetRequiredService<INotificationService>().SendMulticastNotificationAsync(batch, push.Title, push.Content, data, timeout.Token) != batch.Length)
                        throw new InvalidOperationException("Một số thông báo chưa được gửi.");
                }
            }
            await outbox.CompleteAsync(message.Id, lease, clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await outbox.FailAsync(message.Id, lease, clock.GetUtcNow().UtcDateTime, ex.GetType().Name, ct);
            logger.LogWarning(ex, "Không gửi được thông báo hội viên tháng {MessageId}.", message.Id);
        }
    }

    private async Task<bool> CanReceiveResult(IMonthlyMembershipRepository repository, MonthlyMembershipPush push,
        Guid? memberId, CancellationToken ct)
    {
        var member = await repository.FindUpgradeRequestAsync(push.GroupId, push.UpgradeId, ct);
        var user = member?.User;
        return member is not null && member.Id == memberId && member.UserId == push.RecipientId &&
            !member.IsDeleted && member.Status == ClubMemberStatus.ACTIVE && user is { IsDeleted: false, IsActive: true };
    }
}


