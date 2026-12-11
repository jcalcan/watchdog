namespace Watchdog.Core.Abstractions;

/// <summary>
/// Abstraction over the current time so services never read the wall clock
/// directly. All time in Watchdog is UTC; tests inject a fixed clock to make
/// time-dependent logic (token expiry, poll scheduling) deterministic.
/// </summary>
public interface IClock
{
    /// <summary>The current instant in UTC.</summary>
    DateTimeOffset UtcNow { get; }
}
