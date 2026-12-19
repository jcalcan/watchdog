namespace Watchdog.Core.Domain;

/// <summary>
/// A subscription modeled per Ring account / household (never per camera).
/// Price and period fields are explicit so MRR reporting can change when Ring
/// confirms how annual plans and revenue share count.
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

    /// <summary>True when the founding-offer price applies.</summary>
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
