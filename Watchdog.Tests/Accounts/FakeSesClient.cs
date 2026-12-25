using Amazon;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// A fake SESv2 client for tests. It derives from the real client (so it IS an
/// <see cref="IAmazonSimpleEmailServiceV2"/>) but overrides <c>SendEmailAsync</c>
/// to record the request and return a scripted result — NO network. The base is
/// constructed with dummy credentials and a region; the SDK does not make any
/// network call at construction, and we never let a real call through.
/// </summary>
public sealed class FakeSesClient : AmazonSimpleEmailServiceV2Client
{
    public FakeSesClient()
        : base(new BasicAWSCredentials("test-access-key", "test-secret-key"),
               new AmazonSimpleEmailServiceV2Config { RegionEndpoint = RegionEndpoint.USEast1 })
    {
    }

    public List<SendEmailRequest> SentRequests { get; } = new();
    public int SendCount => SentRequests.Count;

    /// <summary>Message id returned on a successful fake send.</summary>
    public string MessageIdToReturn { get; set; } = "fake-message-id";

    /// <summary>When set, SendEmailAsync throws this instead of succeeding.</summary>
    public Exception? ThrowOnSend { get; set; }

    public override Task<SendEmailResponse> SendEmailAsync(
        SendEmailRequest request, CancellationToken cancellationToken = default)
    {
        SentRequests.Add(request);
        if (ThrowOnSend is not null)
        {
            throw ThrowOnSend;
        }
        return Task.FromResult(new SendEmailResponse { MessageId = MessageIdToReturn });
    }
}
