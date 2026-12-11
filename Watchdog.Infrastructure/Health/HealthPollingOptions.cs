namespace Watchdog.Infrastructure.Health;

/// <summary>Configuration for the scheduled Health Guardian poller.</summary>
public sealed class HealthPollingOptions
{
    public const string SectionName = "HealthPolling";

    /// <summary>Interval between poll cycles in hours. Default 6 (per the skill).</summary>
    public double IntervalHours { get; set; } = 6.0;

    /// <summary>When false the hosted service does not run its timer (e.g. in tests).</summary>
    public bool Enabled { get; set; } = true;

    public TimeSpan Interval => TimeSpan.FromHours(IntervalHours);
}
