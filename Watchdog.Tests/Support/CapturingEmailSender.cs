using Watchdog.Core.Accounts;

namespace Watchdog.Tests.Support;

/// <summary>
/// Test <see cref="IEmailSender"/> that captures sent magic-link URLs instead of
/// sending email, so a test can extract the raw token from the link and complete
/// the sign-in deterministically. Insertion order is preserved so "last token"
/// is genuinely the most recent link.
/// </summary>
public sealed class CapturingEmailSender : IEmailSender
{
    private readonly object _gate = new();
    private readonly List<(string Email, string Url, string Code)> _sent = new();
    private readonly List<(string Email, string Subject, string Body)> _incidents = new();
    private readonly List<(string Email, string Code)> _deletionCodes = new();
    private readonly List<(string Email, string Url, string Inviter, DateTimeOffset ExpiresAt)> _caregiverInvites = new();

    public IReadOnlyList<(string Email, string Url, string Code)> Sent
    {
        get { lock (_gate) { return _sent.ToList(); } }
    }

    /// <summary>All incident-summary emails captured, in send order.</summary>
    public IReadOnlyList<(string Email, string Subject, string Body)> Incidents
    {
        get { lock (_gate) { return _incidents.ToList(); } }
    }

    /// <summary>
    /// When &gt; 0, the next N incident sends throw <see cref="EmailSendException"/>
    /// (to exercise transient-failure retry). Decremented per throw.
    /// </summary>
    public int FailIncidentSends { get; set; }
    public bool FailCaregiverInviteSends { get; set; }
    public IReadOnlyList<(string Email, string Url, string Inviter, DateTimeOffset ExpiresAt)> CaregiverInvites
    {
        get { lock (_gate) { return _caregiverInvites.ToList(); } }
    }

    public Task SendMagicLinkAsync(
        string toEmail, string magicLinkUrl, string signInCode,
        CancellationToken cancellationToken = default)
    {
        lock (_gate) { _sent.Add((toEmail, magicLinkUrl, signInCode)); }
        return Task.CompletedTask;
    }

    public Task SendIncidentNotificationAsync(
        string toEmail, string subject, string bodyText, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (FailIncidentSends > 0)
            {
                FailIncidentSends--;
                throw new EmailSendException("Simulated transient email failure.");
            }
            _incidents.Add((toEmail, subject, bodyText));
        }
        return Task.CompletedTask;
    }

    public Task SendCaregiverInviteAsync(
        string toEmail, string inviteUrl, string inviterEmail, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (FailCaregiverInviteSends)
                throw new EmailSendException("Simulated caregiver invite email failure.");
            _caregiverInvites.Add((toEmail, inviteUrl, inviterEmail, expiresAt));
        }
        return Task.CompletedTask;
    }

    public Task SendAccountDeletionCodeAsync(
        string toEmail, string code, CancellationToken cancellationToken = default)
    {
        lock (_gate) { _deletionCodes.Add((toEmail, code)); }
        return Task.CompletedTask;
    }

    /// <summary>Returns the most recent account-deletion code sent to an address, or null.</summary>
    public string? LastDeletionCodeFor(string email)
    {
        var normalized = IdentityService.Normalize(email);
        lock (_gate)
        {
            return _deletionCodes.Where(s => s.Email == normalized)
                .Select(s => s.Code).LastOrDefault();
        }
    }

    /// <summary>Returns the 6-digit code from the most recent email to an address, or null.</summary>
    public string? LastCodeFor(string email)
    {
        var normalized = IdentityService.Normalize(email);
        return Sent.Where(s => s.Email == normalized).Select(s => s.Code).LastOrDefault();
    }

    /// <summary>Returns the raw token from the most recent link sent to an email, or null.</summary>
    public string? LastTokenFor(string email)
    {
        var normalized = IdentityService.Normalize(email);
        var match = Sent
            .Where(s => s.Email == normalized)
            .Select(s => s.Url)
            .LastOrDefault();
        if (match is null)
        {
            return null;
        }
        var uri = new Uri(match);
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "token")
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }
        return null;
    }
}
