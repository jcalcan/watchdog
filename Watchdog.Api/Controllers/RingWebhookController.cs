using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Watchdog.Api.Configuration;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Webhooks;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Receives Ring webhook deliveries. NON-NEGOTIABLE order (see SKILL.md
/// "Webhook handling"): read the RAW body bytes, verify the HMAC over those raw
/// bytes with a constant-time comparison BEFORE parsing, reject a bad signature
/// with 401 storing nothing, then process (store exactly once, side effects on
/// first insert only). Duplicates return 200 with no second row/alert.
///
/// WEEK-1 SIMPLIFICATION: with no auth/routing system yet, the event is attributed
/// to the configured demo household. This is a temporary shim, documented, NOT a
/// Ring assumption.
/// </summary>
[ApiController]
[Route("webhooks/ring")]
public sealed class RingWebhookController : ControllerBase
{
    private readonly WebhookSignatureVerifier _verifier;
    private readonly WebhookProcessingService _processing;
    private readonly WatchdogDbContext _db;
    private readonly IClock _clock;
    private readonly DemoHouseholdOptions _demo;
    private readonly ILogger<RingWebhookController> _logger;

    public RingWebhookController(
        WebhookSignatureVerifier verifier,
        WebhookProcessingService processing,
        WatchdogDbContext db,
        IClock clock,
        IOptions<DemoHouseholdOptions> demo,
        ILogger<RingWebhookController> logger)
    {
        _verifier = verifier;
        _processing = processing;
        _db = db;
        _clock = clock;
        _demo = demo.Value;
        _logger = logger;
    }

    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        // 1. Read the RAW body bytes first. No model binding runs for this action
        //    (no [FromBody] parameter), so nothing has consumed the stream yet.
        var rawBody = await ReadRawBodyAsync(cancellationToken);

        // 2. Verify the HMAC over the raw bytes with a constant-time comparison.
        //    On mismatch: 401 and store NOTHING.
        var signature = Request.Headers[_verifier.SignatureHeader].ToString();
        if (!_verifier.Verify(rawBody, signature))
        {
            _logger.LogWarning("Rejected webhook: signature verification failed.");
            return Unauthorized();
        }

        // 3. Parse + process only after verification.
        var householdId = await ResolveHouseholdAsync(cancellationToken);
        var result = await _processing.ProcessAsync(householdId, rawBody, cancellationToken);

        // Everything that passed verification acknowledges with 200 (duplicates,
        // unknown types, and invalid-but-signed bodies are all "received").
        return result switch
        {
            WebhookResult.Invalid => Ok(new { received = true, stored = false, reason = "unparsable" }),
            WebhookResult.IgnoredUnknownType => Ok(new { received = true, stored = false, reason = "unsupported_type" }),
            WebhookResult.Duplicate => Ok(new { received = true, stored = true, duplicate = true }),
            _ => Ok(new { received = true, stored = true, duplicate = false }),
        };
    }

    private async Task<byte[]> ReadRawBodyAsync(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    /// <summary>
    /// WEEK-1 SIMPLIFICATION: resolve (and lazily create) the demo household.
    /// Replaced by real delivery-to-household routing in a later week.
    /// </summary>
    private async Task<Guid> ResolveHouseholdAsync(CancellationToken cancellationToken)
    {
        var id = _demo.HouseholdId;
        var exists = await _db.Households.AnyAsync(h => h.Id == id, cancellationToken);
        if (!exists)
        {
            _db.Households.Add(new Household { Id = id, CreatedAt = _clock.UtcNow });
            await _db.SaveChangesAsync(cancellationToken);
        }
        return id;
    }
}
