namespace Watchdog.Core.Domain;

public enum PushDeliveryStatus
{
    Pending = 0,
    Sent = 1,
    Failed = 2,
    /// <summary>Subscription expired/gone (404/410) and was pruned.</summary>
    Pruned = 3,
    /// <summary>Silenced at send time; terminal, never retro-sent on resume.</summary>
    Suppressed = 4,
}

/// <summary>
/// One push delivery per (source notification, subscription). UNIQUE
/// (dedupe_key, subscription_id) makes enqueue idempotent under dispatcher
/// retries; per-subscription rows let transient failures retry without
/// re-sending to subscriptions that already succeeded.
/// </summary>
public class PushDelivery
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>Null after the subscription is pruned (FK SetNull).</summary>
    public Guid? SubscriptionId { get; set; }
    /// <summary>Source key, e.g. "incident:{groupId}" or "health:{dedupeKey}".</summary>
    public string DedupeKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Url { get; set; } = "/";
    public PushDeliveryStatus Status { get; set; } = PushDeliveryStatus.Pending;
    public int AttemptCount { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Household? Household { get; set; }
    public PushSubscription? Subscription { get; set; }
}
