namespace Watchdog.Infrastructure.Health;

/// <summary>Configuration for the scheduled Health Guardian poller.</summary>
public sealed class HealthPollingOptions
{
    public const string SectionName = "HealthPolling";

    /// <summary>Interval between poll cycles in hours. Default 6 (per the skill).</summary>
    public double IntervalHours { get; set; } = 6.0;

    /// <summary>When false the hosted service does not run its timer (e.g. in tests).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Max random jitter added to each interval, as a fraction of the interval
    /// (0.0–1.0). Spreads poll cycles so many instances don't hit Ring at once.
    /// Default 10%.
    /// </summary>
    public double JitterFraction { get; set; } = 0.1;

    public TimeSpan Interval => TimeSpan.FromHours(IntervalHours);
}
