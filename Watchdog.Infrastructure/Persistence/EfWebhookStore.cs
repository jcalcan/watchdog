using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Vault;
using Watchdog.Core.Webhooks;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IWebhookStore"/>.
///
/// Ingest is transactional: the <see cref="WebhookEvent"/> and its
/// <see cref="WebhookOutbox"/> row are added and committed in one
/// <c>SaveChanges</c> (a single transaction), so a crash can never leave an
/// event without its outbox work. Both inserts rely on UNIQUE indexes
/// (provider_event_id, webhook_outbox.webhook_event_id); a unique violation is
/// caught and reported as "already existed" rather than thrown, so a duplicate
/// delivery is idempotent. The catch recognises BOTH Npgsql (SQLSTATE 23505)
/// and SQLite (error 19 / 2067).
/// </summary>
public sealed class EfWebhookStore : IWebhookStore
{
    private readonly WatchdogDbContext _db;
    private readonly IIncidentMediaStore? _media;
    public EfWebhookStore(WatchdogDbContext db, IIncidentMediaStore? media = null)
    {
        _db = db;
        _media = media;
    }

    public async Task<bool> TryIngestAsync(
        WebhookEvent webhookEvent, bool enqueueOutbox, CancellationToken cancellationToken = default)
    {
        WebhookOutbox? outbox = null;
        _db.WebhookEvents.Add(webhookEvent);
        if (enqueueOutbox)
        {
            outbox = new WebhookOutbox
            {
                Id = Guid.NewGuid(),
                WebhookEventId = webhookEvent.Id,
                CreatedAt = webhookEvent.ReceivedAt,
                ProcessedAt = null,
                Attempts = 0,
            };
            _db.WebhookOutbox.Add(outbox);
        }
        try
        {
            // One SaveChanges == one transaction: event (+ outbox, if enqueued)
            // commit together.
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Duplicate delivery: provider_event_id already exists. Nothing was
            // committed. Detach so the context stays usable.
            _db.Entry(webhookEvent).State = EntityState.Detached;
            if (outbox is not null)
            {
                _db.Entry(outbox).State = EntityState.Detached;
            }
            return false;
        }
    }

