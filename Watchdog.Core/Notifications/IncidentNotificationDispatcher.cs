using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>
/// Sends one summary email per incident group, after the 60-second collection
/// window, honoring household preferences (email on/off, quiet hours, per-device
/// mute, event-type filter). Runs OUTSIDE the request on a timer; a test calls
/// <see cref="RunOnceAsync"/> deterministically.
///
/// Idempotency: one <see cref="IncidentNotification"/> row per group (UNIQUE
/// group_id) is created when the group's first alert lands; this dispatcher only
/// transitions a Pending row to Sent/Suppressed/Failed, so duplicate webhook
/// delivery and outbox retries never send twice. Transient email failures keep
/// the row Pending with backoff until <see cref="NotificationService.MaxSendAttempts"/>.
/// </summary>
public sealed class IncidentNotificationDispatcher
{
    private readonly INotificationStore _store;
    private readonly IEmailSender _email;
    private readonly IClock _clock;
    private readonly ILogger<IncidentNotificationDispatcher> _logger;
    private readonly string _dashboardUrl;
    private readonly PushDeliveryDispatcher? _push;

    public IncidentNotificationDispatcher(
        INotificationStore store,
        IEmailSender email,
        IClock clock,
        NotificationDispatcherOptions options,
        ILogger<IncidentNotificationDispatcher> logger,
        PushDeliveryDispatcher? push = null)
    {
        _store = store;
        _email = email;
        _clock = clock;
        _logger = logger;
        _push = push;
        _dashboardUrl = string.IsNullOrWhiteSpace(options.DashboardUrl) ? "/" : options.DashboardUrl!;
    }

    /// <summary>
    /// Processes up to <paramref name="batchSize"/> due notifications. Returns the
    /// number of rows whose status changed (sent + suppressed + failed). Safe to
    /// call repeatedly.
    /// </summary>
    public async Task<int> RunOnceAsync(int batchSize = 50, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var due = await _store.GetDueNotificationsAsync(now, batchSize, cancellationToken);
        var changed = 0;

        foreach (var notification in due)
        {
            if (await ProcessOneAsync(notification, now, cancellationToken))
            {
                changed++;
            }
        }
        return changed;
    }

