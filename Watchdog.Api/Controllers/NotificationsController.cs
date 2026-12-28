using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Watchdog.Api.Auth;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Household notification settings + recent notification history. Authenticated
/// and household-scoped via <see cref="CurrentSession"/>. Returns only safe
/// fields — never Ring ids, payloads, tokens, or secrets.
/// </summary>
[ApiController]
[Route("api/notifications")]
[RequireSession]
public sealed class NotificationsController : ControllerBase
{
    private readonly INotificationStore _store;
    private readonly CurrentSession _current;
    private readonly IClock _clock;
    private readonly ILogger<NotificationsController> _logger;

    public NotificationsController(
        INotificationStore store, CurrentSession current, IClock clock,
        ILogger<NotificationsController> logger)
    {
        _store = store;
        _current = current;
        _clock = clock;
        _logger = logger;
    }

    public sealed record PreferencesBody(
        bool EmailAlertsEnabled,
        bool PushAlertsEnabled,
        string? QuietHoursStart,
        string? QuietHoursEnd,
        string? QuietHoursTimeZone,
        string[]? MinEventTypes,
        string[]? MutedDeviceIds,
        bool DeviceOfflineAlertsEnabled,
        int? LowBatteryThreshold,
        bool PoorSignalAlertsEnabled,
        int? ReminderIntervalMinutes);

    public sealed record PreferencesView(
        bool EmailAlertsEnabled,
        bool PushAlertsEnabled,
        string? QuietHoursStart,
        string? QuietHoursEnd,
        string? QuietHoursTimeZone,
        string[] MinEventTypes,
        string[] MutedDeviceIds,
        bool DeviceOfflineAlertsEnabled,
        int? LowBatteryThreshold,
        bool PoorSignalAlertsEnabled,
        int? ReminderIntervalMinutes);

    public sealed record NotificationView(
        Guid GroupId, string Status, string? SuppressedReason,
        DateTimeOffset FirstEventAt, DateTimeOffset? SentAt);

    /// <summary>Returns the household's notification preferences + muted devices.</summary>
    [HttpGet]
    [RequireOwner]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var pref = await _store.GetPreferenceAsync(_current.HouseholdId, cancellationToken)
            ?? NotificationService.DefaultPreference(_current.HouseholdId);
        var muted = await _store.GetMutedDeviceIdsAsync(_current.HouseholdId, cancellationToken);

