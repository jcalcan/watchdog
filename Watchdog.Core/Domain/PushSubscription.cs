namespace Watchdog.Core.Domain;

/// <summary>
/// One browser Web Push subscription (one installed PWA / browser profile).
/// Endpoint is UNIQUE: re-subscribing the same browser upserts. Keys are the
/// subscription's public encryption keys from the browser, never Ring data.
/// </summary>
public class PushSubscription
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Household? Household { get; set; }
    public User? User { get; set; }
}
