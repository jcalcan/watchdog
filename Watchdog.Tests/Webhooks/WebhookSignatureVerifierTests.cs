using System.Text;
using Microsoft.Extensions.Options;
using Watchdog.Core.Webhooks;

namespace Watchdog.Tests.Webhooks;

/// <summary>
/// Direct unit tests of the real HMAC verifier: a correct signature verifies, a
/// tampered body or wrong signature does not, and a missing secret fails closed.
/// </summary>
public class WebhookSignatureVerifierTests
{
    private static WebhookSignatureVerifier Make(string? secret) =>
        new(Options.Create(new WebhookOptions { Secret = secret }));

    [Fact]
    public void Correct_signature_verifies()
    {
        var v = Make("s3cret");
        var body = Encoding.UTF8.GetBytes("""{"event_type":"motion_detected"}""");
        var sig = v.ComputeSignature(body);

        Assert.True(v.Verify(body, sig));
    }

    [Fact]
    public void Tampered_body_fails()
    {
        var v = Make("s3cret");
        var body = Encoding.UTF8.GetBytes("""{"event_type":"motion_detected"}""");
        var sig = v.ComputeSignature(body);

        var tampered = Encoding.UTF8.GetBytes("""{"event_type":"button_press"}""");
        Assert.False(v.Verify(tampered, sig));
    }

    [Fact]
    public void Wrong_secret_fails()
    {
        var signer = Make("real-secret");
        var body = Encoding.UTF8.GetBytes("payload");
        var sig = signer.ComputeSignature(body);

        var attacker = Make("guessed-secret");
        Assert.False(attacker.Verify(body, sig));
    }

    [Fact]
    public void Missing_secret_fails_closed()
    {
        var v = Make(null);
        Assert.False(v.Verify(Encoding.UTF8.GetBytes("payload"), "anything"));
    }

    [Fact]
    public void Missing_or_malformed_signature_fails()
    {
        var v = Make("s3cret");
        var body = Encoding.UTF8.GetBytes("payload");
        Assert.False(v.Verify(body, null));
        Assert.False(v.Verify(body, ""));
        Assert.False(v.Verify(body, "nothex!!"));
    }
}
