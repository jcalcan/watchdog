using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Core.Ring;

namespace Watchdog.Core.Discovery;

/// <summary>
/// Discovers a household's Ring devices and upserts them by
/// (household_id, ring_device_id). Re-running is idempotent: existing devices
/// are updated in place, so no duplicate rows are created.
/// </summary>
public sealed class DeviceDiscoveryService
{
    private readonly IDeviceStore _devices;
    private readonly IAccountLinkStore _links;
    private readonly AccountLinkingService _linking;
    private readonly IRingApiClient _ring;
    private readonly IClock _clock;
    private readonly ILogger<DeviceDiscoveryService> _logger;

    public DeviceDiscoveryService(
        IDeviceStore devices,
        IAccountLinkStore links,
        AccountLinkingService linking,
        IRingApiClient ring,
        IClock clock,
        ILogger<DeviceDiscoveryService> logger)
    {
        _devices = devices;
        _links = links;
        _linking = linking;
        _ring = ring;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Runs discovery for a household and upserts the returned devices. Returns
    /// the number of devices seen in this run.
    /// </summary>
    public async Task<int> DiscoverAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var link = await _links.FindLinkByHouseholdAsync(householdId, cancellationToken)
            ?? throw new InvalidOperationException($"Household {householdId} has no linked Ring account.");

        var accessToken = await _linking.EnsureValidAccessTokenAsync(link.Id, cancellationToken);
        var discovered = await _ring.DiscoverDevicesAsync(accessToken, cancellationToken);

        var existing = await _devices.GetByHouseholdAsync(householdId, cancellationToken);
        var byRingId = existing.ToDictionary(d => d.RingDeviceId, StringComparer.Ordinal);
        var now = _clock.UtcNow;

        foreach (var dto in discovered)
        {
            if (byRingId.TryGetValue(dto.RingDeviceId, out var device))
            {
                // Update in place: idempotent, no new row for a known device.
                device.Name = dto.Name;
                device.Kind = dto.Kind;
                device.PowerType = dto.PowerType;
                device.LastSeenAt = now;
            }
            else
            {
                _devices.Add(new Device
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    RingDeviceId = dto.RingDeviceId,
                    Name = dto.Name,
                    Kind = dto.Kind,
                    PowerType = dto.PowerType,
                    LastSeenAt = now,
                });
            }
        }

        await _devices.SaveChangesAsync(cancellationToken);
        _logger.LogInformation(
            "Discovered {Count} devices for household {HouseholdId}", discovered.Count, householdId);
        return discovered.Count;
    }
}
