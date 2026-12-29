using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Accounts;

namespace Watchdog.Infrastructure.Accounts;

/// <summary>
/// Options for the Amazon SES (SESv2) email sender. Values come from config/env
/// only: EMAIL_FROM_ADDRESS (a verified SES identity), EMAIL_FROM_NAME, and the
/// AWS region + credentials (standard AWS_* env vars, resolved by the SDK). No
/// values are hardcoded.
/// </summary>
public sealed class SesEmailOptions
{
    public string? FromAddress { get; set; }
    public string? FromName { get; set; }

    /// <summary>Throws if a required value is missing, without printing any value.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(FromAddress))
        {
            throw new InvalidOperationException(
                "EMAIL_FROM_ADDRESS is required when EMAIL_PROVIDER=ses (must be a verified SES identity).");
        }
    }
}

/// <summary>
/// <see cref="IEmailSender"/> backed by Amazon SES v2 (<c>SendEmail</c>). The AWS
/// region and credentials are resolved by the SDK from the standard environment
/// (AWS_REGION, AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY); this class never reads
/// or logs them. On send it logs ONLY the SES message id — never the magic-link
/// URL, the token, or the recipient address.
/// </summary>
public sealed class SesEmailSender : IEmailSender
{
    private readonly IAmazonSimpleEmailServiceV2 _ses;
    private readonly SesEmailOptions _options;
    private readonly ILogger<SesEmailSender> _logger;

    public SesEmailSender(
        IAmazonSimpleEmailServiceV2 ses, SesEmailOptions options, ILogger<SesEmailSender> logger)
    {
        _ses = ses;
        _options = options;
        _options.Validate();
        _logger = logger;
    }

    public async Task SendMagicLinkAsync(
        string toEmail, string magicLinkUrl, string signInCode,
        CancellationToken cancellationToken = default)
    {
        var from = string.IsNullOrWhiteSpace(_options.FromName)
            ? _options.FromAddress!
            : $"{_options.FromName} <{_options.FromAddress}>";

        var request = new SendEmailRequest
        {
            FromEmailAddress = from,
            Destination = new Destination { ToAddresses = new List<string> { toEmail } },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = "Your Watchdog sign-in code and link" },
                    Body = new Body
                    {
                        Text = new Content
                        {
                            Data =
                                "Your Watchdog sign-in code is:\n\n" + signInCode +
                                "\n\nEnter it in Watchdog (use the code if you opened the " +
                                "installed app, since links open your browser instead). " +
                                "Or use this link to sign in:\n\n" + magicLinkUrl +
                                "\n\nThe code and link expire in 15 minutes and can each " +
                                "be used once; using one cancels the other." +
                                "\n\nIf you didn't request this, you can ignore this email.\n\n" +
                                "Watchdog is an independent project and is not endorsed by Ring.",
                        },
                    },
                },
            },
        };

        try
        {
            var response = await _ses.SendEmailAsync(request, cancellationToken);
            // Log the message id ONLY. Never the URL, token, or recipient.
            _logger.LogInformation("Sent magic-link email (SES message id {MessageId}).", response.MessageId);
        }
        catch (AmazonSimpleEmailServiceV2Exception ex)
        {
            // Map the provider error without leaking the recipient or link.
            _logger.LogError(ex, "SES SendEmail failed (status {Status}).", ex.StatusCode);
            throw new EmailSendException("Failed to send the sign-in email via SES.", ex);
        }
    }

    public Task SendIncidentNotificationAsync(
        string toEmail, string subject, string bodyText, CancellationToken cancellationToken = default) =>
        SendTextAsync(toEmail, subject, bodyText, "incident", cancellationToken);

    public Task SendAccountDeletionCodeAsync(
        string toEmail, string code, CancellationToken cancellationToken = default) =>
        SendTextAsync(
            toEmail,
            "Your Watchdog account deletion code",
            "Your Watchdog account deletion code is:\n\n" + code +
            "\n\nEntering this code in Watchdog permanently deletes your " +
            "Watchdog account and household data, including devices, alerts, " +
            "health history, and Incident Vault reports and media. This " +
            "cannot be undone.\n\nThe code expires in 15 minutes. If you " +
            "didn't request account deletion, ignore this email and nothing " +
            "will be deleted.\n\nWatchdog is an independent project and is " +
            "not endorsed by Ring.",
            "account-deletion",
            cancellationToken);

    public Task SendCaregiverInviteAsync(
        string toEmail, string inviteUrl, string inviterEmail, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) =>
        SendTextAsync(
            toEmail,
            "You are invited to view a Watchdog home",
            inviterEmail + " invited you to view their Watchdog home as a family member or caregiver.\n\n" +
            "Open this invite link and sign in with this email address:\n\n" + inviteUrl +
            "\n\nAccess is view only, limited to what the owner chose to share. You do not need a Ring account. " +
            "The owner can change or revoke access at any time.\n\n" +
            "This invite works once, only for this email address, and expires " +
            expiresAt.UtcDateTime.ToString("MMMM d, yyyy") + ".\n\n" +
            "If you were not expecting this invite, ignore this email and nothing will be shared.\n\n" +
            "Watchdog is an independent project and is not endorsed by Ring.",
            "caregiver-invite",
            cancellationToken);

    private async Task SendTextAsync(
        string toEmail, string subject, string bodyText, string kind,
        CancellationToken cancellationToken)
    {
        var from = string.IsNullOrWhiteSpace(_options.FromName)
            ? _options.FromAddress!
            : $"{_options.FromName} <{_options.FromAddress}>";

        var request = new SendEmailRequest
        {
            FromEmailAddress = from,
            Destination = new Destination { ToAddresses = new List<string> { toEmail } },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = subject },
                    Body = new Body { Text = new Content { Data = bodyText } },
                },
            },
        };

        try
        {
            var response = await _ses.SendEmailAsync(request, cancellationToken);
            _logger.LogInformation(
                "Sent {Kind} email (SES message id {MessageId}).", kind, response.MessageId);
        }
        catch (AmazonSimpleEmailServiceV2Exception ex)
        {
            _logger.LogError(ex, "SES SendEmail failed (status {Status}).", ex.StatusCode);
            throw new EmailSendException($"Failed to send the {kind} email via SES.", ex);
        }
    }
}
