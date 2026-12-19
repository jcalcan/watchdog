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
    /// <summary>Sends the magic-link sign-in email to <paramref name="toEmail"/>.</summary>
    Task SendMagicLinkAsync(string toEmail, string magicLinkUrl, CancellationToken cancellationToken = default);
}
