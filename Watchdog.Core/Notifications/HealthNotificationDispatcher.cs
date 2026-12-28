using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>
/// Sends one email per health transition and, when configured, repeat reminders
/// while a condition persists. Runs OUTSIDE the request on a timer; a test calls
/// <see cref="RunOnceAsync"/> deterministically.
///
/// Idempotency: one <see cref="HealthNotification"/> per transition (UNIQUE
/// dedupe key), so duplicate webhooks, repeated polling, and dispatcher retries
/// never double-send. Respects email-off, quiet hours, and per-device mute;
/// suppressed rows record a safe reason category. Transient email failures retry
/// with capped backoff up to <see cref="NotificationService.MaxSendAttempts"/>.
/// </summary>
public sealed class HealthNotificationDispatcher
{
    private readonly INotificationStore _store;
    private readonly IEmailSender _email;
    private readonly IClock _clock;
    private readonly ILogger<HealthNotificationDispatcher> _logger;
    private readonly string _dashboardUrl;
    private readonly PushDeliveryDispatcher? _push;

    public HealthNotificationDispatcher(
        INotificationStore store,
        IEmailSender email,
        IClock clock,
        NotificationDispatcherOptions options,
        ILogger<HealthNotificationDispatcher> logger,
        PushDeliveryDispatcher? push = null)
    {
        _store = store;
        _email = email;
        _clock = clock;
        _logger = logger;
        _push = push;
        _dashboardUrl = string.IsNullOrWhiteSpace(options.DashboardUrl) ? "/" : options.DashboardUrl!;
    }

    public async Task<int> RunOnceAsync(int batchSize = 50, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        // 1. Top up due reminders for every household that still has an active
        //    condition (interval is a household preference).
        foreach (var householdId in await _store.GetHouseholdsWithActiveConditionsAsync(cancellationToken))
        {
            await EnqueueRemindersForHouseholdAsync(householdId, now, cancellationToken);
        }

        // 2. Send pending health notifications.
        var due = await _store.GetDueHealthNotificationsAsync(now, batchSize, cancellationToken);
        var changed = 0;
        foreach (var n in due)
        {
            if (await ProcessOneAsync(n, now, cancellationToken))
            {
                changed++;
            }
        }
        return changed;
    }

