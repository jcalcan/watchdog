using Watchdog.Core.Domain;

namespace Watchdog.Core.Discovery;

/// <summary>
/// Persistence abstraction for devices. Core defines the contract; Infrastructure
/// implements it over EF Core. Keeps the discovery service free of EF Core.
/// </summary>
public interface IDeviceStore
{
    /// <summary>Returns all devices for a household.</summary>
    Task<IReadOnlyList<Device>> GetByHouseholdAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Adds a new device (not yet persisted until <see cref="SaveChangesAsync"/>).</summary>
    void Add(Device device);

    /// <summary>Persists pending inserts/updates.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
