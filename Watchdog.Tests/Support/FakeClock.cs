using Watchdog.Core.Abstractions;

namespace Watchdog.Tests.Support;

/// <summary>A controllable <see cref="IClock"/> for deterministic time in tests.</summary>
public sealed class FakeClock : IClock
{
    public FakeClock(DateTimeOffset now) => UtcNow = now;

    public DateTimeOffset UtcNow { get; set; }

    public void Advance(TimeSpan by) => UtcNow += by;
}
