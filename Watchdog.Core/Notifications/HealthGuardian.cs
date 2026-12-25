using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>A single health reading used by the transition detector (safe fields).</summary>
public sealed record HealthReading(
    Guid DeviceId,
    bool Online,
    int? BatteryPercent,
    string? SignalStrength,
    DateTimeOffset SampledAt,
    PowerType EffectivePowerType = PowerType.Unknown);

/// <summary>The set of condition kinds a reading currently satisfies.</summary>
public sealed record ConditionSnapshot(bool Offline, bool LowBattery, bool PoorSignal);

/// <summary>Pure Health Guardian decisions: classify a reading honestly against prefs.</summary>
public static class HealthGuardian
{
    /// <summary>Signal values treated as "poor" (lower-cased). Honest, conservative set.</summary>
    public static bool IsPoorSignal(string? value) =>
        !string.IsNullOrWhiteSpace(value) && PoorSignalValues.Contains(value.Trim());

    private static readonly HashSet<string> PoorSignalValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "poor", "weak", "low", "bad",
    };

    /// <summary>
    /// Which conditions a reading satisfies. Condition TRACKING is deliberately
    /// decoupled from notification toggles: quiet hours, mutes, and alert
    /// switches suppress delivery, never dashboard visibility. (Dec 21 bug:
    /// Backdoor signal was poor from 2:08 AM with no attention badge because
    /// poor-signal alerts defaulted off and no condition was ever recorded.)
    /// HONEST DATA ONLY:
    ///   - Battery is evaluated ONLY when a real (non-null) percentage is present,
    ///     so line-powered devices (null battery / sentinel) never go LowBattery.
    ///   - Signal is evaluated ONLY when a non-null value is present.
    ///   - The low-battery threshold preference tunes tracking; when alerts are
    ///     disabled (null) a conservative 20% still surfaces on the dashboard.
    /// </summary>
    public static ConditionSnapshot Classify(HealthReading reading, NotificationPreference pref)
    {
        var offline = !reading.Online;
        var threshold = pref.LowBatteryThreshold ?? 20;
        var lowBattery = reading.EffectivePowerType != PowerType.LinePowered
            && reading.BatteryPercent is { } battery && battery <= threshold;
        var poorSignal = IsPoorSignal(reading.SignalStrength);
        return new ConditionSnapshot(offline, lowBattery, poorSignal);
    }

    /// <summary>True when the snapshot reports the given condition kind.</summary>
    public static bool Has(ConditionSnapshot snapshot, HealthConditionKind kind) => kind switch
    {
        HealthConditionKind.Offline => snapshot.Offline,
        HealthConditionKind.LowBattery => snapshot.LowBattery,
        HealthConditionKind.PoorSignal => snapshot.PoorSignal,
        _ => false,
    };

    /// <summary>The "entering" transition for a condition kind.</summary>
    public static HealthTransition EnterTransition(HealthConditionKind kind) => kind switch
    {
        HealthConditionKind.Offline => HealthTransition.WentOffline,
        HealthConditionKind.LowBattery => HealthTransition.LowBattery,
        HealthConditionKind.PoorSignal => HealthTransition.PoorSignal,
        _ => HealthTransition.Reminder,
    };

    /// <summary>The "recovering" transition for a condition kind.</summary>
    public static HealthTransition RecoverTransition(HealthConditionKind kind) => kind switch
    {
        HealthConditionKind.Offline => HealthTransition.Recovered,
        HealthConditionKind.LowBattery => HealthTransition.BatteryRecovered,
        HealthConditionKind.PoorSignal => HealthTransition.SignalImproved,
        _ => HealthTransition.Reminder,
    };

    /// <summary>Human-readable duration: "45 seconds", "1 minute", "2 hours 14 minutes", "3 days 4 hours".</summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        if (duration.TotalSeconds < 60)
        {
            var seconds = Math.Max(1, (int)Math.Round(duration.TotalSeconds));
            return seconds == 1 ? "1 second" : $"{seconds} seconds";
        }
        if (duration.TotalMinutes < 60)
        {
            var minutes = (int)Math.Round(duration.TotalMinutes);
            return minutes == 1 ? "1 minute" : $"{minutes} minutes";
        }
        if (duration.TotalHours < 24)
        {
            var hours = (int)duration.TotalHours;
            var minutes = duration.Minutes;
            var hourPart = hours == 1 ? "1 hour" : $"{hours} hours";
            return minutes == 0 ? hourPart
                : $"{hourPart} {(minutes == 1 ? "1 minute" : $"{minutes} minutes")}";
        }
        var days = (int)duration.TotalDays;
        var restHours = duration.Hours;
        var dayPart = days == 1 ? "1 day" : $"{days} days";
        return restHours == 0 ? dayPart
            : $"{dayPart} {(restHours == 1 ? "1 hour" : $"{restHours} hours")}";
    }

    /// <summary>A short, safe human label for a transition (used in emails/UI).</summary>
    public static string Label(HealthTransition transition, string deviceName, TimeSpan? offlineDuration = null) => transition switch
    {
        HealthTransition.WentOffline => $"{deviceName} went offline",
        HealthTransition.Recovered => offlineDuration is { } d
            ? $"{deviceName} is back online after {FormatDuration(d)} offline"
            : $"{deviceName} is back online",
        HealthTransition.LowBattery => $"{deviceName} battery is low",
        HealthTransition.BatteryRecovered => $"{deviceName} battery recovered",
        HealthTransition.PoorSignal => $"{deviceName} signal is poor",
        HealthTransition.SignalImproved => $"{deviceName} signal improved",
        HealthTransition.Reminder => $"{deviceName} still needs attention",
        _ => deviceName,
    };

    /// <summary>A short label for a condition kind, for the attention summary.</summary>
    public static string KindLabel(HealthConditionKind kind) => kind switch
    {
        HealthConditionKind.Offline => "Offline",
        HealthConditionKind.LowBattery => "Low battery",
        HealthConditionKind.PoorSignal => "Poor signal",
        _ => "Unknown",
    };

    /// <summary>The dedupe key for a transition at a specific sample instant.</summary>
    public static string DedupeKey(Guid deviceId, HealthConditionKind kind, HealthTransition transition, DateTimeOffset occurredAt) =>
        $"{deviceId:N}:{(int)kind}:{(int)transition}:{occurredAt.UtcTicks}";
}
