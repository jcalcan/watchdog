using System.Security.Cryptography;
using System.Text;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Beta;

/// <summary>
/// Beta invite configuration, from environment only (never committed values):
///   BETA_INVITE_ONLY=true          gate new accounts behind an invite
///   BETA_ADMIN_EMAILS=a@x,b@y      who may create/revoke invites, read feedback
///   BETA_MAX_INVITES=9             cap on pending+redeemed invites (Ring
///                                  staging allows 10 test users, owner uses 1)
///   BETA_INVITE_LIFETIME_DAYS=14   invite expiry
///
/// Ring certification reviewers sign in from Ring-controlled test accounts
/// (@certagent.developer.ring.com). That exact domain bypasses invite-only
/// so validation and certification can complete while public signup stays
/// gated. Email-code verification still applies; no admin rights are granted.
/// </summary>
public sealed class BetaOptions
{
    public bool InviteOnly { get; set; }
    public string? AdminEmails { get; set; }
    public int MaxInvites { get; set; } = 9;
    public int InviteLifetimeDays { get; set; } = 14;

    public IReadOnlySet<string> AdminEmailSet =>
        (AdminEmails ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(IdentityService.Normalize)
            .Where(e => e.Contains('@'))
            .ToHashSet();

    public bool IsAdmin(string? email) =>
        email is not null && AdminEmailSet.Contains(IdentityService.Normalize(email));

    public bool IsRingReviewer(string? email)
    {
        if (email is null) return false;
        var normalized = IdentityService.Normalize(email);
        var at = normalized.LastIndexOf('@');
        return at > 0 && normalized[(at + 1)..] == "certagent.developer.ring.com";
    }

    public bool BypassesInviteGate(string? email) => IsAdmin(email) || IsRingReviewer(email);

    public BetaOptions Normalized()
    {
        MaxInvites = Math.Clamp(MaxInvites, 0, 1000);
        InviteLifetimeDays = Math.Clamp(InviteLifetimeDays, 1, 90);
        return this;
    }
}

public interface IBetaStore
{
    Task AddInviteAsync(BetaInvite invite, CancellationToken ct = default);
    Task<BetaInvite?> FindInviteByHashAsync(string codeHash, CancellationToken ct = default);
    Task<BetaInvite?> FindInviteByIdAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<BetaInvite>> ListInvitesAsync(CancellationToken ct = default);
    Task SaveInviteAsync(BetaInvite invite, CancellationToken ct = default);

    /// <summary>
    /// Atomically spends an active invite for this email. False if it was
    /// already redeemed/revoked/expired or belongs to another email.
    /// </summary>
    Task<bool> TryRedeemInviteAsync(Guid inviteId, string email, DateTimeOffset now, CancellationToken ct = default);
    Task AttachRedemptionAsync(Guid inviteId, Guid userId, Guid householdId, CancellationToken ct = default);

    Task<string?> FindUserEmailAsync(Guid userId, CancellationToken ct = default);
    Task AddFeedbackAsync(BetaFeedback feedback, CancellationToken ct = default);
    Task<IReadOnlyList<BetaFeedback>> ListFeedbackAsync(int limit, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, string>> UserEmailsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);
}

public enum CreateInviteOutcome { Created, CapReached, AlreadyInvited, InvalidEmail }

public sealed record CreateInviteResult(
    CreateInviteOutcome Outcome, BetaInvite? Invite, string? RawCode);

public sealed class BetaService
{
    public static readonly string[] Categories = ["bug", "confusing", "missing", "praise", "other"];
    public const int MaxMessageLength = 2000;

    private readonly IBetaStore _store;
    private readonly BetaOptions _options;
    private readonly IClock _clock;

    public BetaService(IBetaStore store, BetaOptions options, IClock clock)
    {
        _store = store;
        _options = options.Normalized();
        _clock = clock;
    }

    public BetaOptions Options => _options;
    public bool IsAdmin(string? email) => _options.IsAdmin(email);

    /// <summary>Slots consumed: redeemed plus still-active pending invites.</summary>
    public async Task<int> SlotsUsedAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var invites = await _store.ListInvitesAsync(ct);
        return invites.Count(i => i.RedeemedAt is not null || i.IsActiveAt(now));
    }

