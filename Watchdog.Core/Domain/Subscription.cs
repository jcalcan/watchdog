namespace Watchdog.Core.Domain;

/// <summary>
/// Ring billed subscription state for a household. Launch pricing is
/// $0.99 per device monthly with sensors as free add ons, while this record
/// stores the subscription state Ring reports for the household.
/// </summary>
public class Subscription
{
    public Guid Id { get; set; }

    public Guid HouseholdId { get; set; }

    /// <summary>Plan identifier (e.g. core, family, property).</summary>
    public string Plan { get; set; } = string.Empty;

    /// <summary>Status (e.g. active, past_due, canceled).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Price in cents to avoid floating-point money errors.</summary>
    public int PriceCents { get; set; }

    public DateTimeOffset? CurrentPeriodEnd { get; set; }

    /// <summary>Legacy flag retained for schema compatibility, no founding price is offered.</summary>
    public bool FoundingOffer { get; set; }

    // --- Verified subscription_activated fields (notifications/subscription_activated.md) ---
    /// <summary>Directed subscription id (payload data.attributes.source_id).</summary>
    public string? SourceId { get; set; }
    /// <summary>"paid" or "trial" (payload sub_type).</summary>
    public string? SubType { get; set; }
    /// <summary>Plan UUID; present for paid, null for trials (payload plan_id).</summary>
    public string? PlanId { get; set; }
    /// <summary>Billing-cycle / trial end (payload expires_at).</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
}
