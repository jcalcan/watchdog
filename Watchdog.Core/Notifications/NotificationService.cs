using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>Safe suppression reason categories (never leak payloads/ids).</summary>
public static class SuppressionReason
{
    public const string EmailDisabled = "email_disabled";
    public const string QuietHours = "quiet_hours";
    public const string DeviceMuted = "device_muted";
    public const string NoNotifiableEvent = "no_notifiable_event";
    public const string NoRecipient = "no_recipient";
    public const string SnoozedAll = "snoozed_all";
    public const string DeviceSnoozed = "device_snoozed";
}

/// <summary>
/// Pure decision helpers for notifications: default preferences, quiet-hours
/// evaluation (timezone-aware, wrap-around safe), event-type filtering, and the
/// safe email summary composer. No I/O, so it is trivially unit-testable.
/// </summary>
public static class NotificationService
{
    /// <summary>How long to collect grouped events before sending one summary.</summary>
    public static readonly TimeSpan CollectionWindow = TimeSpan.FromSeconds(60);

    /// <summary>Max transient send attempts before marking the notification failed.</summary>
    public const int MaxSendAttempts = 5;

    /// <summary>Preferences used when a household has none stored yet (email on, no quiet hours).</summary>
    public static NotificationPreference DefaultPreference(Guid householdId) => new()
    {
        HouseholdId = householdId,
        EmailAlertsEnabled = true,
        QuietHoursStart = null,
        QuietHoursEnd = null,
        QuietHoursTimeZone = null,
        MinEventTypesCsv = null,
    };

    /// <summary>
    /// True when <paramref name="instant"/> falls inside the preference's
    /// quiet-hours window, evaluated in the preference timezone. A window that
    /// wraps past midnight (start &gt; end) is handled. No window configured =&gt; false.
    /// </summary>
    public static bool IsInQuietHours(NotificationPreference pref, DateTimeOffset instant)
    {
        if (pref.QuietHoursStart is not { } start || pref.QuietHoursEnd is not { } end)
        {
            return false;
        }
        if (start == end)
        {
            return false; // zero-length window: nothing is quiet
        }

        var tz = ResolveTimeZone(pref.QuietHoursTimeZone);
        var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, tz).DateTime);

        // Non-wrapping window (e.g. 01:00–06:00): inside when start <= t < end.
        if (start < end)
        {
            return local >= start && local < end;
        }
        // Wrapping window (e.g. 22:00–07:00): inside when t >= start OR t < end.
        return local >= start || local < end;
    }

    /// <summary>
    /// Parses the allow-list of notifiable event types. Empty/null means "all
    /// accepted types notify". Returns the set, or null to mean "no filter".
    /// </summary>
    public static HashSet<string>? ParseNotifiableTypes(NotificationPreference pref)
    {
        if (string.IsNullOrWhiteSpace(pref.MinEventTypesCsv))
        {
            return null; // no filter
        }
        var set = pref.MinEventTypesCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        return set.Count == 0 ? null : set;
    }

    private static TimeZoneInfo ResolveTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return TimeZoneInfo.Utc;
        }
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception)
        {
            // Unknown/invalid id -> fail safe to UTC (never throw in the pipeline).
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>Human label for a Ring event type (keeps unknown types readable).</summary>
    public static string EventLabel(string eventType) => eventType switch
    {
        "motion_detected" => "Motion",
        "button_press" => "Doorbell press",
        "contact_sensor_faulted" => "Contact opened",
        "contact_sensor_cleared" => "Contact closed",
        _ => eventType.Replace('_', ' '),
    };

    /// <summary>
    /// Builds the SAFE incident email subject + body from the group's alerts and a
    /// dashboard link. Uses device names, event labels, and the newest time only —
    /// never Ring ids, payloads, tokens, or secrets.
    /// </summary>
    public static (string Subject, string Body) ComposeSummary(
        IReadOnlyList<NotificationAlert> alerts, string dashboardUrl)
    {
        var devices = alerts.Select(a => a.DeviceName).Distinct().ToList();
        var labels = alerts
            .Select(a => string.IsNullOrWhiteSpace(a.SubType) ? EventLabel(a.EventType) : $"{EventLabel(a.EventType)} ({a.SubType})")
            .Distinct()
            .ToList();
        var newest = alerts.Max(a => a.CreatedAt);
        var count = alerts.Count;

        var deviceList = devices.Count <= 2 ? string.Join(", ", devices) : $"{devices[0]} and {devices.Count - 1} more";
        var subject = count == 1
            ? $"Watchdog alert: {labels[0]} at {deviceList}"
            : $"Watchdog alert: {count} events at {deviceList}";

        var body =
            "Watchdog detected activity on your Ring devices.\n\n" +
            $"When: {newest:yyyy-MM-dd HH:mm} UTC\n" +
            $"Devices: {string.Join(", ", devices)}\n" +
            $"Events: {string.Join(", ", labels)}\n" +
            $"Total events in this incident: {count}\n\n" +
            $"View details in your dashboard: {dashboardUrl}\n\n" +
            "You can change alert settings (quiet hours, muted devices, email on/off) " +
            "from your Watchdog dashboard.\n\n" +
            "Watchdog is an independent project and is not endorsed by Ring.";

        return (subject, body);
    }
}
