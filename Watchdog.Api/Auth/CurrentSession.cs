using Watchdog.Core.Domain;

namespace Watchdog.Api.Auth;

/// <summary>
/// Per-request holder for the resolved session. Populated by
/// <see cref="SessionMiddleware"/> from the session cookie; controllers read it
/// to get the acting user/household. Null <see cref="Session"/> means the request
/// is unauthenticated.
/// </summary>
public sealed class CurrentSession
{
    public UserSession? Session { get; set; }

    /// <summary>Membership of the session user in the session household, loaded per request.</summary>
    public HouseholdMember? Membership { get; set; }

    public bool IsOwner => Membership?.Role == HouseholdRole.Owner;
    public bool IsCaregiver => Membership?.Role == HouseholdRole.Caregiver;

    public bool IsAuthenticated => Session is not null;

    /// <summary>The acting household id, or throws if unauthenticated (guarded by the auth filter).</summary>
    public Guid HouseholdId =>
        Session?.HouseholdId ?? throw new InvalidOperationException("No authenticated session.");

    public Guid UserId =>
        Session?.UserId ?? throw new InvalidOperationException("No authenticated session.");
}
