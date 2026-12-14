namespace Watchdog.Core.Webhooks;

/// <summary>
/// Configuration for verifying and parsing Ring webhook deliveries.
///
/// IMPORTANT (see SKILL.md "Unknown Ring details - never invent them"): the
/// exact HTTP header that carries the HMAC signature and the exact HMAC
/// algorithm Ring uses are NOT documented in this workspace. Both are behind
/// config with a placeholder default so the mock/tests run; they MUST be
/// confirmed against the official Ring Partner API docs before go-live.
/// </summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhook";

    // TODO(ring-docs): confirm the exact request header name Ring uses to carry
    // the webhook HMAC signature. Needed doc: Ring Partner API
    // "Webhooks / Signing & verifying deliveries". The value below is a
    // documented-in-code PLACEHOLDER used only so the mock/tests can sign and
    // verify a request; it is NOT a real Ring header name.
    public string SignatureHeader { get; set; } = "X-Ring-Signature";

    // TODO(ring-docs): confirm the exact HMAC algorithm (e.g. HMAC-SHA256) and
    // the signature ENCODING (hex vs base64) Ring uses. Needed doc: Ring Partner
    // API "Webhooks / Signing & verifying deliveries". "HMACSHA256" + hex is a
    // placeholder following common webhook conventions; confirm before go-live.
    public string HmacAlgorithm { get; set; } = "HMACSHA256";

    /// <summary>Signature encoding on the wire: "hex" or "base64". Placeholder: hex.</summary>
    public string SignatureEncoding { get; set; } = "hex";

    /// <summary>
    /// The HMAC secret (RING_HMAC_SIGNATURE_KEY). Read from env/secret store; never
    /// hardcoded. When absent the verifier rejects every request (fails closed).
    /// </summary>
    public string? Secret { get; set; }
}
