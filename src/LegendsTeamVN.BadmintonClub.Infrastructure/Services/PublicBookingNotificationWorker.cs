using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Sessions.EarlyBooking;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Services;

public sealed class PublicBookingNotificationWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<PublicBookingNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        do
        {
            try { await DeliverOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Không xử lý được thông báo mở đăng ký."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task DeliverOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var outbox = services.GetRequiredService<IOutboxRepository>();
        var message = await outbox.ClaimAsync([PublicBookingPush.Kind], clock.GetUtcNow().UtcDateTime, ct);
        if (message?.LeaseId is not Guid lease) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var push = JsonSerializer.Deserialize<PublicBookingPush>(message.Payload) ?? throw new InvalidOperationException("Thiếu dữ liệu thông báo.");
            var now = clock.GetUtcNow().UtcDateTime;
            var openings = services.GetRequiredService<IPublicBookingOpeningRepository>();
            var allowed = push.IsEarly
                ? await openings.CanDeliverEarlyAsync(push.SessionId, push.GroupId, push.Version, now, timeout.Token)
                : await openings.CanDeliverAsync(push.SessionId, push.GroupId, message.DestinationId, push.Version, now, timeout.Token);
            if (allowed && push.IsEarly)
            {
                var ranks = await services.GetRequiredService<IBookingPriorityRepository>().GetRanksAsync(push.GroupId, [message.DestinationId], now, timeout.Token);
                allowed = ranks.GetValueOrDefault(message.DestinationId, 2) == 0;
            }
            if (allowed)
            {
                var tokens = await services.GetRequiredService<IDeviceRepository>().GetActiveTokensAsync(message.DestinationId, timeout.Token);
                var sender = services.GetRequiredService<INotificationService>();
                var data = new Dictionary<string, string> { ["type"] = "SESSION", ["sessionId"] = push.SessionId.ToString(), ["eventId"] = message.Id.ToString() };
                foreach (var batch in tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Chunk(500))
                    if (await sender.SendMulticastNotificationAsync(batch, push.Title, push.Content, data, timeout.Token) == 0)
                        throw new InvalidOperationException("Không gửi được thông báo tới thiết bị nào.");
            }
            await outbox.CompleteAsync(message.Id, lease, clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await outbox.FailAsync(message.Id, lease, clock.GetUtcNow().UtcDateTime, ex.GetType().Name, ct);
            logger.LogWarning(ex, "Không gửi được thông báo mở đăng ký {MessageId}.", message.Id);
        }
    }
}
