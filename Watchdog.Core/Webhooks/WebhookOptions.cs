namespace Watchdog.Core.Webhooks;

/// <summary>
/// Configuration for verifying and parsing Ring webhook deliveries.
///
/// The signature header, HMAC algorithm, and encoding are confirmed against the
/// Ring Partner API documentation (Ring Appstore Knowledge MCP:
/// amazon_vision_api/notifications.md, "Webhook Authentication & Verification"):
/// Ring sends an <c>X-Signature</c> header whose value is
/// <c>sha256=&lt;lowercase hex&gt;</c>, computed as
/// <c>HMAC-SHA256(signing_key_as_utf8_bytes, raw_body_bytes)</c>. They remain in
/// config (not hardcoded) so a future Ring change is an override, not a code edit.
/// </summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhook";

    /// <summary>
    /// Header carrying the webhook HMAC signature. Ring uses <c>X-Signature</c>
    /// (Ring cite: notifications.md — "an HMAC-SHA256 signature in the
    /// <c>X-Signature</c> header"). The value is <c>sha256=&lt;hex&gt;</c>; the
    /// verifier tolerates and strips the <c>sha256=</c> prefix.
    /// </summary>
    public string SignatureHeader { get; set; } = "X-Signature";

    /// <summary>
    /// HMAC algorithm. Ring uses HMAC-SHA256 (Ring cite: notifications.md —
    /// signature = "sha256=" + hex(HMAC-SHA256(signing_key_as_utf8, raw_body))).
    /// </summary>
    public string HmacAlgorithm { get; set; } = "HMACSHA256";

    /// <summary>
    /// Signature encoding on the wire. Ring uses lowercase hex (Ring cite:
    /// notifications.md — "Lowercase hex string prefixed with <c>sha256=</c>").
    /// </summary>
    public string SignatureEncoding { get; set; } = "hex";

    /// <summary>
    /// The HMAC signing key (RING_HMAC_SIGNATURE_KEY). The key is used as its
    /// UTF-8 bytes, not Base64-decoded (Ring cite: notifications.md — "use the key
    /// string as-is — do not Base64-decode it"). Read from env/secret store; never
    /// hardcoded. When absent the verifier rejects every request (fails closed).
    /// </summary>
    public string? Secret { get; set; }
}
