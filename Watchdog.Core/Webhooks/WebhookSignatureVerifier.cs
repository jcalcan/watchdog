using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Watchdog.Core.Webhooks;

/// <summary>
/// Verifies a Ring webhook HMAC signature over the RAW request body bytes using
/// a constant-time comparison. The secret, header name, and algorithm come from
/// <see cref="WebhookOptions"/> (env/config); none are hardcoded.
///
/// This is the real verification code path exercised by the webhook tests: it
/// must reject a tampered body or a wrong signature. It fails CLOSED - if the
/// secret is not configured, verification fails for every request.
/// </summary>
public sealed class WebhookSignatureVerifier
{
    private readonly WebhookOptions _options;

    public WebhookSignatureVerifier(IOptions<WebhookOptions> options) => _options = options.Value;

    /// <summary>The configured header name that is expected to carry the signature.</summary>
    public string SignatureHeader => _options.SignatureHeader;

    /// <summary>
    /// Computes the expected signature over <paramref name="rawBody"/> and returns
    /// its wire encoding. Exposed so tests sign requests through the SAME code the
    /// server verifies with (no divergent test-only crypto).
    /// </summary>
    public string ComputeSignature(ReadOnlySpan<byte> rawBody)
    {
        var secret = _options.Secret
            ?? throw new InvalidOperationException("RING_HMAC_SIGNATURE_KEY is not configured.");
        var mac = ComputeHmac(secret, rawBody);
        return Encode(mac, _options.SignatureEncoding);
    }

    /// <summary>
    /// Returns true only if <paramref name="providedSignature"/> matches the HMAC
    /// of <paramref name="rawBody"/> under the configured secret, compared in
    /// constant time. Returns false (never throws) when the secret is missing or
    /// the provided signature is absent/malformed, so a bad request is a clean 401.
    /// </summary>
    public bool Verify(ReadOnlySpan<byte> rawBody, string? providedSignature)
    {
        if (string.IsNullOrEmpty(_options.Secret) || string.IsNullOrEmpty(providedSignature))
        {
            return false;
        }

        byte[] expected;
        try
        {
            expected = ComputeHmac(_options.Secret, rawBody);
        }
        catch
        {
            return false;
        }

        if (!TryDecode(providedSignature, _options.SignatureEncoding, out var provided))
        {
            return false;
        }

        // Constant-time comparison so a bad signature leaks no timing information.
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private byte[] ComputeHmac(string secret, ReadOnlySpan<byte> rawBody)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        using HMAC hmac = _options.HmacAlgorithm.ToUpperInvariant() switch
        {
            "HMACSHA256" => new HMACSHA256(key),
            "HMACSHA1" => new HMACSHA1(key),
            "HMACSHA512" => new HMACSHA512(key),
            // Ring uses HMAC-SHA256 (notifications.md). The default matches; the
            // other cases stay configurable in case Ring ever changes it.
            _ => new HMACSHA256(key),
        };
        return hmac.ComputeHash(rawBody.ToArray());
    }

    private static string Encode(byte[] bytes, string encoding) =>
        encoding.Equals("base64", StringComparison.OrdinalIgnoreCase)
            ? Convert.ToBase64String(bytes)
            : Convert.ToHexString(bytes).ToLowerInvariant();

    private static bool TryDecode(string value, string encoding, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        try
        {
            if (encoding.Equals("base64", StringComparison.OrdinalIgnoreCase))
            {
                bytes = Convert.FromBase64String(value);
                return true;
            }

            // hex (optionally with a scheme prefix like "sha256=", tolerated)
            var hex = value;
            var eq = hex.IndexOf('=');
            if (eq >= 0 && eq < hex.Length - 1)
            {
                hex = hex[(eq + 1)..];
            }
            if (hex.Length % 2 != 0)
            {
                return false;
            }
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
