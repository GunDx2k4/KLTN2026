using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Services;

public sealed class BookingPromotionNotificationWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BookingPromotionNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        do
        {
            try { await DeliverOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Không xử lý được thông báo duyệt suất."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task DeliverOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var outbox = services.GetRequiredService<IOutboxRepository>();
        var message = await outbox.ClaimAsync([BookingPromotionPush.Kind], clock.GetUtcNow().UtcDateTime, ct);
        if (message?.LeaseId is not Guid lease) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var push = JsonSerializer.Deserialize<BookingPromotionPush>(message.Payload)
                ?? throw new InvalidOperationException("Thiếu dữ liệu thông báo duyệt suất.");
            var tokens = await services.GetRequiredService<IDeviceRepository>().GetActiveTokensAsync(message.DestinationId, timeout.Token);
            var sender = services.GetRequiredService<INotificationService>();
            var data = new Dictionary<string, string> { ["type"] = "SESSION", ["sessionId"] = push.SessionId.ToString(), ["eventId"] = message.Id.ToString() };
            if (push.RequiresDeposit)
            {
                data["type"] = "SESSION_ADVANCE";
                data["advanceSessionId"] = push.SessionId.ToString();
            }
            foreach (var batch in tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Chunk(500))
                if (await sender.SendMulticastNotificationAsync(batch, push.Title, push.Content, data, timeout.Token) == 0)
                    throw new InvalidOperationException("Không gửi được thông báo tới thiết bị nào.");
            await outbox.CompleteAsync(message.Id, lease, clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await outbox.FailAsync(message.Id, lease, clock.GetUtcNow().UtcDateTime, ex.GetType().Name, ct);
            logger.LogWarning(ex, "Không gửi được thông báo duyệt suất {MessageId}.", message.Id);
        }
    }
}
