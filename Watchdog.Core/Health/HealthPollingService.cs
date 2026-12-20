using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Core.Notifications;
using Watchdog.Core.Ring;

namespace Watchdog.Core.Health;

/// <summary>
/// The Health Guardian poll logic. Because Ring has NO battery webhook, battery
/// and online status are polled on a schedule and stored as health samples.
///
/// The actual timer lives in a hosted service (Infrastructure); this class holds
/// the per-cycle logic so a test can run exactly ONE deterministic cycle via
/// <see cref="RunPollCycleAsync"/> without waiting for the interval.
/// </summary>
public sealed class HealthPollingService
{
    private readonly IHealthPollingStore _store;
    private readonly AccountLinkingService _linking;
    private readonly IRingApiClient _ring;
    private readonly IClock _clock;
    private readonly HealthTransitionDetector _detector;
    private readonly ILogger<HealthPollingService> _logger;

    public HealthPollingService(
        IHealthPollingStore store,
        AccountLinkingService linking,
        IRingApiClient ring,
        IClock clock,
        HealthTransitionDetector detector,
        ILogger<HealthPollingService> logger)
    {
        _store = store;
        _linking = linking;
        _ring = ring;
        _clock = clock;
        _detector = detector;
        _logger = logger;
    }

    /// <summary>
    /// Runs one poll cycle: for every household with a live link, read each
    /// device's health and write a health sample (source=poll). Returns the
    /// number of samples written. Backs off on HTTP 429 (never hammers the API).
    /// </summary>
    public async Task<int> RunPollCycleAsync(CancellationToken cancellationToken = default)
    {
        var links = await _store.GetLiveLinksAsync(cancellationToken);
        var written = 0;

        foreach (var link in links)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string accessToken;
            try
            {
                accessToken = await _linking.EnsureValidAccessTokenAsync(link.Id, cancellationToken);
            }
            catch (NeedsRelinkException)
            {
                // Refresh definitively rejected: the link now needs re-linking. Skip
                // it this cycle; the UI surfaces needs_relink. Not a hard error.
                _logger.LogWarning("Skipping poll: link needs relink.");
                continue;
            }
            catch (TransientLinkException)
            {
                // Temporary Ring/network/refresh failure: the link is still healthy.
                // Skip this cycle and try again next tick; never downgrade the link.
                _logger.LogWarning("Skipping poll: transient Ring/refresh failure.");
                continue;
            }
            catch (ConfigurationLinkException)
            {
                // Server-side request/config error (e.g. 406): retrying won't help
                // and the link is NOT downgraded. The service-level log already
                // captured the safe diagnostics; skip this cycle.
                _logger.LogWarning("Skipping poll: Ring token request configuration error.");
                continue;
            }

            // Live links are claimed, so HouseholdId is set; guard defensively.
            if (link.HouseholdId is null)
            {
                continue;
            }
            var devices = await _store.GetDevicesAsync(link.HouseholdId.Value, cancellationToken);
            foreach (var device in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Skip devices removed from the Ring account (removed_at set): no
                // point polling a device that is gone.
                if (device.RemovedAt is not null)
                {
                    continue;
                }

                try
                {
                    var health = await _ring.GetDeviceHealthAsync(accessToken, device.RingDeviceId, cancellationToken);
                    var sampledAt = _clock.UtcNow;
                    _store.AddHealthSample(new HealthSample
                    {
                        Id = Guid.NewGuid(),
                        DeviceId = device.Id,
                        SampledAt = sampledAt,
                        OnlineState = health.OnlineState,
                        BatteryPercent = health.BatteryPercent,     // 255/absent already normalized to null
                        SignalStrength = health.SignalStrength,     // text until OH#25
                        EventTimeUtc = health.ReportedAt,           // null for never-reported epoch
                        Source = HealthSampleSource.Poll,
                    });
                    written++;

                    // Reflect the freshest reading on the device too.
                    device.LastOnlineState = health.OnlineState;
                    device.LastSeenAt = sampledAt;

                    // Health Guardian: detect condition transitions from this
                    // reading. Honest data only — the DTO already normalizes the
                    // battery sentinel / absent battery / epoch to null.
                    await _detector.ApplyAsync(
                        link.HouseholdId.Value,
                        new HealthReading(device.Id, health.OnlineState, health.BatteryPercent, health.SignalStrength, sampledAt),
                        cancellationToken);
                }
                catch (RingRateLimitedException ex)
                {
                    // 429: respect the rate limit. Stop polling this household's
                    // remaining devices this cycle rather than hammering the API.
                    _logger.LogWarning(
                        "Rate limited polling household {HouseholdId}; backing off (retry-after {RetryAfter})",
                        link.HouseholdId, ex.RetryAfter);
                    break;
                }
            }

            await _store.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation("Health poll cycle wrote {Count} samples", written);
        return written;
    }
}
