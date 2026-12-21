using Watchdog.Core.Domain;

namespace Watchdog.Core.Accounts;

/// <summary>
/// Persistence abstraction for the magic-link identity system. Core defines the
/// contract; Infrastructure implements it over EF Core. Keeps the identity
/// service free of a direct EF Core dependency and lets tests substitute a store.
/// </summary>
public interface IIdentityStore
{
    // --- Magic-link tokens ---

    /// <summary>Stores a new magic-link token (only its hash is persisted).</summary>
    Task AddMagicLinkAsync(MagicLinkToken token, CancellationToken cancellationToken = default);

    /// <summary>Finds a magic-link token by its hash, or null.</summary>
    Task<MagicLinkToken?> FindMagicLinkByHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>Marks a magic-link token consumed at <paramref name="consumedAt"/> (single use).</summary>
    Task ConsumeMagicLinkAsync(MagicLinkToken token, DateTimeOffset consumedAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// All unconsumed magic-link tokens for an email (code verification checks
    /// the presented code against each; expiry/attempts are judged by caller).
    /// </summary>
    Task<IReadOnlyList<MagicLinkToken>> FindUnconsumedMagicLinksByEmailAsync(
        string email, CancellationToken cancellationToken = default);

    /// <summary>Persists code-attempt increments on the given tokens.</summary>
    Task RecordCodeAttemptsAsync(
        IReadOnlyList<MagicLinkToken> tokens, CancellationToken cancellationToken = default);

    /// <summary>Counts magic-link requests for an email since <paramref name="since"/> (rate limiting).</summary>
    Task<int> CountRecentMagicLinksAsync(string email, DateTimeOffset since, CancellationToken cancellationToken = default);

    // --- Users, households, membership ---

    /// <summary>Finds a user by normalized email, or null.</summary>
    Task<User?> FindUserByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the existing owner household for a user, or null if the user is new
    /// / has no household yet.
    /// </summary>
    Task<Household?> FindOwnedHouseholdAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a user, a household, and the owner membership in one transaction,
    /// returning both. Called on first verified sign-in.
    /// </summary>
    Task<(User User, Household Household)> CreateUserWithHouseholdAsync(
        string normalizedEmail, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Records a successful sign-in time on the user.</summary>
    Task TouchLastSignInAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default);

    // --- Sessions ---

    /// <summary>Inserts a new session (only its token hash is persisted).</summary>
    Task AddSessionAsync(UserSession session, CancellationToken cancellationToken = default);

    /// <summary>Finds a session by its token hash, or null.</summary>
    Task<UserSession?> FindSessionByHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>Revokes a session at <paramref name="revokedAt"/> (sign-out / rotation).</summary>
    Task RevokeSessionAsync(UserSession session, DateTimeOffset revokedAt, CancellationToken cancellationToken = default);
}
