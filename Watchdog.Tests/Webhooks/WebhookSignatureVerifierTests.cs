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

    [Fact]
    public void Default_header_is_X_Signature()
    {
        // Ring cite: notifications.md — signature arrives in the X-Signature header.
        Assert.Equal("X-Signature", Make("s3cret").SignatureHeader);
    }

    [Fact]
    public void Computed_signature_is_lowercase_hex_HmacSha256_over_raw_body()
    {
        // Verify ComputeSignature matches an independent HMAC-SHA256 hex of the
        // raw bytes with the key used as UTF-8 (Ring cite: notifications.md).
        const string secret = "s3cret";
        var v = Make(secret);
        var body = Encoding.UTF8.GetBytes("""{"meta":{"request_id":"r1"}}""");

        var expectedHex = Convert.ToHexString(
            new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(secret))
                .ComputeHash(body)).ToLowerInvariant();

        var sig = v.ComputeSignature(body);
        Assert.Equal(expectedHex, sig);
        Assert.Equal(sig, sig.ToLowerInvariant()); // lowercase hex
    }

    [Fact]
    public void Sha256_prefixed_signature_verifies()
    {
        // Ring sends "sha256=<hex>"; the verifier must accept the prefixed form.
        var v = Make("s3cret");
        var body = Encoding.UTF8.GetBytes("""{"event_type":"motion_detected"}""");
        var hex = v.ComputeSignature(body);

        Assert.True(v.Verify(body, "sha256=" + hex));
    }

    [Fact]
    public void Raw_body_is_byte_sensitive_whitespace_change_fails()
    {
        // The signature is over the RAW bytes, so re-serialized JSON with
        // different whitespace must NOT verify (Ring cite: notifications.md —
        // verify against the raw request body exactly as received).
        var v = Make("s3cret");
        var body = Encoding.UTF8.GetBytes("""{"a":1}""");
        var sig = v.ComputeSignature(body);

        var reserialized = Encoding.UTF8.GetBytes("""{ "a": 1 }"""); // same JSON, different bytes
        Assert.False(v.Verify(reserialized, sig));

        // Even a single trailing byte changes the HMAC.
        var withNewline = Encoding.UTF8.GetBytes("""{"a":1}""" + "\n");
        Assert.False(v.Verify(withNewline, sig));
    }
}
