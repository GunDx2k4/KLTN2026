using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.DependencyInjection.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LegendsTeamVN.BadmintonClub.Infrastructure.Payments;

public sealed class SepayReconciliationPollingWorker(
    IServiceScopeFactory scopes,
    IOptionsMonitor<ReconciliationOptions> options,
    ILogger<SepayReconciliationPollingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var current = options.CurrentValue;
            var intervalSeconds = Math.Clamp(current.PollingIntervalSeconds, 15, 3600);

            try
            {
                if (current.Enabled && current.WritesEnabled && current.PollingEnabled)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var syncService = scope.ServiceProvider.GetRequiredService<ISepayTransactionSyncService>();
                    var imported = await syncService.SyncAllConnectedAsync(stoppingToken);
                    if (imported > 0)
                    {
                        logger.LogInformation("Worker đối soát SePay đã bổ sung {Count} giao dịch còn thiếu.", imported);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Worker đối soát SePay định kỳ gặp lỗi tạm thời.");
            }

            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken);
        }
    }
}
