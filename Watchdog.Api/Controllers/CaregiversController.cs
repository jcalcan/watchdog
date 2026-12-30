using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Caregivers;
using Microsoft.Extensions.Options;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Caregiver sharing. Owner invites family/caregiver by email (explicit
/// consent), caregiver signs in with own Watchdog account (no Ring account),
/// view-only per owner toggles, owner revokes anytime with immediate effect.
///   GET  /api/caregivers              owner: invites, caregivers, audit
///   POST /api/caregivers/invites      owner: create (raw code shown once)
///   POST /api/caregivers/invites/{id}/revoke
///   PUT  /api/caregivers/{memberId}/permissions
///   POST /api/caregivers/{memberId}/revoke
///   GET  /api/caregivers/households   any member: households I can view
///   POST /api/caregivers/switch       switch session household
/// No facial recognition or identity inference is involved.
/// </summary>
[ApiController]
[Route("api/caregivers")]
[RequireSession]
public sealed class CaregiversController : ControllerBase
{
    private readonly CaregiverService _caregivers;
    private readonly ICaregiverStore _store;
    private readonly IdentityService _identity;
    private readonly CurrentSession _current;
    private readonly IClock _clock;
    private readonly IWebHostEnvironment _env;
    private readonly IEmailSender _email;
    private readonly RingOAuthOptions _options;
    private readonly ILogger<CaregiversController> _logger;

    public CaregiversController(
        CaregiverService caregivers, ICaregiverStore store,
        IdentityService identity, CurrentSession current, IClock clock, IWebHostEnvironment env,
        IEmailSender email, IOptions<RingOAuthOptions> options, ILogger<CaregiversController> logger)
    {
        _caregivers = caregivers;
        _store = store;
        _identity = identity;
        _current = current;
        _clock = clock;
        _env = env;
        _email = email;
        _options = options.Value;
        _logger = logger;
    }

    public sealed record PermissionsBody(
        bool CanViewAlerts, bool CanViewHealth, bool CanViewVault, bool CanReceiveAlerts)
    {
        public CaregiverPermissions ToPermissions() =>
            new(CanViewAlerts, CanViewHealth, CanViewVault, CanReceiveAlerts);
    }

    private static object PermissionsJson(CaregiverPermissions p) => new
    {
        canViewAlerts = p.CanViewAlerts,
        canViewHealth = p.CanViewHealth,
        canViewVault = p.CanViewVault,
        canReceiveAlerts = p.CanReceiveAlerts,
    };

    [HttpGet]
    [RequireOwner]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var invites = await _store.ListInvitesAsync(_current.HouseholdId, ct);
        var caregivers = await _store.ListCaregiversAsync(_current.HouseholdId, ct);
        var audit = await _store.ListAuditAsync(_current.HouseholdId, 50, ct);
        return Ok(new
        {
            invites = invites.Select(i => new
            {
                id = i.Id, email = i.Email, status = i.StatusAt(now),
                permissions = PermissionsJson(i.Permissions),
                createdAt = i.CreatedAt, expiresAt = i.ExpiresAt,
                acceptedAt = i.AcceptedAt, revokedAt = i.RevokedAt,
            }),
            caregivers = caregivers.Select(c => new
            {
                memberId = c.Member.Id, email = c.Email,
                permissions = PermissionsJson(c.Member.Permissions),
                since = c.Member.CreatedAt, revokedAt = c.Member.RevokedAt,
            }),
            audit = audit.Select(a => new
            {
                action = a.Action, actorEmail = a.ActorEmail,
                targetEmail = a.TargetEmail, createdAt = a.CreatedAt,
            }),
        });
    }

    public sealed record CreateInviteBody(string? Email, PermissionsBody? Permissions);

    [HttpPost("invites")]
    [RequireOwner]
    public async Task<IActionResult> CreateInvite([FromBody] CreateInviteBody body, CancellationToken ct)
    {
        var ownerEmail = await _store.FindUserEmailAsync(_current.UserId, ct) ?? string.Empty;
        var permissions = body?.Permissions?.ToPermissions() ?? CaregiverPermissions.Default;
        var result = await _caregivers.CreateInviteAsync(
            _current.HouseholdId, _current.UserId, ownerEmail, body?.Email, permissions, ct);
        var emailSent = false;
        string? emailWarning = null;
        if (result.Outcome == CreateCaregiverInviteOutcome.Created)
        {
            var invitePath = $"/caregiver?code={Uri.EscapeDataString(result.RawCode!)}";
            var baseUrl = !string.IsNullOrWhiteSpace(_options.AppBaseUrl)
                ? _options.AppBaseUrl!.TrimEnd('/')
                : $"{Request.Scheme}://{Request.Host}";
            try
            {
                await _email.SendCaregiverInviteAsync(
                    result.Invite!.Email, baseUrl + invitePath, ownerEmail,
                    result.Invite.ExpiresAt, ct);
                emailSent = true;
            }
            catch (Exception ex) when (ex is EmailSendException)
            {
                // Invite remains valid; owner can send shown-once link manually.
                _logger.LogWarning("Caregiver invite email failed; invite kept for manual link sharing.");
                emailWarning = "Invite created, but the email could not be sent. Send the invite link below yourself.";
            }
        }
        return result.Outcome switch
        {
            CreateCaregiverInviteOutcome.Created => Ok(new
            {
                id = result.Invite!.Id,
                email = result.Invite.Email,
                expiresAt = result.Invite.ExpiresAt,
                permissions = PermissionsJson(result.Invite.Permissions),
                emailSent,
                emailWarning,
                // Shown exactly once, to the owner. Only the hash is stored.
                invitePath = $"/caregiver?code={Uri.EscapeDataString(result.RawCode!)}",
                inviteCode = result.RawCode,
            }),
            CreateCaregiverInviteOutcome.AlreadyInvited => Problem(
                title: "Already invited",
                detail: "That email already has an active caregiver invite.",
                statusCode: StatusCodes.Status409Conflict),
            CreateCaregiverInviteOutcome.AlreadyMember => Problem(
                title: "Already a caregiver",
                detail: "That email already has caregiver access. Change permissions or revoke below.",
                statusCode: StatusCodes.Status409Conflict),
            CreateCaregiverInviteOutcome.SelfInvite => Problem(
                title: "That is your email",
                detail: "Invite a family member or caregiver email, not your own.",
                statusCode: StatusCodes.Status400BadRequest),
            _ => Problem(
                title: "Invalid email",
                detail: "Enter a valid email address for the caregiver.",
                statusCode: StatusCodes.Status400BadRequest),
        };
    }

    [HttpPost("invites/{id:guid}/revoke")]
    [RequireOwner]
    public async Task<IActionResult> RevokeInvite(Guid id, CancellationToken ct)
    {
        var invite = await _store.FindInviteByIdAsync(_current.HouseholdId, id, ct);
        if (invite is null) return NotFound();
        var ownerEmail = await _store.FindUserEmailAsync(_current.UserId, ct) ?? string.Empty;
        var audit = _caregivers.Audit(_current.HouseholdId, _current.UserId, ownerEmail, "invite_revoked", invite.Email);
        return await _store.RevokeInviteAsync(_current.HouseholdId, id, audit, _clock.UtcNow, ct)
            ? Ok(new { revoked = true })
            : Problem(title: "Cannot revoke", detail: "That invite was already accepted or revoked.",
                statusCode: StatusCodes.Status409Conflict);
    }

    [HttpPut("{memberId:guid}/permissions")]
    [RequireOwner]
    public async Task<IActionResult> UpdatePermissions(
        Guid memberId, [FromBody] PermissionsBody body, CancellationToken ct)
    {
        var caregivers = await _store.ListCaregiversAsync(_current.HouseholdId, ct);
        var target = caregivers.FirstOrDefault(c => c.Member.Id == memberId);
        if (target.Member is null) return NotFound();
        var ownerEmail = await _store.FindUserEmailAsync(_current.UserId, ct) ?? string.Empty;
        var audit = _caregivers.Audit(_current.HouseholdId, _current.UserId, ownerEmail, "permissions_changed", target.Email);
        return await _store.UpdatePermissionsAsync(
                _current.HouseholdId, memberId, body.ToPermissions(), audit, ct)
            ? Ok(new { updated = true })
            : Problem(title: "Cannot update", detail: "That caregiver access is no longer active.",
                statusCode: StatusCodes.Status409Conflict);
    }

    [HttpPost("{memberId:guid}/revoke")]
    [RequireOwner]
    public async Task<IActionResult> RevokeAccess(Guid memberId, CancellationToken ct)
    {
        var caregivers = await _store.ListCaregiversAsync(_current.HouseholdId, ct);
        var target = caregivers.FirstOrDefault(c => c.Member.Id == memberId);
        if (target.Member is null) return NotFound();
        var ownerEmail = await _store.FindUserEmailAsync(_current.UserId, ct) ?? string.Empty;
        var audit = _caregivers.Audit(_current.HouseholdId, _current.UserId, ownerEmail, "access_revoked", target.Email);
        return await _store.RevokeAccessAsync(_current.HouseholdId, memberId, audit, _clock.UtcNow, ct)
            ? Ok(new { revoked = true })
            : Problem(title: "Cannot revoke", detail: "That caregiver access is no longer active.",
                statusCode: StatusCodes.Status409Conflict);
    }

    [HttpGet("households")]
    public async Task<IActionResult> Households(CancellationToken ct)
    {
        var memberships = await _store.ListMembershipsForUserAsync(_current.UserId, ct);
        return Ok(memberships.Select(m => new
        {
            householdId = m.Member.HouseholdId,
            role = m.Member.Role == HouseholdRole.Owner ? "owner" : "caregiver",
            ownerEmail = m.OwnerEmail,
            permissions = PermissionsJson(m.Member.Permissions),
            current = m.Member.HouseholdId == _current.HouseholdId,
        }));
    }

    public sealed record SwitchBody(Guid HouseholdId);

    [HttpPost("switch")]
    public async Task<IActionResult> Switch([FromBody] SwitchBody body, CancellationToken ct)
    {
        var membership = await _store.GetMembershipAsync(_current.UserId, body.HouseholdId, ct);
        if (membership is null || !membership.IsActive)
        {
            return Problem(title: "No access", detail: "You do not have access to that household.",
                statusCode: StatusCodes.Status403Forbidden);
        }
        var now = _clock.UtcNow;
        if (_current.Session is not null)
            await _identity.SignOutAsync(_current.Session, ct);
        var (raw, session) = await _identity.CreateSessionAsync(_current.UserId, body.HouseholdId, now, ct);
        var dev = _env.IsDevelopment();
        Response.Cookies.Append(SessionCookie.Name, raw, SessionCookie.Build(dev, session.ExpiresAt));
        var csrf = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Response.Cookies.Append(SessionCookie.CsrfCookieName, csrf, SessionCookie.Csrf(dev, session.ExpiresAt));
        return Ok(new
        {
            householdId = body.HouseholdId,
            role = membership.Role == HouseholdRole.Owner ? "owner" : "caregiver",
        });
    }
}
