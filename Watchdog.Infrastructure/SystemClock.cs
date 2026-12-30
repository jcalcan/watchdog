using Watchdog.Core.Abstractions;

namespace Watchdog.Infrastructure;

/// <summary>Production <see cref="IClock"/> backed by the system UTC clock.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
