using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Webhooks;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IWebhookStore"/>. Inserts rely on the
/// UNIQUE indexes (provider_event_id, alerts.webhook_event_id) for idempotency;
/// a unique violation is caught and reported as "already existed" rather than
/// thrown. The catch branches so it works for BOTH Npgsql (unique_violation,
/// SQLSTATE 23505) and SQLite (constraint failure, SQLite error 19/2067).
/// </summary>
public sealed class EfWebhookStore : IWebhookStore
{
    private readonly WatchdogDbContext _db;

    public EfWebhookStore(WatchdogDbContext db) => _db = db;

    public async Task<bool> TryInsertEventAsync(
        WebhookEvent webhookEvent, CancellationToken cancellationToken = default)
    {
        _db.WebhookEvents.Add(webhookEvent);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Duplicate delivery: another row already owns this provider_event_id.
            // Detach so the context stays usable and report "not inserted".
            _db.Entry(webhookEvent).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<Device?> FindDeviceByRingIdAsync(
        Guid householdId, string ringDeviceId, CancellationToken cancellationToken = default)
    {
        return await _db.Devices
            .FirstOrDefaultAsync(
                d => d.HouseholdId == householdId && d.RingDeviceId == ringDeviceId,
                cancellationToken);
    }

    public void AddHealthSample(HealthSample sample) => _db.HealthSamples.Add(sample);

    public async Task<bool> TryInsertAlertAsync(Alert alert, CancellationToken cancellationToken = default)
    {
        _db.Alerts.Add(alert);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            _db.Entry(alert).State = EntityState.Detached;
            return false;
        }
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _db.SaveChangesAsync(cancellationToken);

    /// <summary>
    /// True when the failure is a unique-constraint violation. Works across
    /// providers by inspecting the inner exception without a hard dependency on
    /// a specific provider type:
    ///   - PostgreSQL/Npgsql: PostgresException with SqlState "23505".
    ///   - SQLite: SqliteException with error code 19 (constraint) / 2067
    ///     (constraint unique).
    /// </summary>
    private static bool IsUniqueViolation(DbUpdateException ex)
    {
        var inner = ex.InnerException;
        if (inner is null)
        {
            return false;
        }

        var typeName = inner.GetType().FullName ?? string.Empty;

        // Npgsql: Npgsql.PostgresException with a SqlState property == "23505".
        if (typeName.Contains("PostgresException", StringComparison.Ordinal))
        {
            var sqlState = inner.GetType().GetProperty("SqlState")?.GetValue(inner) as string;
            return sqlState == "23505";
        }

        // SQLite: Microsoft.Data.Sqlite.SqliteException with SqliteErrorCode 19
        // (SQLITE_CONSTRAINT) or extended code 2067 (SQLITE_CONSTRAINT_UNIQUE).
        if (typeName.Contains("SqliteException", StringComparison.Ordinal))
        {
            var code = inner.GetType().GetProperty("SqliteErrorCode")?.GetValue(inner) as int?;
            var extended = inner.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(inner) as int?;
            return code == 19 || extended == 2067;
        }

        return false;
    }
}
