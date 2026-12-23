using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Watchdog.Api.Auth;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Beta;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Beta tester invites and feedback.
///   GET  /api/beta/status                 signed-in: admin? invite-only?
///   POST /api/beta/feedback               signed-in: submit feedback
///   GET  /api/beta/admin/invites          admin: list + slot usage
///   POST /api/beta/admin/invites          admin: create (raw code shown once)
///   POST /api/beta/admin/invites/{id}/revoke
///   GET  /api/beta/admin/feedback         admin: list
///   GET  /api/beta/admin/feedback/export  admin: CSV download
/// Admin = signed-in email on the BETA_ADMIN_EMAILS allowlist. Invite codes
/// are stored hashed, bound to one email, single-use, and expiring.
/// </summary>
[ApiController]
[Route("api/beta")]
[RequireSession]
[EnableRateLimiting("auth")]
public sealed class BetaController : ControllerBase
{
    private readonly BetaService _beta;
    private readonly IBetaStore _store;
    private readonly CurrentSession _current;
    private readonly IClock _clock;

    public BetaController(
        BetaService beta, IBetaStore store, CurrentSession current, IClock clock)
    {
        _beta = beta;
        _store = store;
        _current = current;
        _clock = clock;
    }

    private async Task<string?> CurrentEmailAsync(CancellationToken ct) =>
        await _store.FindUserEmailAsync(_current.UserId, ct);

    private async Task<bool> IsAdminAsync(CancellationToken ct) =>
        _beta.IsAdmin(await CurrentEmailAsync(ct));

    private IActionResult Forbidden() => Problem(
        title: "Admin only",
        detail: "This beta action requires an admin account.",
        statusCode: StatusCodes.Status403Forbidden);

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var email = await CurrentEmailAsync(ct);
        return Ok(new
        {
            isAdmin = _beta.IsAdmin(email),
            inviteOnly = _beta.Options.InviteOnly,
            maxInvites = _beta.Options.MaxInvites,
        });
    }

    public sealed record FeedbackBody(int Rating, string? Category, string? Message);

    [HttpPost("feedback")]
    public async Task<IActionResult> SubmitFeedback(
        [FromBody] FeedbackBody body, CancellationToken ct)
    {
        var saved = await _beta.SubmitFeedbackAsync(
            _current.HouseholdId, _current.UserId,
            body?.Rating ?? 0, body?.Category, body?.Message, ct);
        if (saved is null)
        {
            return Problem(
                title: "Invalid feedback",
                detail: "Pick a rating from 1 to 5, a category, and a short message.",
                statusCode: StatusCodes.Status400BadRequest);
        }
        return Ok(new { submitted = true, id = saved.Id });
    }

    [HttpGet("admin/invites")]
    public async Task<IActionResult> ListInvites(CancellationToken ct)
    {
        if (!await IsAdminAsync(ct)) return Forbidden();
        var now = _clock.UtcNow;
        var invites = await _beta.ListInvitesAsync(ct);
        return Ok(new
        {
            maxInvites = _beta.Options.MaxInvites,
            slotsUsed = await _beta.SlotsUsedAsync(ct),
            invites = invites.Select(i => new
            {
                id = i.Id,
                email = i.Email,
                status = i.StatusAt(now),
                createdAt = i.CreatedAt,
                expiresAt = i.ExpiresAt,
                redeemedAt = i.RedeemedAt,
                revokedAt = i.RevokedAt,
            }),
        });
    }

    public sealed record CreateInviteBody(string? Email);

    [HttpPost("admin/invites")]
    public async Task<IActionResult> CreateInvite(
        [FromBody] CreateInviteBody body, CancellationToken ct)
    {
        var adminEmail = await CurrentEmailAsync(ct);
        if (!_beta.IsAdmin(adminEmail)) return Forbidden();

        var result = await _beta.CreateInviteAsync(adminEmail!, body?.Email, ct);
        return result.Outcome switch
        {
            CreateInviteOutcome.Created => Ok(new
            {
                id = result.Invite!.Id,
                email = result.Invite.Email,
                expiresAt = result.Invite.ExpiresAt,
                // Shown exactly once, to the admin. Only the hash is stored.
                invitePath = $"/beta?code={Uri.EscapeDataString(result.RawCode!)}",
                inviteCode = result.RawCode,
            }),
            CreateInviteOutcome.CapReached => Problem(
                title: "Invite cap reached",
                detail: $"All {_beta.Options.MaxInvites} beta slots are used. Revoke a pending invite or raise BETA_MAX_INVITES.",
                statusCode: StatusCodes.Status409Conflict),
            CreateInviteOutcome.AlreadyInvited => Problem(
                title: "Already invited",
                detail: "That email already has an active invite.",
                statusCode: StatusCodes.Status409Conflict),
            _ => Problem(
                title: "Invalid email",
                detail: "Enter a valid email address for the invite.",
                statusCode: StatusCodes.Status400BadRequest),
        };
    }

    [HttpPost("admin/invites/{id:guid}/revoke")]
    public async Task<IActionResult> RevokeInvite(Guid id, CancellationToken ct)
    {
        if (!await IsAdminAsync(ct)) return Forbidden();
        return await _beta.RevokeInviteAsync(id, ct)
            ? Ok(new { revoked = true })
            : Problem(
                title: "Cannot revoke",
                detail: "That invite does not exist, was already redeemed, or was already revoked.",
                statusCode: StatusCodes.Status409Conflict);
    }

    [HttpGet("admin/feedback")]
    public async Task<IActionResult> ListFeedback(CancellationToken ct)
    {
        if (!await IsAdminAsync(ct)) return Forbidden();
        var rows = await _beta.ListFeedbackAsync(200, ct);
        var emails = await _store.UserEmailsAsync(
            rows.Select(r => r.UserId).Distinct().ToList(), ct);
        return Ok(rows.Select(r => new
        {
            id = r.Id,
            email = emails.GetValueOrDefault(r.UserId, string.Empty),
            rating = r.Rating,
            category = r.Category,
            message = r.Message,
            createdAt = r.CreatedAt,
        }));
    }

    [HttpGet("admin/feedback/export")]
    public async Task<IActionResult> ExportFeedback(CancellationToken ct)
    {
        if (!await IsAdminAsync(ct)) return Forbidden();
        var csv = await _beta.ExportFeedbackCsvAsync(ct);
        Response.Headers.CacheControl = "private, no-store";
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", "watchdog-beta-feedback.csv");
    }
}