    public async Task<Guid?> FindHouseholdByRingAccountIdAsync(
        string ringAccountId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ringAccountId))
        {
            return null;
        }
        // Only a CLAIMED, non-unlinked link resolves a household. An unclaimed
        // link has no household yet, so its events are audited, not actioned.
        var link = await _db.RingAccountLinks
            .Where(l => l.RingAccountId == ringAccountId
                        && l.UnlinkedAt == null
                        && l.ClaimStatus == ClaimStatus.Claimed)
            .FirstOrDefaultAsync(cancellationToken);
        return link?.HouseholdId;
    }

    public async Task<IReadOnlyList<WebhookOutbox>> GetPendingOutboxAsync(
        int batchSize, CancellationToken cancellationToken = default)
    {
        // Filter server-side, then order by CreatedAt in memory. EF Core SQLite
        // (used by tests) cannot translate ORDER BY over DateTimeOffset; Npgsql
        // can, but ordering the small pending batch client-side is provider-
        // agnostic and the result is identical.
        var pending = await _db.WebhookOutbox
            .Where(o => o.ProcessedAt == null)
            .ToListAsync(cancellationToken);

        return pending
            .OrderBy(o => o.CreatedAt)
            .Take(batchSize)
            .ToList();
    }

    public async Task<WebhookEvent?> FindEventAsync(
        Guid webhookEventId, CancellationToken cancellationToken = default) =>
        await _db.WebhookEvents.FirstOrDefaultAsync(e => e.Id == webhookEventId, cancellationToken);

    public async Task<Device?> FindDeviceByRingIdAsync(
        Guid householdId, string ringDeviceId, CancellationToken cancellationToken = default) =>
        await _db.Devices.FirstOrDefaultAsync(
            d => d.HouseholdId == householdId && d.RingDeviceId == ringDeviceId, cancellationToken);

    public async Task<Device?> FindDeviceByIdAsync(
        Guid deviceId, CancellationToken cancellationToken = default) =>
        await _db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);

    public async Task RemoveIntegrationAsync(Guid householdId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var links = await _db.RingAccountLinks
            .Where(l => l.HouseholdId == householdId && l.UnlinkedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var link in links)
        {
            // Delete tokens and mark unlinked so health polling skips this link.
            link.EncryptedAccessToken = string.Empty;
            link.EncryptedRefreshToken = string.Empty;
            link.UnlinkedAt = now;
        }
        if (links.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task UpsertSubscriptionStateAsync(
        Guid householdId, string status, string? subType, string? planId, DateTimeOffset? expiresAt,
        CancellationToken cancellationToken = default)
    {
        var sub = await _db.Subscriptions.FirstOrDefaultAsync(s => s.HouseholdId == householdId, cancellationToken);
        if (sub is null)
        {
            sub = new Subscription
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                Plan = string.Empty,
            };
            _db.Subscriptions.Add(sub);
        }
        sub.Status = status;
        sub.SubType = subType;
        sub.PlanId = planId;
        sub.ExpiresAt = expiresAt;
        await _db.SaveChangesAsync(cancellationToken);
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

    public async Task<Guid?> FindGroupIdWithinWindowAsync(
        Guid householdId, DateTimeOffset createdAt, TimeSpan window, CancellationToken cancellationToken = default)
    {
        var lower = createdAt - window;
        var upper = createdAt + window;

        // Materialize this household's candidate alerts and pick the window
        // neighbor in memory: the SQLite test provider cannot ORDER BY / compare a
        // DateTimeOffset in SQL, and a household's recent alert set is small.
        // Exclude the EMPTY group id: pre-grouping rows all carried Guid.Empty and
        // must never attract a new alert into a shared bogus incident.
        var candidates = await _db.Alerts
            .Where(a => a.HouseholdId == householdId && a.GroupId != Guid.Empty)
            .Select(a => new { a.GroupId, a.CreatedAt })
            .ToListAsync(cancellationToken);

        return candidates
            .Where(a => a.CreatedAt >= lower && a.CreatedAt <= upper)
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.GroupId)           // deterministic tie-break
            .Select(a => (Guid?)a.GroupId)
            .FirstOrDefault();
    }

    public Task<Alert?> FindAlertByWebhookEventAsync(
        Guid webhookEventId, CancellationToken cancellationToken = default) =>
        _db.Alerts.FirstOrDefaultAsync(a => a.WebhookEventId == webhookEventId, cancellationToken);

    public Task EnsureIncidentMediaAsync(
        Guid householdId, Guid groupId, Guid alertId, Guid deviceId,
        string eventType, string? subType, DateTimeOffset eventAt,
        DateTimeOffset now, CancellationToken cancellationToken = default) =>
        _media?.EnsureForAlertAsync(
            householdId, groupId, alertId, deviceId, eventType, subType,
            eventAt, now, cancellationToken) ?? Task.CompletedTask;

    public async Task EnsureIncidentNotificationAsync(
        Guid householdId, Guid groupId, DateTimeOffset firstEventAt, CancellationToken cancellationToken = default)
    {
        var exists = await _db.IncidentNotifications.AnyAsync(n => n.GroupId == groupId, cancellationToken);
        if (exists)
        {
            return;
        }
        _db.IncidentNotifications.Add(new IncidentNotification
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            HouseholdId = householdId,
            FirstEventAt = firstEventAt,
            Status = IncidentNotificationStatus.Pending,
            AttemptCount = 0,
            CreatedAt = firstEventAt,
        });
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // A concurrent writer created it first; the UNIQUE group_id guarantees
            // one row. Detach our duplicate and treat as success.
            foreach (var entry in _db.ChangeTracker.Entries<IncidentNotification>()
                         .Where(e => e.State == EntityState.Added))
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    public async Task MarkOutboxProcessedAsync(
        WebhookOutbox outbox, DateTimeOffset processedAt, CancellationToken cancellationToken = default)
    {
        outbox.ProcessedAt = processedAt;
        var evt = await _db.WebhookEvents.FirstOrDefaultAsync(e => e.Id == outbox.WebhookEventId, cancellationToken);
        if (evt is not null)
        {
            evt.ProcessedAt = processedAt;
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordOutboxAttemptAsync(WebhookOutbox outbox, CancellationToken cancellationToken = default)
    {
        outbox.Attempts += 1;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _db.SaveChangesAsync(cancellationToken);

    /// <summary>
    /// True when the failure is a unique-constraint violation, across providers:
    ///   - PostgreSQL/Npgsql: PostgresException with SqlState "23505".
    ///   - SQLite: SqliteException with error code 19 / extended 2067.
    /// </summary>
    private static bool IsUniqueViolation(DbUpdateException ex)
    {
        var inner = ex.InnerException;
        if (inner is null)
        {
            return false;
        }
        var typeName = inner.GetType().FullName ?? string.Empty;
        if (typeName.Contains("PostgresException", StringComparison.Ordinal))
        {
            var sqlState = inner.GetType().GetProperty("SqlState")?.GetValue(inner) as string;
            return sqlState == "23505";
        }
        if (typeName.Contains("SqliteException", StringComparison.Ordinal))
        {
            var code = inner.GetType().GetProperty("SqliteErrorCode")?.GetValue(inner) as int?;
            var extended = inner.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(inner) as int?;
            return code == 19 || extended == 2067;
        }
        return false;
    }
}
