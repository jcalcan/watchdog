using Microsoft.Extensions.Logging;
using Watchdog.Core.Accounts;

namespace Watchdog.Infrastructure.Accounts;

/// <summary>
/// Development/local <see cref="IEmailSender"/> that logs the magic link instead
/// of sending email. It never leaves the machine, so it is safe for local use
/// and tests. Production MUST NOT use this — the composition root fails startup
/// when no real sender is configured outside Development.
/// </summary>
public sealed class LogEmailSender : IEmailSender
{
    private readonly ILogger<LogEmailSender> _logger;
    public LogEmailSender(ILogger<LogEmailSender> logger) => _logger = logger;

    public Task SendMagicLinkAsync(
        string toEmail, string magicLinkUrl, string signInCode,
        CancellationToken cancellationToken = default)
    {
        // Local only: print the link and code so a developer can sign in. In
        // production a real provider is required (see AddIdentity / composition root).
        _logger.LogInformation(
            "[DEV magic link] to={Email} url={Url} code={Code}", toEmail, magicLinkUrl, signInCode);
        return Task.CompletedTask;
    }

    public Task SendIncidentNotificationAsync(
        string toEmail, string subject, string bodyText, CancellationToken cancellationToken = default)
    {
        // Local only: log that an incident email would be sent (subject only).
        _logger.LogInformation("[DEV incident email] to={Email} subject={Subject}", toEmail, subject);
        return Task.CompletedTask;
    }

    public Task SendCaregiverInviteAsync(
        string toEmail, string inviteUrl, string inviterEmail, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "[DEV caregiver invite] to={Email} from={Inviter} url={Url} expires={ExpiresAt}",
            toEmail, inviterEmail, inviteUrl, expiresAt);
        return Task.CompletedTask;
    }

    public Task SendAccountDeletionCodeAsync(
        string toEmail, string code, CancellationToken cancellationToken = default)
    {
        // Local only, same posture as the dev magic link above.
        _logger.LogInformation("[DEV deletion code] to={Email} code={Code}", toEmail, code);
        return Task.CompletedTask;
    }
}
