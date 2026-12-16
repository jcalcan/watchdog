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
///
/// Eligibility (D1): discovery runs ONLY for a claimed, non-unlinked,
/// non-needs_relink account link. Reconciliation (D2): a device that a
/// SUCCESSFUL full discovery no longer lists is marked removed_at (not deleted);
/// a device that returns clears removed_at; a partial/failed discovery marks
/// nothing removed.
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
    /// Runs discovery for a household and upserts the returned devices, reconciling
    /// removals. Returns the number of devices seen in this run. Throws if the
    /// household has no eligible (claimed, linked, non-needs_relink) link.
    /// </summary>
    public async Task<int> DiscoverAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var link = await _links.FindLinkByHouseholdAsync(householdId, cancellationToken)
            ?? throw new InvalidOperationException($"Household {householdId} has no linked Ring account.");

        // D1 eligibility: only a claimed, active, non-needs_relink link can discover.
        if (link.ClaimStatus != ClaimStatus.Claimed)
        {
            throw new InvalidOperationException("Account link is not claimed; cannot discover.");
        }
        if (link.UnlinkedAt is not null)
        {
            throw new InvalidOperationException("Account link has been unlinked; cannot discover.");
        }
        if (link.NeedsRelink)
        {
            throw new NeedsRelinkException(link.Id);
        }

        // Fetch with a single reactive refresh on a Ring 401 (L7 serialized path
        // provides the access token; EnsureValidAccessTokenAsync handles refresh).
        var discovered = await FetchWithRefreshAsync(link.Id, cancellationToken);

        var existing = await _devices.GetByHouseholdAsync(householdId, cancellationToken);
        var byRingId = existing.ToDictionary(d => d.RingDeviceId, StringComparer.Ordinal);
        var now = _clock.UtcNow;
        var seenRingIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var dto in discovered)
        {
            seenRingIds.Add(dto.RingDeviceId);
            if (byRingId.TryGetValue(dto.RingDeviceId, out var device))
            {
                // Update in place: idempotent, no new row for a known device.
                device.Name = dto.Name;          // rename reflected
                device.Kind = dto.Kind;
                device.PowerType = dto.PowerType;
                device.LastSeenAt = now;
                device.RemovedAt = null;         // a device that returned is no longer removed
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

        // D2: this was a SUCCESSFUL full discovery, so any previously-known device
        // not in the result is marked removed (not deleted). A failed discovery
        // throws before reaching here, so devices are never removed on failure.
        foreach (var device in existing)
        {
            if (!seenRingIds.Contains(device.RingDeviceId) && device.RemovedAt is null)
            {
                device.RemovedAt = now;
                _logger.LogInformation(
                    "Device {DeviceId} absent from discovery; marked removed.", device.Id);
            }
        }

        await _devices.SaveChangesAsync(cancellationToken);
        _logger.LogInformation(
            "Discovered {Count} devices for household {HouseholdId}", discovered.Count, householdId);
        return discovered.Count;
    }

    private async Task<IReadOnlyList<RingDeviceDto>> FetchWithRefreshAsync(
        Guid linkId, CancellationToken cancellationToken)
    {
        var accessToken = await _linking.EnsureValidAccessTokenAsync(linkId, cancellationToken);
        try
        {
            return await _ring.DiscoverDevicesAsync(accessToken, cancellationToken);
        }
        catch (RingApiException ex) when (ex.StatusCode == 401)
        {
            // Reactive refresh ONCE, then one retry. EnsureValidAccessTokenAsync
            // force-refreshes by marking the token stale is not available here, so
            // we call it again; if the token was already refreshed it returns the
            // current one. A second 401 propagates.
            _logger.LogInformation("Discovery got 401; refreshing once and retrying.");
            var refreshed = await _linking.ForceRefreshAccessTokenAsync(linkId, cancellationToken);
            return await _ring.DiscoverDevicesAsync(refreshed, cancellationToken);
        }
    }
}
