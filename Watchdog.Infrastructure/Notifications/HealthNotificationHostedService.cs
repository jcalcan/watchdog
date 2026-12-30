using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Notifications;

namespace Watchdog.Infrastructure.Notifications;

/// <summary>
/// BackgroundService that runs the health-notification dispatcher on a short
/// interval. Per-run logic lives in <see cref="HealthNotificationDispatcher"/>
/// (Core) so a test can run one deterministic pass; this wrapper owns the timer
/// and a scope per tick.
/// </summary>
public sealed class HealthNotificationHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<HealthNotificationHostedService> _logger;

    public HealthNotificationHostedService(
        IServiceScopeFactory scopeFactory, ILogger<HealthNotificationHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Health notification dispatcher started; interval {Seconds}s", Interval.TotalSeconds);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<HealthNotificationDispatcher>();
                await dispatcher.RunOnceAsync(cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Health notification dispatch failed; will retry next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
