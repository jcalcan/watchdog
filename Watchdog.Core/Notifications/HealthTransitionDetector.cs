using Microsoft.Extensions.Logging;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>
/// Applies a device health reading, detects condition transitions (offline /
/// recovered, low battery / recovered, poor signal / improved) against the
/// stored per-device condition state, and enqueues ONE health notification per
/// transition. Idempotent: the condition row is the dedupe anchor (no state
/// change =&gt; no notification), and each enqueue uses a UNIQUE dedupe key, so
/// duplicate webhooks and repeated polling never double-notify.
///
/// Out-of-order safe: a reading older than the condition's last sample is
/// ignored for state changes (the newest honest reading wins).
/// </summary>
public sealed class HealthTransitionDetector
{
    private readonly INotificationStore _store;
    private readonly ILogger<HealthTransitionDetector> _logger;

    public HealthTransitionDetector(INotificationStore store, ILogger<HealthTransitionDetector> logger)
    {
        _store = store;
        _logger = logger;
    }

    private static readonly HealthConditionKind[] Kinds =
    {
        HealthConditionKind.Offline, HealthConditionKind.LowBattery, HealthConditionKind.PoorSignal,
    };

    /// <summary>
    /// Processes one reading for a device in a household. Reads the household's
    /// preferences, classifies the reading honestly, and for each condition kind
    /// records the enter/recover transition when it flips, updating the condition
    /// row and enqueuing a notification. Returns the number of transitions enqueued.
    /// </summary>
    public async Task<int> ApplyAsync(
        Guid householdId, HealthReading reading, CancellationToken cancellationToken = default)
    {
        var pref = await _store.GetPreferenceAsync(householdId, cancellationToken)
            ?? NotificationService.DefaultPreference(householdId);
        var snapshot = HealthGuardian.Classify(reading, pref);
        var existing = (await _store.GetDeviceConditionsAsync(reading.DeviceId, cancellationToken))
            .ToDictionary(c => c.Kind);

        var enqueued = 0;
        foreach (var kind in Kinds)
        {
            // Honest data only: a reading that carries no battery (null) tells us
            // NOTHING about the battery condition, so it must not enter OR clear it.
            // Likewise for signal. Offline is always carried (the online bool).
            if (kind == HealthConditionKind.LowBattery
                && reading.EffectivePowerType == PowerType.LinePowered)
            {
                // Wired devices have no low-battery condition. Resolve a stale
                // one silently; never alert "recovered" for a power setting.
                if (existing.TryGetValue(kind, out var stale) && stale.Active
                    && reading.SampledAt >= stale.LastSampleAt)
                {
                    stale.Active = false;
                    stale.ResolvedAt = reading.SampledAt;
                    stale.LastSampleAt = reading.SampledAt;
                    await _store.UpsertConditionAsync(stale, cancellationToken);
                }
                continue;
            }
            if (kind == HealthConditionKind.LowBattery && reading.BatteryPercent is null)
            {
                continue;
            }
            if (kind == HealthConditionKind.PoorSignal && string.IsNullOrWhiteSpace(reading.SignalStrength))
            {
                continue;
            }

            var nowActive = HealthGuardian.Has(snapshot, kind);
            existing.TryGetValue(kind, out var row);
            var wasActive = row is { Active: true };

            // Out-of-order guard: never let an older reading change state.
            if (row is not null && reading.SampledAt < row.LastSampleAt)
            {
                continue;
            }

            if (nowActive && !wasActive)
            {
                // Entering the condition.
                row = Upsert(row, householdId, reading.DeviceId, kind, active: true, reading.SampledAt);
                row.Since = reading.SampledAt;
                row.ResolvedAt = null;
                await _store.UpsertConditionAsync(row, cancellationToken);
                if (await EnqueueAsync(householdId, reading.DeviceId, kind,
                        HealthGuardian.EnterTransition(kind), reading.SampledAt, cancellationToken))
                {
                    row.LastNotifiedAt = reading.SampledAt;
                    await _store.UpsertConditionAsync(row, cancellationToken);
                    enqueued++;
                }
            }
            else if (!nowActive && wasActive)
            {
                // Recovering from the condition.
                row!.Active = false;
                row.ResolvedAt = reading.SampledAt;
                row.LastSampleAt = reading.SampledAt;
                await _store.UpsertConditionAsync(row, cancellationToken);
                if (await EnqueueAsync(householdId, reading.DeviceId, kind,
                        HealthGuardian.RecoverTransition(kind), reading.SampledAt, cancellationToken))
                {
                    enqueued++;
                }
            }
            else if (row is not null)
            {
                // No flip: just advance the sample time (keeps reminder anchor fresh).
                row.LastSampleAt = reading.SampledAt;
                await _store.UpsertConditionAsync(row, cancellationToken);
            }
        }

        if (enqueued > 0)
        {
            _logger.LogInformation("Health transitions enqueued: {Count}.", enqueued);
        }
        return enqueued;
    }

    private static DeviceHealthCondition Upsert(
        DeviceHealthCondition? row, Guid householdId, Guid deviceId, HealthConditionKind kind,
        bool active, DateTimeOffset sampleAt)
    {
        row ??= new DeviceHealthCondition
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            DeviceId = deviceId,
            Kind = kind,
        };
        row.Active = active;
        row.LastSampleAt = sampleAt;
        return row;
    }

    private async Task<bool> EnqueueAsync(
        Guid householdId, Guid deviceId, HealthConditionKind kind, HealthTransition transition,
        DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        return await _store.TryEnqueueHealthNotificationAsync(new HealthNotification
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            DeviceId = deviceId,
            Kind = kind,
            Transition = transition,
            DedupeKey = HealthGuardian.DedupeKey(deviceId, kind, transition, occurredAt),
            OccurredAt = occurredAt,
            Status = HealthNotificationStatus.Pending,
            CreatedAt = occurredAt,
        }, cancellationToken);
    }
}