    private async Task<bool> ProcessOneAsync(
        IncidentNotification notification, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var pref = await _store.GetPreferenceAsync(notification.HouseholdId, cancellationToken)
            ?? NotificationService.DefaultPreference(notification.HouseholdId);

        // Channels (email/push) are independent switches checked after the
        // shared suppression rules below.

        // 1. Snooze: suppress when silenced at first-event time OR at dispatch
        //    time. Muting during the 60s grouping window (or before a retry)
        //    must stop delivery; resuming never retro-sends a suppressed row.
        var snoozes = (await _store.GetSnoozesActiveAtAsync(
                notification.HouseholdId, notification.FirstEventAt, cancellationToken))
            .Concat(await _store.GetSnoozesActiveAtAsync(
                notification.HouseholdId, now, cancellationToken)).ToList();
        _logger.LogInformation(
            "Incident dispatch snooze check (activeSnoozes={Count}, silenceAll={SilenceAll}, endsAt={EndsAt:o}).",
            snoozes.Count, snoozes.Any(x => x.DeviceId is null),
            snoozes.Where(x => x.DeviceId is null).Select(x => (DateTimeOffset?)x.EndsAt).Max());
        if (snoozes.Any(x => x.DeviceId is null))
        {
            return await SuppressAsync(notification, SuppressionReason.SnoozedAll, now, cancellationToken);
        }
        var snoozedDevices = snoozes
            .Where(x => x.DeviceId is not null).Select(x => x.DeviceId!.Value).ToHashSet();

        // 2. Quiet hours (evaluated at the first-event time, so an incident during
        //    quiet hours stays quiet even if the window ends before we run).
        if (NotificationService.IsInQuietHours(pref, notification.FirstEventAt))
        {
            return await SuppressAsync(notification, SuppressionReason.QuietHours, now, cancellationToken);
        }

        var alerts = await _store.GetGroupAlertsAsync(
            notification.HouseholdId, notification.GroupId, cancellationToken);
        if (alerts.Count == 0)
        {
            // Nothing to notify about (shouldn't happen) -> suppress quietly.
            return await SuppressAsync(notification, SuppressionReason.NoNotifiableEvent, now, cancellationToken);
        }

        // 3. Per-device snooze, then mute: drop alerts on silenced devices. A
        //    mixed incident still notifies for its unsilenced devices.
        var unsnoozed = alerts.Where(a => !snoozedDevices.Contains(a.DeviceId)).ToList();
        if (unsnoozed.Count == 0)
        {
            return await SuppressAsync(notification, SuppressionReason.DeviceSnoozed, now, cancellationToken);
        }
        var muted = (await _store.GetMutedDeviceIdsAsync(notification.HouseholdId, cancellationToken))
            .ToHashSet();
        var unmuted = unsnoozed.Where(a => !muted.Contains(a.DeviceId)).ToList();
        if (unmuted.Count == 0)
        {
            return await SuppressAsync(notification, SuppressionReason.DeviceMuted, now, cancellationToken);
        }

        // 4. Event-type allow-list.
        var notifiable = NotificationService.ParseNotifiableTypes(pref);
        var kept = notifiable is null ? unmuted : unmuted.Where(a => notifiable.Contains(a.EventType)).ToList();
        if (kept.Count == 0)
        {
            return await SuppressAsync(notification, SuppressionReason.NoNotifiableEvent, now, cancellationToken);
        }

        // 5. Channels. Push first (idempotent enqueue), then email fallback.
        var (subject, body) = NotificationService.ComposeSummary(kept, _dashboardUrl);
        var pushCovered = 0;
        if (pref.PushAlertsEnabled && _push is not null)
        {
            var devices = string.Join(", ", kept.Select(a => a.DeviceName).Distinct());
            var labels = string.Join(", ", kept.Select(a =>
                string.IsNullOrWhiteSpace(a.SubType)
                    ? NotificationService.EventLabel(a.EventType)
                    : $"{NotificationService.EventLabel(a.EventType)} ({a.SubType})").Distinct());
            pushCovered = await _push.EnqueueForHouseholdAsync(
                notification.HouseholdId,
                $"incident:{notification.GroupId:N}",
                new PushMessage(subject, $"{labels} at {devices}", _dashboardUrl,
                    $"incident:{notification.GroupId:N}"),
                cancellationToken);
        }

        if (!pref.EmailAlertsEnabled)
        {
            if (pushCovered > 0)
            {
                notification.Status = IncidentNotificationStatus.Sent;
                notification.SentAt = now;
                await _store.SaveNotificationAsync(notification, cancellationToken);
                _logger.LogInformation("Queued incident web push (subscriptions={Count}).", pushCovered);
                return true;
            }
            return await SuppressAsync(notification, SuppressionReason.EmailDisabled, now, cancellationToken);
        }

        var recipients = await _store.GetAlertRecipientEmailsAsync(notification.HouseholdId, cancellationToken);
        if (recipients.Count == 0)
        {
            if (pushCovered > 0)
            {
                notification.Status = IncidentNotificationStatus.Sent;
                notification.SentAt = now;
                await _store.SaveNotificationAsync(notification, cancellationToken);
                return true;
            }
            return await SuppressAsync(notification, SuppressionReason.NoRecipient, now, cancellationToken);
        }

        // 6. Send ONE summary email. Transient failure -> backoff + stay Pending.
        // Push enqueue above is idempotent, so an email retry never re-pushes.
        try
        {
            // Owner first, then opted-in caregivers. A caregiver delivery
            // failure does not block the owner alert; retry only if all fail.
            var sentAny = false;
            EmailSendException? lastFailure = null;
            foreach (var recipient in recipients)
            {
                try
                {
                    await _email.SendIncidentNotificationAsync(recipient, subject, body, cancellationToken);
                    sentAny = true;
                }
                catch (EmailSendException ex) { lastFailure = ex; }
            }
            if (!sentAny && lastFailure is not null) throw lastFailure;
        }
        catch (EmailSendException)
        {
            notification.AttemptCount++;
            if (notification.AttemptCount >= NotificationService.MaxSendAttempts)
            {
                notification.Status = IncidentNotificationStatus.Failed;
                await _store.SaveNotificationAsync(notification, cancellationToken);
                _logger.LogWarning(
                    "Incident notification gave up after {Attempts} transient failures.", notification.AttemptCount);
                return true;
            }
            // Exponential backoff, capped. Stays Pending for the next run.
            var delaySeconds = Math.Min(300, (int)Math.Pow(2, notification.AttemptCount) * 5);
            notification.NextAttemptAt = now.AddSeconds(delaySeconds);
            await _store.SaveNotificationAsync(notification, cancellationToken);
            _logger.LogWarning(
                "Incident email transient failure (attempt {Attempt}); will retry.", notification.AttemptCount);
            return false; // not a terminal change
        }

        notification.Status = IncidentNotificationStatus.Sent;
        notification.SentAt = now;
        await _store.SaveNotificationAsync(notification, cancellationToken);
        // Safe log: count only, no device ids/names, recipient, or payload.
        _logger.LogInformation("Sent incident summary email (events={Count}).", kept.Count);
        return true;
    }

    private async Task<bool> SuppressAsync(
        IncidentNotification notification, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        notification.Status = IncidentNotificationStatus.Suppressed;
        notification.SuppressedReason = reason;
        notification.SentAt = null;
        await _store.SaveNotificationAsync(notification, cancellationToken);
        _logger.LogInformation("Incident notification suppressed (reason={Reason}).", reason);
        return true;
    }
}

/// <summary>Options for the dispatcher (the dashboard link base, from config).</summary>
public sealed class NotificationDispatcherOptions
{
    /// <summary>Public dashboard URL included in the email. From APP_BASE_URL.</summary>
    public string? DashboardUrl { get; set; }
}
