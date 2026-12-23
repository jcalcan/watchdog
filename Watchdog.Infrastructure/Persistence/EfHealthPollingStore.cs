using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Health;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IHealthPollingStore"/>.</summary>
public sealed class EfHealthPollingStore : IHealthPollingStore
{
    private readonly WatchdogDbContext _db;

    public EfHealthPollingStore(WatchdogDbContext db) => _db = db;

    public async Task<IReadOnlyList<RingAccountLink>> GetLiveLinksAsync(
        CancellationToken cancellationToken = default)
    {
        // Live = CLAIMED, linked, not unlinked, not needs_relink. Polling stops
        // for the rest so we never poll a household that cannot be served.
        return await _db.RingAccountLinks
            .Where(l => l.ClaimStatus == ClaimStatus.Claimed
                        && l.UnlinkedAt == null
                        && !l.NeedsRelink)
            .ToListAsync(cancellationToken);
    }

    public async Task<RingAccountLink?> GetLiveLinkAsync(
        Guid householdId, CancellationToken cancellationToken = default) =>
        await _db.RingAccountLinks.FirstOrDefaultAsync(
            l => l.HouseholdId == householdId && l.ClaimStatus == ClaimStatus.Claimed
                 && l.UnlinkedAt == null && !l.NeedsRelink, cancellationToken);

    public async Task<IReadOnlyCollection<Guid>> GetFreshSampledDeviceIdsAsync(
        IReadOnlyCollection<Guid> deviceIds, DateTimeOffset sampledAfter,
        CancellationToken cancellationToken = default)
    {
        if (deviceIds.Count == 0) return Array.Empty<Guid>();
        var fresh = new List<Guid>();
        foreach (var deviceId in deviceIds)
        {
            var sampled = await _db.HealthSamples.AsNoTracking()
                .Where(s => s.DeviceId == deviceId)
                .Select(s => s.SampledAt)
                .ToListAsync(cancellationToken);
            if (sampled.Count > 0 && sampled.Max() >= sampledAfter) fresh.Add(deviceId);
        }
        return fresh;
    }

    public async Task<IReadOnlyList<Device>> GetDevicesAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        // Exclude devices removed from the Ring account (removed_at set).
        return await _db.Devices
            .Where(d => d.HouseholdId == householdId && d.RemovedAt == null)
            .ToListAsync(cancellationToken);
    }

    public void AddHealthSample(HealthSample sample) => _db.HealthSamples.Add(sample);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _db.SaveChangesAsync(cancellationToken);
}