    /// <summary>
    /// Enqueues reminder notifications for a household's still-active conditions
    /// whose last notification is older than the reminder interval. Called by the
    /// hosted service per household (and by tests directly). Idempotent via the
    /// dedupe key bucketed to the reminder cadence.
    /// </summary>
    public async Task<int> EnqueueRemindersForHouseholdAsync(
        Guid householdId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var pref = await _store.GetPreferenceAsync(householdId, cancellationToken)
            ?? NotificationService.DefaultPreference(householdId);
        if (pref.ReminderIntervalMinutes is not { } minutes || minutes <= 0)
        {
            return 0;
        }
        var interval = TimeSpan.FromMinutes(minutes);
        var active = await _store.GetActiveConditionsAsync(householdId, cancellationToken);
        var enqueued = 0;
        foreach (var cond in active)
        {
            var anchor = cond.LastNotifiedAt ?? cond.Since;
            if (now - anchor < interval)
            {
                continue;
            }
            // Bucket the reminder instant to the interval so one reminder is created
            // per window even if the dispatcher runs several times inside it.
            var bucket = anchor + interval;
            var created = await _store.TryEnqueueHealthNotificationAsync(new HealthNotification
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                DeviceId = cond.DeviceId,
                Kind = cond.Kind,
                Transition = HealthTransition.Reminder,
                DedupeKey = HealthGuardian.DedupeKey(cond.DeviceId, cond.Kind, HealthTransition.Reminder, bucket),
                OccurredAt = now,
                Status = HealthNotificationStatus.Pending,
                CreatedAt = now,
            }, cancellationToken);
            if (created)
            {
                cond.LastNotifiedAt = now;
                await _store.UpsertConditionAsync(cond, cancellationToken);
                enqueued++;
            }
        }
        return enqueued;
    }

    private async Task<bool> ProcessOneAsync(
        HealthNotification notification, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var pref = await _store.GetPreferenceAsync(notification.HouseholdId, cancellationToken)
            ?? NotificationService.DefaultPreference(notification.HouseholdId);

        // Respect the per-kind master switch (offline/battery/signal) for the
        // entering/reminder transitions; recovery notices follow the same switch.
        if (!KindEnabled(pref, notification.Kind))
        {
            return await SuppressAsync(notification, "alert_disabled", cancellationToken);
        }

        // Quiet hours evaluated at the transition time.
        if (NotificationService.IsInQuietHours(pref, notification.OccurredAt))
        {
            return await SuppressAsync(notification, SuppressionReason.QuietHours, cancellationToken);
        }

        // Snooze at transition time OR dispatch time: muting before delivery
        // (or before a retry) suppresses; resume never retro-sends.
        var snoozes = (await _store.GetSnoozesActiveAtAsync(
                notification.HouseholdId, notification.OccurredAt, cancellationToken))
            .Concat(await _store.GetSnoozesActiveAtAsync(
                notification.HouseholdId, now, cancellationToken)).ToList();
        if (snoozes.Any(x => x.DeviceId is null))
        {
            return await SuppressAsync(notification, SuppressionReason.SnoozedAll, cancellationToken);
        }
        if (snoozes.Any(x => x.DeviceId == notification.DeviceId))
        {
            return await SuppressAsync(notification, SuppressionReason.DeviceSnoozed, cancellationToken);
        }

        // Per-device mute.
        var muted = await _store.GetMutedDeviceIdsAsync(notification.HouseholdId, cancellationToken);
        if (muted.Contains(notification.DeviceId))
        {
            return await SuppressAsync(notification, SuppressionReason.DeviceMuted, cancellationToken);
        }

        var deviceName = await _store.GetDeviceNameAsync(notification.DeviceId, cancellationToken) ?? "A device";
        // "Back online after 2 hours 14 minutes offline" when the offline
        // start was captured at enqueue; plain label for older rows.
        var offlineDuration = notification.Transition == HealthTransition.Recovered
            && notification.ConditionSince is { } since && notification.OccurredAt >= since
            ? notification.OccurredAt - since
            : (TimeSpan?)null;
        var label = HealthGuardian.Label(notification.Transition, deviceName, offlineDuration);

        // Push channel first (idempotent enqueue); email remains fallback.
        var pushCovered = 0;
        if (pref.PushAlertsEnabled && _push is not null)
        {
            pushCovered = await _push.EnqueueForHouseholdAsync(
                notification.HouseholdId,
                $"health:{notification.DedupeKey}",
                new PushMessage($"Watchdog health: {label}", label, _dashboardUrl,
                    $"health:{notification.DedupeKey}"),
                cancellationToken);
        }

        if (!pref.EmailAlertsEnabled)
        {
            if (pushCovered > 0)
            {
                notification.Status = HealthNotificationStatus.Sent;
                notification.SentAt = now;
                await _store.SaveHealthNotificationAsync(notification, cancellationToken);
                return true;
            }
            return await SuppressAsync(notification, SuppressionReason.EmailDisabled, cancellationToken);
        }

        var recipients = await _store.GetAlertRecipientEmailsAsync(notification.HouseholdId, cancellationToken);
        if (recipients.Count == 0)
        {
            if (pushCovered > 0)
            {
                notification.Status = HealthNotificationStatus.Sent;
                notification.SentAt = now;
                await _store.SaveHealthNotificationAsync(notification, cancellationToken);
                return true;
            }
            return await SuppressAsync(notification, SuppressionReason.NoRecipient, cancellationToken);
        }

        var subject = $"Watchdog health: {label}";
        var durationDetail = offlineDuration is { } d && notification.ConditionSince is { } offlineSince
            ? $"Offline since: {offlineSince:yyyy-MM-dd HH:mm} UTC\n" +
              $"Back online: {notification.OccurredAt:yyyy-MM-dd HH:mm} UTC\n" +
              $"Offline for: {HealthGuardian.FormatDuration(d)}\n\n"
            : string.Empty;
        var body =
            $"{label}.\n\n" +
            durationDetail +
            $"When: {notification.OccurredAt:yyyy-MM-dd HH:mm} UTC\n\n" +
            $"View device health in your dashboard: {_dashboardUrl}\n\n" +
            "You can change health alert settings (offline, low battery, poor signal, " +
            "reminders, quiet hours, muted devices) from your Watchdog dashboard.\n\n" +
            "Watchdog is an independent project and is not endorsed by Ring.";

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
                notification.Status = HealthNotificationStatus.Failed;
                await _store.SaveHealthNotificationAsync(notification, cancellationToken);
                _logger.LogWarning(
                    "Health notification gave up after {Attempts} transient failures.", notification.AttemptCount);
                return true;
            }
            var delaySeconds = Math.Min(300, (int)Math.Pow(2, notification.AttemptCount) * 5);
            notification.NextAttemptAt = now.AddSeconds(delaySeconds);
            await _store.SaveHealthNotificationAsync(notification, cancellationToken);
            _logger.LogWarning(
                "Health email transient failure (attempt {Attempt}); will retry.", notification.AttemptCount);
            return false;
        }

        notification.Status = HealthNotificationStatus.Sent;
        notification.SentAt = now;
        await _store.SaveHealthNotificationAsync(notification, cancellationToken);
        _logger.LogInformation(
            "Sent health notification (kind={Kind}, transition={Transition}).",
            notification.Kind, notification.Transition);
        return true;
    }

    private async Task<bool> SuppressAsync(
        HealthNotification notification, string reason, CancellationToken cancellationToken)
    {
        notification.Status = HealthNotificationStatus.Suppressed;
        notification.SuppressedReason = reason;
        notification.SentAt = null;
        await _store.SaveHealthNotificationAsync(notification, cancellationToken);
        _logger.LogInformation("Health notification suppressed (reason={Reason}).", reason);
        return true;
    }

    private static bool KindEnabled(NotificationPreference pref, HealthConditionKind kind) => kind switch
    {
        HealthConditionKind.Offline => pref.DeviceOfflineAlertsEnabled,
        HealthConditionKind.LowBattery => pref.LowBatteryThreshold is not null,
        HealthConditionKind.PoorSignal => pref.PoorSignalAlertsEnabled,
        _ => true,
    };
}
