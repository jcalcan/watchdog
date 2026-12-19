using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Webhooks;

namespace Watchdog.Infrastructure.Webhooks;

/// <summary>
/// BackgroundService that drains the webhook outbox on a short interval. The
/// per-run logic lives in <see cref="WebhookOutboxProcessor"/> (Core) so a test
/// can run one deterministic pass directly; this wrapper owns the timer and a DI
/// scope per tick (the store uses a scoped DbContext).
///
/// On startup it runs once immediately so that any rows left pending by a crash
/// (committed event + outbox, but side effects not yet applied) are recovered.
/// </summary>
public sealed class WebhookOutboxHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WebhookOutboxHostedService> _logger;

    public WebhookOutboxHostedService(
        IServiceScopeFactory scopeFactory, ILogger<WebhookOutboxHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Webhook outbox processor started; interval {Seconds}s", Interval.TotalSeconds);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await DrainOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Outbox drain failed; will retry next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task DrainOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<WebhookOutboxProcessor>();
        await processor.RunOnceAsync(cancellationToken: cancellationToken);
    }
}
