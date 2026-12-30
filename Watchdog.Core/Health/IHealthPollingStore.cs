using Watchdog.Core.Domain;

namespace Watchdog.Core.Health;

/// <summary>
/// Persistence abstraction for the health-polling job. Core defines it;
/// Infrastructure implements it over EF Core so the polling logic stays testable
/// and free of EF Core.
/// </summary>
public interface IHealthPollingStore
{
    /// <summary>
    /// Returns the account links that are currently LIVE (linked, not unlinked,
    /// not needs_relink) so polling only runs for households that can be polled.
    /// </summary>
    Task<IReadOnlyList<RingAccountLink>> GetLiveLinksAsync(CancellationToken cancellationToken = default);

    Task<RingAccountLink?> GetLiveLinkAsync(Guid householdId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<Guid>> GetFreshSampledDeviceIdsAsync(
        IReadOnlyCollection<Guid> deviceIds, DateTimeOffset sampledAfter,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the devices for a household.</summary>
    Task<IReadOnlyList<Device>> GetDevicesAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Adds a health sample (pending until <see cref="SaveChangesAsync"/>).</summary>
    void AddHealthSample(HealthSample sample);

    /// <summary>Persists pending changes.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
