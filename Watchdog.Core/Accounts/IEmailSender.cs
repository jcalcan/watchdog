namespace Watchdog.Core.Accounts;

/// <summary>
/// Sends outbound email. The magic-link flow depends on this to deliver sign-in
/// links. Production must bind a real provider; local/dev binds a fake/log
/// sender. The app fails fast at startup if no sender is configured in a
/// non-development environment (see composition root), so a misconfigured deploy
/// never silently drops sign-in emails.
/// </summary>
public interface IEmailSender
{
    /// <summary>
    /// Sends the sign-in email to <paramref name="toEmail"/> carrying BOTH the
    /// magic link and the 6-digit <paramref name="signInCode"/> (for signing in
    /// inside the installed PWA, where links open the system browser).
    /// </summary>
    Task SendMagicLinkAsync(
        string toEmail, string magicLinkUrl, string signInCode,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a single incident-summary email. <paramref name="subject"/> and
    /// <paramref name="bodyText"/> are composed by the caller from SAFE fields
    /// only (device names, event labels, times, dashboard link) — never Ring ids,
    /// payloads, tokens, or secrets. Throws <see cref="EmailSendException"/> on a
    /// provider failure so the caller can retry transient errors.
    /// </summary>
    Task SendIncidentNotificationAsync(
        string toEmail, string subject, string bodyText, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the 6-digit account-deletion confirmation code. The email must
    /// make clear that entering the code permanently deletes the Watchdog
    /// account and household data, and that ignoring it changes nothing.
    /// </summary>
    Task SendAccountDeletionCodeAsync(
        string toEmail, string code, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a caregiver invite email with the one-time invite link, inviter,
    /// expiry, and view-only explanation. Throws <see cref="EmailSendException"/>
    /// on provider failure; caller keeps invite and shows link as backup.
    /// </summary>
    Task SendCaregiverInviteAsync(
        string toEmail, string inviteUrl, string inviterEmail, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Raised when an email provider call fails. Carries no recipient, link, or
/// message body. Lives in Core so services can catch it without depending on the
/// Infrastructure adapter.
/// </summary>
public sealed class EmailSendException : Exception
{
    public EmailSendException(string message, Exception? inner = null) : base(message, inner) { }
}
