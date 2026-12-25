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
            written += await PollLinkAsync(link, onlyMissingOrStale: false, cancellationToken);
        }
        _logger.LogInformation("Health poll cycle wrote {Count} samples", written);
        return written;
    }

    /// <summary>
    /// Immediate bounded poll after discovery/Refresh. Only devices with no
    /// sample or a sample older than five minutes are polled, so a newly shared
    /// device gets health now and repeated Refresh clicks do not duplicate
    /// samples or transition alerts.
    /// </summary>
    public async Task<int> PollHouseholdAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        var link = await _store.GetLiveLinkAsync(householdId, cancellationToken);
        if (link is null) return 0;
        var written = await PollLinkAsync(link, onlyMissingOrStale: true, cancellationToken);
        _logger.LogInformation("Immediate health poll wrote {Count} samples", written);
        return written;
    }

    private async Task<int> PollLinkAsync(
        RingAccountLink link, bool onlyMissingOrStale, CancellationToken cancellationToken)
    {
        string accessToken;
        try
        {
            accessToken = await _linking.EnsureValidAccessTokenAsync(link.Id, cancellationToken);
        }
        catch (NeedsRelinkException)
        {
            _logger.LogWarning("Skipping poll: link needs relink.");
            return 0;
        }
        catch (TransientLinkException)
        {
            _logger.LogWarning("Skipping poll: transient Ring/refresh failure.");
            return 0;
        }
        catch (ConfigurationLinkException)
        {
            _logger.LogWarning("Skipping poll: Ring token request configuration error.");
            return 0;
        }

        if (link.HouseholdId is null) return 0;
        var householdId = link.HouseholdId.Value;
        var devices = (await _store.GetDevicesAsync(householdId, cancellationToken))
            .Where(d => d.RemovedAt is null)
            .Take(100)
            .ToList();
        if (onlyMissingOrStale && devices.Count > 0)
        {
            var cutoff = _clock.UtcNow.AddMinutes(-5);
            var fresh = await _store.GetFreshSampledDeviceIdsAsync(
                devices.Select(d => d.Id).ToList(), cutoff, cancellationToken);
            devices = devices.Where(d => !fresh.Contains(d.Id)).ToList();
        }

        var written = 0;
        foreach (var device in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var health = await _ring.GetDeviceHealthAsync(
                    accessToken, device.RingDeviceId, cancellationToken);
                var sampledAt = _clock.UtcNow;
                _store.AddHealthSample(new HealthSample
                {
                    Id = Guid.NewGuid(),
                    DeviceId = device.Id,
                    SampledAt = sampledAt,
                    OnlineState = health.OnlineState,
                    BatteryPercent = health.BatteryPercent,
                    SignalStrength = health.SignalStrength,
                    EventTimeUtc = health.ReportedAt,
                    Source = HealthSampleSource.Poll,
                });
                written++;
                // Correct a stale power label when this reading proves one
                // (e.g. doorbell mislabeled line-powered, now reporting %).
                if (health.PowerType != PowerType.Unknown)
                    device.PowerType = health.PowerType;
                else if (health.BatteryPercent is not null)
                    device.PowerType = PowerType.Battery;
                device.LastOnlineState = health.OnlineState;
                device.LastSeenAt = sampledAt;
                await _detector.ApplyAsync(
                    householdId,
                    new HealthReading(device.Id, health.OnlineState,
                        health.BatteryPercent, health.SignalStrength, sampledAt,
                        device.EffectivePowerType),
                    cancellationToken);
            }
            catch (RingRateLimitedException ex)
            {
                _logger.LogWarning(
                    "Rate limited polling household; backing off (retry-after {RetryAfter})",
                    ex.RetryAfter);
                break;
            }
        }
        await _store.SaveChangesAsync(cancellationToken);
        return written;
    }
}