    public async Task<CreateInviteResult> CreateInviteAsync(
        string adminEmail, string? rawEmail, CancellationToken ct = default)
    {
        var email = IdentityService.Normalize(rawEmail);
        if (email.Length == 0 || !email.Contains('@') || email.Length > 320)
        {
            return new(CreateInviteOutcome.InvalidEmail, null, null);
        }

        var now = _clock.UtcNow;
        var invites = await _store.ListInvitesAsync(ct);
        if (invites.Any(i => i.Email == email && i.IsActiveAt(now)))
        {
            return new(CreateInviteOutcome.AlreadyInvited, null, null);
        }
        var used = invites.Count(i => i.RedeemedAt is not null || i.IsActiveAt(now));
        if (used >= _options.MaxInvites)
        {
            return new(CreateInviteOutcome.CapReached, null, null);
        }

        var rawCode = "beta_" + GenerateToken();
        var invite = new BetaInvite
        {
            Id = Guid.NewGuid(),
            Email = email,
            CodeHash = IdentityService.Sha256Hex(rawCode),
            CreatedByEmail = IdentityService.Normalize(adminEmail),
            CreatedAt = now,
            ExpiresAt = now.AddDays(_options.InviteLifetimeDays),
        };
        await _store.AddInviteAsync(invite, ct);
        // Raw code returned once, to the creating admin only. Never stored/logged.
        return new(CreateInviteOutcome.Created, invite, rawCode);
    }

    public Task<IReadOnlyList<BetaInvite>> ListInvitesAsync(CancellationToken ct = default) =>
        _store.ListInvitesAsync(ct);

    public async Task<bool> RevokeInviteAsync(Guid id, CancellationToken ct = default)
    {
        var invite = await _store.FindInviteByIdAsync(id, ct);
        if (invite is null || invite.RedeemedAt is not null || invite.RevokedAt is not null)
        {
            return false;
        }
        invite.RevokedAt = _clock.UtcNow;
        await _store.SaveInviteAsync(invite, ct);
        return true;
    }

    /// <summary>
    /// Validates a presented code for an email without spending it. Used when
    /// the sign-in link is requested; the invite is spent at first sign-in.
    /// </summary>
    public async Task<BetaInvite?> ValidateInviteAsync(
        string email, string? rawCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return null;
        }
        var invite = await _store.FindInviteByHashAsync(
            IdentityService.Sha256Hex(rawCode.Trim()), ct);
        return invite is not null
            && invite.Email == IdentityService.Normalize(email)
            && invite.IsActiveAt(_clock.UtcNow)
            ? invite
            : null;
    }

    public async Task<BetaFeedback?> SubmitFeedbackAsync(
        Guid householdId, Guid userId, int rating, string? category, string? message,
        CancellationToken ct = default)
    {
        var text = (message ?? string.Empty).Trim();
        var cat = (category ?? "other").Trim().ToLowerInvariant();
        if (rating is < 1 or > 5 || text.Length == 0 || text.Length > MaxMessageLength
            || !Categories.Contains(cat))
        {
            return null;
        }
        var feedback = new BetaFeedback
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            UserId = userId,
            Rating = rating,
            Category = cat,
            Message = text,
            CreatedAt = _clock.UtcNow,
        };
        await _store.AddFeedbackAsync(feedback, ct);
        return feedback;
    }

    public Task<IReadOnlyList<BetaFeedback>> ListFeedbackAsync(
        int limit = 200, CancellationToken ct = default) =>
        _store.ListFeedbackAsync(Math.Clamp(limit, 1, 500), ct);

    /// <summary>Admin CSV export of feedback, with submitter email for follow-up.</summary>
    public async Task<string> ExportFeedbackCsvAsync(CancellationToken ct = default)
    {
        var rows = await ListFeedbackAsync(500, ct);
        var emails = await _store.UserEmailsAsync(rows.Select(r => r.UserId).Distinct().ToList(), ct);
        var sb = new StringBuilder("created_at,email,rating,category,message\n");
        foreach (var r in rows)
        {
            sb.Append(Csv(r.CreatedAt.ToString("O"))).Append(',')
              .Append(Csv(emails.GetValueOrDefault(r.UserId, string.Empty))).Append(',')
              .Append(r.Rating).Append(',')
              .Append(Csv(r.Category)).Append(',')
              .Append(Csv(r.Message)).Append('\n');
        }
        return sb.ToString();
    }

    private static string Csv(string value) =>
        "\"" + value.Replace("\"", "\"\"") + "\"";

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
