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

    public Task SendMagicLinkAsync(string toEmail, string magicLinkUrl, CancellationToken cancellationToken = default)
    {
        // Local only: print the link so a developer can click it. In production a
        // real provider is required (see AddIdentity / composition root).
        _logger.LogInformation("[DEV magic link] to={Email} url={Url}", toEmail, magicLinkUrl);
        return Task.CompletedTask;
    }
}
