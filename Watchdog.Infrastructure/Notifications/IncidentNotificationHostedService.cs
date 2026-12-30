using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Notifications;

namespace Watchdog.Infrastructure.Notifications;

/// <summary>
/// BackgroundService that runs the incident-notification dispatcher on a short
/// interval. The per-run logic lives in <see cref="IncidentNotificationDispatcher"/>
/// (Core) so a test can run one deterministic pass; this wrapper owns the timer
/// and a DI scope per tick (the store/dispatcher use a scoped DbContext).
/// </summary>
public sealed class IncidentNotificationHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<IncidentNotificationHostedService> _logger;

    public IncidentNotificationHostedService(
        IServiceScopeFactory scopeFactory, ILogger<IncidentNotificationHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Incident notification dispatcher started; interval {Seconds}s", Interval.TotalSeconds);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<IncidentNotificationDispatcher>();
                await dispatcher.RunOnceAsync(cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification dispatch failed; will retry next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
