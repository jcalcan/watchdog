using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>
/// Enqueues and sends Web Push deliveries. Enqueue is idempotent per
/// (source dedupe key, subscription); sending prunes expired subscriptions
/// (404/410) and retries transient failures with capped backoff, at most
/// <see cref="NotificationService.MaxSendAttempts"/> attempts. When VAPID is
/// unconfigured, enqueue is a no-op and email remains the fallback channel.
/// </summary>
public sealed class PushDeliveryDispatcher
{
    private readonly INotificationStore _store;
    private readonly IPushSender _sender;
    private readonly IClock _clock;
    private readonly ILogger<PushDeliveryDispatcher> _logger;

    public PushDeliveryDispatcher(
        INotificationStore store, IPushSender sender, IClock clock,
        ILogger<PushDeliveryDispatcher> logger)
    {
        _store = store;
        _sender = sender;
        _clock = clock;
        _logger = logger;
    }

    public bool IsConfigured => _sender.IsConfigured;

    /// <summary>
    /// Creates one pending delivery per household subscription for this source.
    /// Returns how many subscriptions are covered (created + already existing),
    /// so callers can tell "push will go out" from "no push recipient".
    /// </summary>
    public async Task<int> EnqueueForHouseholdAsync(
        Guid householdId, string dedupeKey, PushMessage message,
        CancellationToken cancellationToken = default)
    {
        if (!_sender.IsConfigured)
        {
            return 0;
        }
        var subscriptions = await _store.GetPushSubscriptionsAsync(householdId, cancellationToken);
        var now = _clock.UtcNow;
        foreach (var sub in subscriptions)
        {
            await _store.TryCreatePushDeliveryAsync(new PushDelivery
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                SubscriptionId = sub.Id,
                DedupeKey = dedupeKey,
                Title = message.Title,
                Body = message.Body,
                Url = message.Url,
                Status = PushDeliveryStatus.Pending,
                CreatedAt = now,
            }, cancellationToken);
        }
        return subscriptions.Count;
    }

    /// <summary>Outcome counts for one onboarding test push.</summary>
    public sealed record TestPushResult(
        bool Configured, bool RateLimited, int Subscriptions,
        int Sent, int Failed, int Pruned, int Pending);

    /// <summary>
    /// Sends one onboarding test push to every household subscription right now
    /// and reports honest per-subscription outcomes. Rate limited to one test
    /// per household per minute so the button cannot spam devices. Transient
    /// failures stay pending and retry through the normal dispatcher.
    /// </summary>
    public async Task<TestPushResult> SendTestAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        if (!_sender.IsConfigured)
        {
            return new TestPushResult(false, false, 0, 0, 0, 0, 0);
        }
        var now = _clock.UtcNow;
        var latest = await _store.GetLatestPushDeliveryAsync(householdId, "test:", cancellationToken);
        if (latest is not null && now - latest.CreatedAt < TimeSpan.FromMinutes(1))
        {
            return new TestPushResult(true, true, 0, 0, 0, 0, 0);
        }
        var subscriptions = await _store.GetPushSubscriptionsAsync(householdId, cancellationToken);
        var dedupeKey = $"test:{Guid.NewGuid():N}";
        int sent = 0, failed = 0, pruned = 0, pending = 0;
        foreach (var sub in subscriptions)
        {
            var delivery = new PushDelivery
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                SubscriptionId = sub.Id,
                Subscription = sub,
                DedupeKey = dedupeKey,
                Title = "Watchdog test alert",
                Body = "Phone alerts are working. Real incidents will arrive like this, one per incident.",
                Url = "/",
                Status = PushDeliveryStatus.Pending,
                CreatedAt = now,
            };
            if (!await _store.TryCreatePushDeliveryAsync(delivery, cancellationToken))
            {
                continue;
            }
            await ProcessOneAsync(delivery, now, cancellationToken, bypassSnooze: true);
            switch (delivery.Status)
            {
                case PushDeliveryStatus.Sent: sent++; break;
                case PushDeliveryStatus.Failed: failed++; break;
                case PushDeliveryStatus.Pruned: pruned++; break;
                default: pending++; break;
            }
        }
        return new TestPushResult(true, false, subscriptions.Count, sent, failed, pruned, pending);
    }

    public async Task<int> RunOnceAsync(int batchSize = 50, CancellationToken cancellationToken = default)
    {
        if (!_sender.IsConfigured)
        {
            return 0;
        }
        var now = _clock.UtcNow;
        var due = await _store.GetDuePushDeliveriesAsync(now, batchSize, cancellationToken);
        var changed = 0;
        foreach (var delivery in due)
        {
            if (await ProcessOneAsync(delivery, now, cancellationToken))
            {
                changed++;
            }
        }
        return changed;
    }

    private async Task<bool> ProcessOneAsync(
        PushDelivery delivery, DateTimeOffset now, CancellationToken cancellationToken,
        bool bypassSnooze = false)
    {
        // Send-time silence check: a push queued before the user muted (or a
        // retry due while muted) must not land. Terminal suppression, so
        // resuming never retro-sends it. Explicit test pushes bypass.
        if (!bypassSnooze)
        {
            var snoozes = await _store.GetSnoozesActiveAtAsync(
                delivery.HouseholdId, now, cancellationToken);
            _logger.LogInformation(
                "Web push snooze check (activeSnoozes={Count}, silenceAll={SilenceAll}, endsAt={EndsAt:o}).",
                snoozes.Count, snoozes.Any(x => x.DeviceId is null),
                snoozes.Where(x => x.DeviceId is null).Select(x => (DateTimeOffset?)x.EndsAt).Max());
            if (snoozes.Any(x => x.DeviceId is null))
            {
                delivery.Status = PushDeliveryStatus.Suppressed;
                delivery.NextAttemptAt = null;
                await _store.SavePushDeliveryAsync(delivery, cancellationToken);
                _logger.LogInformation("Web push suppressed (reason=snoozed_all).");
                return true;
            }
        }
        if (delivery.Subscription is null)
        {
            delivery.Status = PushDeliveryStatus.Pruned;
            await _store.SavePushDeliveryAsync(delivery, cancellationToken);
            return true;
        }

        var outcome = await _sender.SendAsync(
            delivery.Subscription,
            new PushMessage(delivery.Title, delivery.Body, delivery.Url, delivery.DedupeKey),
            cancellationToken);

        switch (outcome)
        {
            case PushSendOutcome.Sent:
                delivery.Status = PushDeliveryStatus.Sent;
                delivery.SentAt = now;
                await _store.SavePushDeliveryAsync(delivery, cancellationToken);
                _logger.LogInformation("Sent web push delivery.");
                return true;
            case PushSendOutcome.Expired:
                delivery.Status = PushDeliveryStatus.Pruned;
                await _store.SavePushDeliveryAsync(delivery, cancellationToken);
                await _store.DeletePushSubscriptionByIdAsync(delivery.Subscription.Id, cancellationToken);
                _logger.LogInformation("Pruned expired web push subscription.");
                return true;
            case PushSendOutcome.PermanentFailure:
                delivery.Status = PushDeliveryStatus.Failed;
                await _store.SavePushDeliveryAsync(delivery, cancellationToken);
                _logger.LogWarning("Web push permanent failure; not retrying.");
                return true;
            default: // TransientFailure
                delivery.AttemptCount++;
                if (delivery.AttemptCount >= NotificationService.MaxSendAttempts)
                {
                    delivery.Status = PushDeliveryStatus.Failed;
                    await _store.SavePushDeliveryAsync(delivery, cancellationToken);
                    _logger.LogWarning(
                        "Web push gave up after {Attempts} transient failures.", delivery.AttemptCount);
                    return true;
                }
                var delaySeconds = Math.Min(300, (int)Math.Pow(2, delivery.AttemptCount) * 5);
                delivery.NextAttemptAt = now.AddSeconds(delaySeconds);
                await _store.SavePushDeliveryAsync(delivery, cancellationToken);
                _logger.LogWarning(
                    "Web push transient failure (attempt {Attempt}); will retry.", delivery.AttemptCount);
                return false;
        }
    }
}
