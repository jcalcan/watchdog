using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Discovery;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IDeviceStore"/>.</summary>
public sealed class EfDeviceStore : IDeviceStore
{
    private readonly WatchdogDbContext _db;

    public EfDeviceStore(WatchdogDbContext db) => _db = db;

    public async Task<IReadOnlyList<Device>> GetByHouseholdAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        return await _db.Devices
            .Where(d => d.HouseholdId == householdId)
            .ToListAsync(cancellationToken);
    }

    public void Add(Device device) => _db.Devices.Add(device);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _db.SaveChangesAsync(cancellationToken);
}
