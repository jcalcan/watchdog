using Watchdog.Core.Domain;

namespace Watchdog.Core.Linking;

/// <summary>
/// Persistence abstraction for OAuth account-linking state. Core defines the
/// contract; Infrastructure implements it over EF Core. Keeping this narrow lets
/// Core services stay free of a direct EF Core dependency.
/// </summary>
public interface IAccountLinkStore
{
    /// <summary>Stores a pending CSRF <paramref name="state"/> for a begin-link request.</summary>
    Task SaveLinkStateAsync(Guid householdId, string state, DateTimeOffset createdAt, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically consumes a pending state: returns the owning household id if the
    /// state exists and is unexpired, otherwise null. A consumed state cannot be
    /// reused (single-use), which is part of the CSRF protection.
    /// </summary>
    Task<Guid?> ConsumeLinkStateAsync(string state, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Returns the account link for a household, or null if none exists.</summary>
    Task<RingAccountLink?> FindLinkByHouseholdAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Returns the account link by its id, or null if none exists.</summary>
    Task<RingAccountLink?> FindLinkByIdAsync(Guid linkId, CancellationToken cancellationToken = default);

    /// <summary>Inserts a new link or updates the existing one for the household.</summary>
    Task UpsertLinkAsync(RingAccountLink link, CancellationToken cancellationToken = default);

    /// <summary>Persists changes made to a tracked link (e.g. needs_relink, unlinked_at).</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
