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
        PushDelivery delivery, DateTimeOffset now, CancellationToken cancellationToken)
    {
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
