using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Watchdog.Core.Webhooks;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Receives Ring webhook deliveries. NON-NEGOTIABLE order (see SKILL.md
/// "Webhook handling"): read the RAW body bytes, verify the HMAC over those raw
/// bytes with a constant-time comparison BEFORE parsing, reject a bad signature
/// with 401 storing nothing, then process (store exactly once via the outbox;
/// side effects run in the background). Duplicates return 200 with no new work.
///
/// The household is resolved from the payload's Ring account id inside the
/// processing service (W3) — there is no demo-household attribution here.
/// </summary>
[ApiController]
[Route("webhooks/ring")]
[EnableRateLimiting("webhook")]
public sealed class RingWebhookController : ControllerBase
{
    private readonly WebhookSignatureVerifier _verifier;
    private readonly WebhookProcessingService _processing;
    private readonly ILogger<RingWebhookController> _logger;

    public RingWebhookController(
        WebhookSignatureVerifier verifier,
        WebhookProcessingService processing,
        ILogger<RingWebhookController> logger)
    {
        _verifier = verifier;
        _processing = processing;
        _logger = logger;
    }

    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        // 1. Read the RAW body bytes first. No model binding runs for this action
        //    (no [FromBody] parameter), so nothing has consumed the stream yet.
        var rawBody = await ReadRawBodyAsync(cancellationToken);

        // RECEIPT diagnostic BEFORE any validation (W-diag): proves a POST actually
        // reached us and is the first thing to check when deliveries "go silent".
        // Safe structural facts only — UTC timestamp, content length, whether the
        // signature header is present (NOT its value), and a receipt category.
        var signature = Request.Headers[_verifier.SignatureHeader].ToString();
        var signaturePresent = !string.IsNullOrEmpty(signature);
        _logger.LogInformation(
            "Webhook receipt: received_at={ReceivedAt:o}, content_length={ContentLength}, signature_header_present={SignaturePresent}, result=received",
            DateTimeOffset.UtcNow, rawBody.Length, signaturePresent);

        // 2. Verify the HMAC over the raw bytes with a constant-time comparison.
        //    On mismatch: 401 and store NOTHING. Log the result category only.
        if (!_verifier.Verify(rawBody, signature))
        {
            _logger.LogWarning("Webhook signature: result=invalid; rejected 401, stored nothing.");
            return Unauthorized();
        }
        _logger.LogInformation("Webhook signature: result=valid.");

        // 3. Parse + process only after verification. The service resolves the
        //    household from meta.account_id and audits anything it can't attribute.
        var result = await _processing.ProcessAsync(rawBody, cancellationToken);

        // OUTCOME diagnostic: a single safe category derived from the result. No
        // payload values, account/device ids, tokens, secrets, or signature.
        LogOutcome(result);

        // Everything that passed verification acknowledges with 200 (duplicates,
        // unknown/unattributable events, and invalid-but-signed bodies). A signed
        // but unparsable body is still 200, never a 4xx, so a valid Ring lifecycle
        // variant can never trip the WAF endpoint-disable threshold.
        return result switch
        {
            WebhookResult.Invalid => Ok(new { received = true, stored = false, reason = "unparsable" }),
            WebhookResult.IgnoredUnknownType => Ok(new { received = true, stored = true, audit = true }),
            WebhookResult.Duplicate => Ok(new { received = true, stored = true, duplicate = true }),
            _ => Ok(new { received = true, stored = true, duplicate = false }),
        };
    }

    /// <summary>
    /// Logs one safe outcome category for a verified delivery. The event type and
    /// alert-created signal are logged deeper in the pipeline (processing service
    /// / outbox) where they are known; here we surface only the coarse result so
    /// "silent" deliveries can be traced end to end. No values are logged.
    /// </summary>
    private void LogOutcome(WebhookResult result)
    {
        var category = result switch
        {
            WebhookResult.Invalid => "parse_failed",
            WebhookResult.IgnoredUnknownType => "audit_only",
            WebhookResult.Duplicate => "duplicate",
            _ => "stored",
        };
        _logger.LogInformation("Webhook outcome: result={Category}.", category);
    }

    private async Task<byte[]> ReadRawBodyAsync(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}
