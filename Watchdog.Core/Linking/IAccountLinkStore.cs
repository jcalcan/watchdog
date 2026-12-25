using Watchdog.Core.Domain;

namespace Watchdog.Core.Linking;

/// <summary>
/// Persistence abstraction for one-way account-linking state. Core defines the
/// contract; Infrastructure implements it over EF Core. Keeping this narrow lets
/// Core services stay free of a direct EF Core dependency.
/// </summary>
public interface IAccountLinkStore
{
    /// <summary>Inserts a new link (typically an unclaimed one after token exchange).</summary>
    Task AddLinkAsync(RingAccountLink link, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns all UNCLAIMED links (status = UNCLAIMED only, per the Ring FAQ).
    /// Nonce matching iterates these: the redirect carries only nonce + time, so
    /// the account id is recovered by recomputing the nonce per candidate. The
    /// unclaimed pool is kept small by the ~15-minute cleanup.
    /// </summary>
    Task<IReadOnlyList<RingAccountLink>> FindAllUnclaimedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the UNCLAIMED links for a specific Ring account id (status =
    /// UNCLAIMED only). Used to make token exchange idempotent per account.
    /// </summary>
    Task<IReadOnlyList<RingAccountLink>> FindUnclaimedByAccountAsync(
        string ringAccountId, CancellationToken cancellationToken = default);

    /// <summary>Returns the account link for a household, or null if none exists.</summary>
    Task<RingAccountLink?> FindLinkByHouseholdAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Returns the account link by its id, or null if none exists.</summary>
    Task<RingAccountLink?> FindLinkByIdAsync(Guid linkId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists changes to a tracked link. Honors the optimistic-concurrency token
    /// (token_version): throws <see cref="ConcurrencyConflictException"/> if another
    /// writer updated the row first. Used so concurrent claims/refreshes have one winner.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes UNCLAIMED links whose unclaimed_created_at is older than
    /// <paramref name="olderThan"/>. Returns the count deleted. Keeps the unclaimed
    /// pool small (~15 min), per the Ring FAQ cleanup guidance.
    /// </summary>
    Task<int> DeleteExpiredUnclaimedAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);
}

/// <summary>Thrown when an optimistic-concurrency update loses the race.</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(string message) : base(message) { }
}