        return Ok(new PreferencesView(
            pref.EmailAlertsEnabled,
            pref.PushAlertsEnabled,
            pref.QuietHoursStart?.ToString("HH:mm"),
            pref.QuietHoursEnd?.ToString("HH:mm"),
            pref.QuietHoursTimeZone,
            (NotificationService.ParseNotifiableTypes(pref) ?? new HashSet<string>()).ToArray(),
            muted.Select(id => id.ToString()).ToArray(),
            pref.DeviceOfflineAlertsEnabled,
            pref.LowBatteryThreshold,
            pref.PoorSignalAlertsEnabled,
            pref.ReminderIntervalMinutes));
    }

    /// <summary>Updates the household's notification preferences + muted devices.</summary>
    [HttpPut]
    [RequireOwner]
    public async Task<IActionResult> Update([FromBody] PreferencesBody body, CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return Problem(title: "Missing body", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryParseTime(body.QuietHoursStart, out var start)
            || !TryParseTime(body.QuietHoursEnd, out var end))
        {
            return Problem(
                title: "Invalid quiet hours",
                detail: "Quiet hours must be HH:mm (24-hour) or omitted.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        // A timezone is accepted only if the server recognizes it; otherwise reject
        // so the user does not silently get UTC.
        if (!string.IsNullOrWhiteSpace(body.QuietHoursTimeZone) && !IsKnownTimeZone(body.QuietHoursTimeZone!))
        {
            return Problem(
                title: "Unknown timezone",
                detail: "Provide a valid IANA timezone id (e.g. America/Chicago).",
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (body.LowBatteryThreshold is { } t && (t < 1 || t > 100))
        {
            return Problem(
                title: "Invalid low-battery threshold",
                detail: "The low-battery threshold must be between 1 and 100, or omitted to disable.",
                statusCode: StatusCodes.Status400BadRequest);
        }
        if (body.ReminderIntervalMinutes is { } r && r < 0)
        {
            return Problem(
                title: "Invalid reminder interval",
                detail: "The reminder interval must be zero or more minutes.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var now = _clock.UtcNow;
        var csv = body.MinEventTypes is { Length: > 0 }
            ? string.Join(',', body.MinEventTypes.Where(t => !string.IsNullOrWhiteSpace(t)))
            : null;

        await _store.UpsertPreferenceAsync(new NotificationPreference
        {
            HouseholdId = _current.HouseholdId,
            EmailAlertsEnabled = body.EmailAlertsEnabled,
            PushAlertsEnabled = body.PushAlertsEnabled,
            QuietHoursStart = start,
            QuietHoursEnd = end,
            QuietHoursTimeZone = string.IsNullOrWhiteSpace(body.QuietHoursTimeZone) ? null : body.QuietHoursTimeZone,
            MinEventTypesCsv = csv,
            DeviceOfflineAlertsEnabled = body.DeviceOfflineAlertsEnabled,
            LowBatteryThreshold = body.LowBatteryThreshold,
            PoorSignalAlertsEnabled = body.PoorSignalAlertsEnabled,
            ReminderIntervalMinutes = body.ReminderIntervalMinutes is { } rm && rm > 0 ? rm : null,
            UpdatedAt = now,
        }, cancellationToken);

        // Muted devices: only ids that are valid GUIDs; the store ignores any not
        // owned by this household.
        var muteIds = (body.MutedDeviceIds ?? Array.Empty<string>())
            .Select(s => Guid.TryParse(s, out var g) ? g : (Guid?)null)
            .Where(g => g is not null)
            .Select(g => g!.Value)
            .ToList();
        await _store.SetMutedDevicesAsync(_current.HouseholdId, muteIds, now, cancellationToken);

        return await Get(cancellationToken);
    }

    public sealed record HealthAttentionDto(
        Guid DeviceId, string DeviceName, string Reason, DateTimeOffset Since, DateTimeOffset LastSampleAt);

    /// <summary>
    /// Devices currently needing attention: one entry per active health condition
    /// with the reason, since when, and last sample time. Safe fields only.
    /// </summary>
    [HttpGet("health-summary")]
    [RequireCaregiverPermission(CaregiverPermission.Health)]
    public async Task<IActionResult> HealthSummary(CancellationToken cancellationToken)
    {
        var rows = await _store.GetHealthAttentionAsync(_current.HouseholdId, cancellationToken);
        return Ok(rows.Select(r => new HealthAttentionDto(
            r.DeviceId, r.DeviceName, HealthGuardian.KindLabel(r.Kind), r.Since, r.LastSampleAt)));
    }

    /// <summary>Recent notification outcomes (sent/suppressed/failed) for the history view.</summary>
    [HttpGet("history")]
    [RequireCaregiverPermission(CaregiverPermission.Alerts)]
    public async Task<IActionResult> History(CancellationToken cancellationToken)
    {
        var rows = await _store.GetRecentNotificationsAsync(_current.HouseholdId, 50, cancellationToken);
        return Ok(rows.Select(n => new NotificationView(
            n.GroupId, n.Status.ToString().ToLowerInvariant(), n.SuppressedReason, n.FirstEventAt, n.SentAt)));
    }

    public sealed record SnoozeView(
        Guid? DeviceId, string? DeviceName,
        DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    public sealed record SnoozeBody(Guid? DeviceId, int DurationMinutes);

    /// <summary>Currently-active snoozes (household-wide and per-device).</summary>
    [HttpGet("snoozes")]
    [RequireCaregiverPermission(CaregiverPermission.Alerts)]
    public async Task<IActionResult> Snoozes(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var rows = await _store.GetSnoozesActiveAtAsync(_current.HouseholdId, now, cancellationToken);
        var views = new List<SnoozeView>();
        foreach (var row in rows.OrderBy(r => r.DeviceId is null ? 0 : 1).ThenBy(r => r.EndsAt))
        {
            var name = row.DeviceId is { } id
                ? await _store.GetDeviceNameAsync(id, cancellationToken)
                : null;
            views.Add(new SnoozeView(row.DeviceId, name, row.StartsAt, row.EndsAt));
        }
        return Ok(views);
    }

    /// <summary>
    /// Starts (or replaces) a snooze: deviceId omitted silences all devices.
    /// Duration is bounded to <see cref="SnoozeLimits"/>; expiry auto-resumes.
    /// </summary>
    [HttpPost("snoozes")]
    [RequireOwner]
    public async Task<IActionResult> StartSnooze(
        [FromBody] SnoozeBody body, CancellationToken cancellationToken)
    {
        if (body is null
            || body.DurationMinutes < SnoozeLimits.MinMinutes
            || body.DurationMinutes > SnoozeLimits.MaxMinutes)
        {
            return Problem(
                title: "Invalid snooze duration",
                detail: $"Duration must be {SnoozeLimits.MinMinutes} to {SnoozeLimits.MaxMinutes} minutes.",
                statusCode: StatusCodes.Status400BadRequest);
        }
        var now = _clock.UtcNow;
        var ok = await _store.SetSnoozeAsync(new NotificationSnooze
        {
            Id = Guid.NewGuid(),
            HouseholdId = _current.HouseholdId,
            DeviceId = body.DeviceId,
            StartsAt = now,
            EndsAt = now.AddMinutes(body.DurationMinutes),
            CreatedAt = now,
        }, cancellationToken);
        if (!ok)
        {
            _logger.LogWarning("Snooze create rejected (scope=device, reason=unknown_device).");
            return Problem(title: "Unknown device", statusCode: StatusCodes.Status404NotFound);
        }
        // Safe log: scope/duration/end only, never household/device ids.
        _logger.LogInformation(
            "Snooze created (scope={Scope}, durationMinutes={DurationMinutes}, endsAt={EndsAt:o}).",
            body.DeviceId is null ? "all" : "device", body.DurationMinutes,
            now.AddMinutes(body.DurationMinutes));
        return await Snoozes(cancellationToken);
    }

    /// <summary>Resumes now: cancels the active snooze for a scope (omit deviceId for all).</summary>
    [HttpDelete("snoozes")]
    [RequireOwner]
    public async Task<IActionResult> CancelSnooze(
        [FromQuery] Guid? deviceId, CancellationToken cancellationToken)
    {
        var cancelled = await _store.CancelSnoozeAsync(
            _current.HouseholdId, deviceId, _clock.UtcNow, cancellationToken);
        _logger.LogInformation(
            "Snooze cancel (scope={Scope}, cancelled={Cancelled}).",
            deviceId is null ? "all" : "device", cancelled);
        return await Snoozes(cancellationToken);
    }

    private static bool TryParseTime(string? value, out TimeOnly? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true; // omitted is valid (disables that bound)
        }
        if (TimeOnly.TryParseExact(value, "HH:mm", out var t))
        {
            parsed = t;
            return true;
        }
        return false;
    }

    private static bool IsKnownTimeZone(string id)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
