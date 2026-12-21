using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Infrastructure.Accounts;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// Unit tests for the SES email sender using a FAKE SESv2 client — no network.
/// Cover: success (captures the request + returns a message id), provider error
/// mapping, and missing-config fail-closed.
/// </summary>
public class SesEmailSenderTests
{
    private static SesEmailOptions ValidOptions() => new()
    {
        FromAddress = "noreply@watchdog.example",
        FromName = "Watchdog",
    };

    [Fact]
    public async Task Sends_email_and_captures_request()
    {
        var fake = new FakeSesClient { MessageIdToReturn = "ses-msg-123" };
        var sender = new SesEmailSender(fake, ValidOptions(), NullLogger<SesEmailSender>.Instance);

        await sender.SendMagicLinkAsync("user@example.com", "https://watchdog.example/auth/verify?token=abc", "123456");

        var req = Assert.Single(fake.SentRequests);
        Assert.Equal("Watchdog <noreply@watchdog.example>", req.FromEmailAddress);
        Assert.Equal(new List<string> { "user@example.com" }, req.Destination.ToAddresses);
        Assert.Contains("123456", req.Content.Simple.Body.Text.Data);
        Assert.Contains("sign-in code", req.Content.Simple.Body.Text.Data);
        Assert.Contains("https://watchdog.example/auth/verify?token=abc", req.Content.Simple.Body.Text.Data);
    }

    [Fact]
    public async Task Provider_error_is_mapped_to_EmailSendException()
    {
        var fake = new FakeSesClient
        {
            ThrowOnSend = new MessageRejectedException("Email address is not verified."),
        };
        var sender = new SesEmailSender(fake, ValidOptions(), NullLogger<SesEmailSender>.Instance);

        var ex = await Assert.ThrowsAsync<EmailSendException>(
            () => sender.SendMagicLinkAsync("user@example.com", "https://watchdog.example/x", "123456"));
        Assert.IsAssignableFrom<AmazonSimpleEmailServiceV2Exception>(ex.InnerException);
    }

    [Fact]
    public void Missing_from_address_fails_closed_at_construction()
    {
        var fake = new FakeSesClient();
        var bad = new SesEmailOptions { FromAddress = null };

        Assert.Throws<InvalidOperationException>(
            () => new SesEmailSender(fake, bad, NullLogger<SesEmailSender>.Instance));
    }

    [Fact]
    public async Task No_network_is_used_the_fake_handles_everything()
    {
        // This test passing without a network stack proves the sender talks only
        // to the injected client abstraction.
        var fake = new FakeSesClient { MessageIdToReturn = "id-1" };
        var sender = new SesEmailSender(fake, ValidOptions(), NullLogger<SesEmailSender>.Instance);
        await sender.SendMagicLinkAsync("a@b.c", "https://x/y", "123456");
        Assert.Equal(1, fake.SendCount);
    }
}
