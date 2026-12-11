namespace Watchdog.Api.Configuration;

/// <summary>
/// WEEK-1 SIMPLIFICATION (not a Ring assumption): there is no authentication
/// system yet, so the auth endpoints resolve a single demo household from
/// configuration. This is a temporary shim; a real multi-tenant auth layer
/// replaces it in a later week. Every endpoint still scopes by household id so
/// the authorization boundary is already in place.
/// </summary>
public sealed class DemoHouseholdOptions
{
    /// <summary>The demo household id used until real auth exists.</summary>
    public Guid HouseholdId { get; set; } = Guid.Parse("00000000-0000-0000-0000-000000000001");
}
