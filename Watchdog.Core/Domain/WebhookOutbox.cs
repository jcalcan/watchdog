namespace Watchdog.Core.Domain;

/// <summary>
/// Transactional-outbox row for a received webhook. It is inserted in the SAME
/// database transaction as the <see cref="WebhookEvent"/>, so either both commit
/// or neither does. The HTTP handler returns 200 as soon as that transaction
/// commits; a background processor then applies the side effects (alert / health
/// sample / device-state update) and stamps <see cref="ProcessedAt"/>.
///
/// Why this exists: Ring requires a 200 within 5 seconds and retries on timeout
/// (notifications.md). Doing side effects inside the request risks the timeout
/// and duplicate work. The outbox makes the write atomic and the side effects
/// crash-recoverable — if the process dies after commit but before processing,
/// the row is still <see cref="Pending"/> and gets picked up on restart.
///
/// The UNIQUE index on <see cref="WebhookEventId"/> means a duplicate delivery
/// (which fails the webhook_events unique insert) never enqueues a second row.
/// </summary>
public class WebhookOutbox
{
    public Guid Id { get; set; }

    /// <summary>The event whose side effects this row drives. UNIQUE (one per event).</summary>
    public Guid WebhookEventId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Null until the side effects have been applied exactly once.</summary>
    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Processing attempts, for observability and backoff.</summary>
    public int Attempts { get; set; }

    /// <summary>True when side effects still need to run.</summary>
    public bool Pending => ProcessedAt is null;

    // Navigation
    public WebhookEvent? WebhookEvent { get; set; }
}
