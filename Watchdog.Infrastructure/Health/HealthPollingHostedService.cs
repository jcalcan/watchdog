using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchdog.Core.Health;

namespace Watchdog.Infrastructure.Health;

/// <summary>
/// BackgroundService that runs <see cref="HealthPollingService.RunPollCycleAsync"/>
/// on a configurable interval (default 6 hours). The per-cycle logic lives in the
/// Core service so a test can run one deterministic cycle directly; this wrapper
/// only owns the timer and a DI scope per tick (the stores use a scoped DbContext).
/// </summary>
public sealed class HealthPollingHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly HealthPollingOptions _options;
    private readonly ILogger<HealthPollingHostedService> _logger;

    public HealthPollingHostedService(
        IServiceScopeFactory scopeFactory,
        IOptions<HealthPollingOptions> options,
        ILogger<HealthPollingHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Health polling is disabled; hosted service idle.");
            return;
        }

        _logger.LogInformation(
            "Health polling started; interval {Hours}h (+ up to {Jitter:P0} jitter)",
            _options.IntervalHours, _options.JitterFraction);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never let a single bad cycle kill the service.
                _logger.LogError(ex, "Health poll cycle failed; will retry next interval.");
            }

            // Interval + random jitter so many instances don't poll Ring in lockstep.
            var jitterMax = _options.Interval.TotalMilliseconds * Math.Clamp(_options.JitterFraction, 0, 1);
            var delay = _options.Interval + TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * jitterMax);
            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<HealthPollingService>();
        await service.RunPollCycleAsync(cancellationToken);
    }
}
