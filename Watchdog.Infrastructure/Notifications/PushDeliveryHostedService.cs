using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Notifications;

namespace Watchdog.Infrastructure.Notifications;

/// <summary>
/// BackgroundService that runs the push-delivery dispatcher on a short
/// interval. The per-run logic lives in <see cref="PushDeliveryDispatcher"/>
/// (Core) so a test can run one deterministic pass; this wrapper owns the timer
/// and a DI scope per tick (the store/dispatcher use a scoped DbContext).
/// </summary>
public sealed class PushDeliveryHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PushDeliveryHostedService> _logger;

    public PushDeliveryHostedService(
        IServiceScopeFactory scopeFactory, ILogger<PushDeliveryHostedService> logger)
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
                var dispatcher = scope.ServiceProvider.GetRequiredService<PushDeliveryDispatcher>();
                await dispatcher.RunOnceAsync(cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Push delivery dispatch failed; will retry next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
