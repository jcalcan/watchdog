using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of <see cref="INotificationStore"/>. Every query is
/// scoped by household_id; cross-household access is a security bug. The due-row
/// scan compares timestamps in memory because the SQLite test provider cannot
/// compare a DateTimeOffset in SQL; the pending set is small.
/// </summary>
public sealed class EfNotificationStore : INotificationStore
{
    private readonly WatchdogDbContext _db;

    public EfNotificationStore(WatchdogDbContext db) => _db = db;

    public Task<NotificationPreference?> GetPreferenceAsync(
        Guid householdId, CancellationToken cancellationToken = default) =>
        _db.NotificationPreferences
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.HouseholdId == householdId, cancellationToken);

    public async Task UpsertPreferenceAsync(
        NotificationPreference preference, CancellationToken cancellationToken = default)
    {
        var existing = await _db.NotificationPreferences
            .FirstOrDefaultAsync(p => p.HouseholdId == preference.HouseholdId, cancellationToken);
        if (existing is null)
        {
            _db.NotificationPreferences.Add(preference);
        }
        else
        {
            existing.EmailAlertsEnabled = preference.EmailAlertsEnabled;
            existing.QuietHoursStart = preference.QuietHoursStart;
            existing.QuietHoursEnd = preference.QuietHoursEnd;
            existing.QuietHoursTimeZone = preference.QuietHoursTimeZone;
            existing.MinEventTypesCsv = preference.MinEventTypesCsv;
            existing.UpdatedAt = preference.UpdatedAt;
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> GetMutedDeviceIdsAsync(
        Guid householdId, CancellationToken cancellationToken = default) =>
        await _db.DeviceMutes
            .Where(m => m.HouseholdId == householdId)
            .Select(m => m.DeviceId)
            .ToListAsync(cancellationToken);

    public async Task SetMutedDevicesAsync(
        Guid householdId, IReadOnlyList<Guid> deviceIds, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var desired = deviceIds.Distinct().ToHashSet();
        var current = await _db.DeviceMutes.Where(m => m.HouseholdId == householdId).ToListAsync(cancellationToken);

        // Remove mutes no longer wanted.
        foreach (var mute in current.Where(m => !desired.Contains(m.DeviceId)))
        {
            _db.DeviceMutes.Remove(mute);
        }
        // Add newly wanted mutes (only for devices that belong to this household).
        var currentIds = current.Select(m => m.DeviceId).ToHashSet();
        var toAdd = desired.Where(id => !currentIds.Contains(id)).ToList();
        if (toAdd.Count > 0)
        {
            var ownedIds = await _db.Devices
                .Where(d => d.HouseholdId == householdId && toAdd.Contains(d.Id))
                .Select(d => d.Id)
                .ToListAsync(cancellationToken);
            foreach (var id in ownedIds)
            {
                _db.DeviceMutes.Add(new DeviceMute
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    DeviceId = id,
                    CreatedAt = now,
                });
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryCreatePendingNotificationAsync(
        IncidentNotification notification, CancellationToken cancellationToken = default)
    {
        _db.IncidentNotifications.Add(notification);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            _db.Entry(notification).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<IReadOnlyList<IncidentNotification>> GetDueNotificationsAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        var windowEnd = now - NotificationService.CollectionWindow;
        var pending = await _db.IncidentNotifications
            .Where(n => n.Status == IncidentNotificationStatus.Pending)
            .ToListAsync(cancellationToken);

        return pending
            .Where(n => n.FirstEventAt <= windowEnd)               // collection window elapsed
            .Where(n => n.NextAttemptAt == null || n.NextAttemptAt <= now) // backoff elapsed
            .OrderBy(n => n.FirstEventAt)
            .Take(batchSize)
            .ToList();
    }

    public async Task<IReadOnlyList<NotificationAlert>> GetGroupAlertsAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var rows = await (
            from a in _db.Alerts
            where a.HouseholdId == householdId && a.GroupId == groupId
            join d in _db.Devices on a.DeviceId equals d.Id into dj
            from d in dj.DefaultIfEmpty()
            join e in _db.WebhookEvents on a.WebhookEventId equals e.Id into ej
            from e in ej.DefaultIfEmpty()
            select new
            {
                a.Id,
                a.GroupId,
                a.DeviceId,
                DeviceName = d != null ? d.Name : "Unknown device",
                EventType = e != null ? e.EventType : (a.ReasonCodes ?? string.Empty),
                SubType = e != null ? e.SubType : null,
                a.CreatedAt,
            }).ToListAsync(cancellationToken);

        return rows
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new NotificationAlert(
                r.Id, r.GroupId, r.DeviceId, r.DeviceName, r.EventType, r.SubType, r.CreatedAt))
            .ToList();
    }

    public async Task SaveNotificationAsync(
        IncidentNotification notification, CancellationToken cancellationToken = default)
    {
        _db.IncidentNotifications.Update(notification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<string?> GetOwnerEmailAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        return await (
            from m in _db.HouseholdMembers
            where m.HouseholdId == householdId && m.Role == HouseholdRole.Owner
            join u in _db.Users on m.UserId equals u.Id
            select u.Email).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IncidentNotification>> GetRecentNotificationsAsync(
        Guid householdId, int limit, CancellationToken cancellationToken = default)
    {
        var rows = await _db.IncidentNotifications
            .AsNoTracking()
            .Where(n => n.HouseholdId == householdId)
            .ToListAsync(cancellationToken);
        return rows
            .OrderByDescending(n => n.FirstEventAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToList();
    }

    // --- Health Guardian ---

    public async Task<IReadOnlyList<DeviceHealthCondition>> GetDeviceConditionsAsync(
        Guid deviceId, CancellationToken cancellationToken = default) =>
        await _db.DeviceHealthConditions
            .Where(c => c.DeviceId == deviceId)
            .ToListAsync(cancellationToken);

    public async Task UpsertConditionAsync(
        DeviceHealthCondition condition, CancellationToken cancellationToken = default)
    {
        var tracked = _db.ChangeTracker.Entries<DeviceHealthCondition>()
            .Any(e => e.Entity.Id == condition.Id);
        var exists = tracked || await _db.DeviceHealthConditions.AnyAsync(c => c.Id == condition.Id, cancellationToken);
        if (!exists)
        {
            _db.DeviceHealthConditions.Add(condition);
        }
        else if (!tracked)
        {
            _db.DeviceHealthConditions.Update(condition);
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryEnqueueHealthNotificationAsync(
        HealthNotification notification, CancellationToken cancellationToken = default)
    {
        _db.HealthNotifications.Add(notification);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            _db.Entry(notification).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<IReadOnlyList<HealthNotification>> GetDueHealthNotificationsAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        var pending = await _db.HealthNotifications
            .Where(n => n.Status == HealthNotificationStatus.Pending)
            .ToListAsync(cancellationToken);
        return pending
            .Where(n => n.NextAttemptAt == null || n.NextAttemptAt <= now)
            .OrderBy(n => n.OccurredAt)
            .Take(batchSize)
            .ToList();
    }

    public async Task SaveHealthNotificationAsync(
        HealthNotification notification, CancellationToken cancellationToken = default)
    {
        _db.HealthNotifications.Update(notification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<string?> GetDeviceNameAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        await _db.Devices.Where(d => d.Id == deviceId).Select(d => d.Name).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<DeviceHealthCondition>> GetActiveConditionsAsync(
        Guid householdId, CancellationToken cancellationToken = default) =>
        await _db.DeviceHealthConditions
            .Where(c => c.HouseholdId == householdId && c.Active)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetHouseholdsWithActiveConditionsAsync(
        CancellationToken cancellationToken = default) =>
        await _db.DeviceHealthConditions
            .Where(c => c.Active)
            .Select(c => c.HouseholdId)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HealthAttention>> GetHealthAttentionAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        var rows = await (
            from c in _db.DeviceHealthConditions
            where c.HouseholdId == householdId && c.Active
            join d in _db.Devices on c.DeviceId equals d.Id into dj
            from d in dj.DefaultIfEmpty()
            select new
            {
                c.DeviceId,
                DeviceName = d != null ? d.Name : "Unknown device",
                c.Kind,
                c.Since,
                c.LastSampleAt,
            }).ToListAsync(cancellationToken);

        return rows
            .OrderByDescending(r => r.Since)
            .Select(r => new HealthAttention(r.DeviceId, r.DeviceName, r.Kind, r.Since, r.LastSampleAt))
            .ToList();
    }
}
