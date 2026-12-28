namespace Watchdog.Core.Domain;

/// <summary>
/// A single-use email magic-link token. The raw token is emailed to the user and
/// never stored; only its SHA-256 hash is persisted, so a database leak does not
/// hand an attacker usable links. Expires 15 minutes after issue and can be
/// consumed exactly once.
/// </summary>
public class MagicLinkToken
{
    public Guid Id { get; set; }

    /// <summary>Normalized email the link was issued for.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// Lowercase hex SHA-256 of the raw token. UNIQUE. The raw token is never
    /// stored; verification hashes the presented token and looks it up here.
    /// </summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when the token is redeemed. A non-null value means single-use spent.</summary>
    public DateTimeOffset? ConsumedAt { get; set; }

    /// <summary>
    /// Optional local return path to send the browser to after a successful
    /// verify (e.g. "/ring/link?nonce=…&amp;time=…"). Bound to the token at
    /// request time so the pending Ring Account Link nonce survives opening the
    /// email in another tab or on another device, where URL/browser state is
    /// lost. Server-validated to a safe relative path; never an absolute URL.
    /// Null means redirect to the default dashboard path.
    /// </summary>
    public string? ReturnPath { get; set; }

    /// <summary>
    /// Lowercase hex SHA-256 of the 6-digit sign-in code bound to this token
    /// (salted with the token id and email), or null for rows issued before
    /// codes existed. The code lets a user sign in inside the installed PWA,
    /// where a magic link would open the system browser instead and the
    /// session would not transfer. Same 15-minute expiry and single use as
    /// the link: redeeming either consumes the row.
    /// </summary>
    public string? CodeHash { get; set; }

    /// <summary>
    /// Failed code-verification attempts against this token. Once this reaches
    /// the service limit the code is dead (the high-entropy link still works).
    /// </summary>
    public int CodeAttempts { get; set; }

    /// <summary>
    /// Beta invite bound to this sign-in request, when invite-only mode is on
    /// and the email has no account yet. The invite is spent only when this
    /// token completes a first sign-in; requesting a link never burns it.
    /// </summary>
    public Guid? BetaInviteId { get; set; }

    /// <summary>Caregiver invite bound to this sign-in request, spent at sign-in completion.</summary>
    public Guid? CaregiverInviteId { get; set; }
}
