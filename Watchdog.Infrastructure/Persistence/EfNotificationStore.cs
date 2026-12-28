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
            existing.PushAlertsEnabled = preference.PushAlertsEnabled;
            existing.QuietHoursStart = preference.QuietHoursStart;
            existing.QuietHoursEnd = preference.QuietHoursEnd;
            existing.QuietHoursTimeZone = preference.QuietHoursTimeZone;
            existing.MinEventTypesCsv = preference.MinEventTypesCsv;
            existing.DeviceOfflineAlertsEnabled = preference.DeviceOfflineAlertsEnabled;
            existing.LowBatteryThreshold = preference.LowBatteryThreshold;
            existing.PoorSignalAlertsEnabled = preference.PoorSignalAlertsEnabled;
            existing.ReminderIntervalMinutes = preference.ReminderIntervalMinutes;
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

    public async Task<IReadOnlyList<string>> GetAlertRecipientEmailsAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        var rows = await (
            from m in _db.HouseholdMembers.AsNoTracking()
            where m.HouseholdId == householdId && m.RevokedAt == null
                && (m.Role == HouseholdRole.Owner
                    || (m.Role == HouseholdRole.Caregiver && m.CanReceiveAlerts))
            join u in _db.Users.AsNoTracking() on m.UserId equals u.Id
            select new { m.Role, u.Email }).ToListAsync(cancellationToken);
        return rows.OrderBy(r => r.Role).Select(r => r.Email).Distinct().ToList();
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

    // --- Snooze controls ---

    public async Task<IReadOnlyList<NotificationSnooze>> GetSnoozesActiveAtAsync(
        Guid householdId, DateTimeOffset instant, CancellationToken cancellationToken = default)
    {
        // Compare in memory: the SQLite test provider cannot compare
        // DateTimeOffset in SQL, and a household's snooze rows are few.
        var rows = await _db.NotificationSnoozes
            .AsNoTracking()
            .Where(x => x.HouseholdId == householdId)
            .ToListAsync(cancellationToken);
        return rows.Where(x => x.IsActiveAt(instant)).ToList();
    }

    public async Task<bool> SetSnoozeAsync(
        NotificationSnooze snooze, CancellationToken cancellationToken = default)
    {
        if (snooze.DeviceId is { } deviceId
            && !await _db.Devices.AnyAsync(
                d => d.Id == deviceId && d.HouseholdId == snooze.HouseholdId, cancellationToken))
        {
            return false; // device not owned by this household
        }
        // Replace any active snooze for the same scope so extending/replacing a
        // snooze never stacks windows.
        var rows = await _db.NotificationSnoozes
            .Where(x => x.HouseholdId == snooze.HouseholdId && x.DeviceId == snooze.DeviceId)
            .ToListAsync(cancellationToken);
        foreach (var row in rows.Where(x => x.IsActiveAt(snooze.StartsAt)))
        {
            row.CancelledAt = snooze.StartsAt;
        }
        _db.NotificationSnoozes.Add(snooze);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> CancelSnoozeAsync(
        Guid householdId, Guid? deviceId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var rows = await _db.NotificationSnoozes
            .Where(x => x.HouseholdId == householdId && x.DeviceId == deviceId)
            .ToListAsync(cancellationToken);
        var active = rows.Where(x => x.IsActiveAt(now)).ToList();
        foreach (var row in active)
        {
            row.CancelledAt = now;
        }
        if (active.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        return active.Count > 0;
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

        var wiredIds = (await _db.Devices
            .Where(d => d.HouseholdId == householdId)
            .Select(d => new { d.Id, d.PowerType, d.ManualPowerType })
            .ToListAsync(cancellationToken))
            .Where(d => (d.ManualPowerType ?? d.PowerType) == PowerType.LinePowered)
            .Select(d => d.Id).ToHashSet();
        var result = rows
            .Where(r => !(r.Kind == HealthConditionKind.LowBattery && wiredIds.Contains(r.DeviceId)))
            .Select(r => new HealthAttention(r.DeviceId, r.DeviceName, r.Kind, r.Since, r.LastSampleAt))
            .ToList();

        // Derived fallback: a device whose latest honest sample is poor-signal /
        // offline / low-battery surfaces even when no condition row exists yet
        // (e.g. samples recorded while alert toggles were off, before tracking
        // was decoupled from delivery preferences). Quiet hours and suppression
        // never hide attention.
        var pref = await GetPreferenceAsync(householdId, cancellationToken);
        var threshold = pref?.LowBatteryThreshold ?? 20;
        var devices = await _db.Devices
            .Where(d => d.HouseholdId == householdId && d.RemovedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var d in devices)
        {
            var samples = await _db.HealthSamples
                .Where(x => x.DeviceId == d.Id)
                .Select(x => new HealthSampleRow(x.SampledAt, x.OnlineState, x.BatteryPercent, x.SignalStrength))
                .ToListAsync(cancellationToken);
            var ordered = samples.OrderBy(x => x.SampledAt).ToList();
            void Derive(HealthConditionKind kind, Func<HealthSampleRow, bool?> satisfies)
            {
                if (result.Any(r => r.DeviceId == d.Id && r.Kind == kind)) return;
                DateTimeOffset? since = null; DateTimeOffset? last = null;
                for (var i = ordered.Count - 1; i >= 0; i--)
                {
                    var v = satisfies(ordered[i]);
                    if (v is null) continue;
                    if (v == false) break;
                    since = ordered[i].SampledAt; last ??= ordered[i].SampledAt;
                }
                if (since is not null)
                    result.Add(new HealthAttention(d.Id, d.Name, kind, since.Value, last!.Value));
            }
            Derive(HealthConditionKind.Offline, x => !x.OnlineState);
            if (d.EffectivePowerType != PowerType.LinePowered)
                Derive(HealthConditionKind.LowBattery, x => x.BatteryPercent is int b ? b <= threshold : null);
            Derive(HealthConditionKind.PoorSignal, x => string.IsNullOrWhiteSpace(x.SignalStrength) ? null : HealthGuardian.IsPoorSignal(x.SignalStrength));
        }

        return result.OrderByDescending(r => r.Since).ToList();
    }

    // --- Web Push ---

    public async Task UpsertPushSubscriptionAsync(
        PushSubscription subscription, CancellationToken cancellationToken = default)
    {
        var existing = await _db.PushSubscriptions
            .FirstOrDefaultAsync(x => x.Endpoint == subscription.Endpoint, cancellationToken);
        if (existing is null)
        {
            _db.PushSubscriptions.Add(subscription);
        }
        else
        {
            // Same browser re-subscribing (possibly after signing in as another
            // household): move it to the current household/user, refresh keys.
            existing.HouseholdId = subscription.HouseholdId;
            existing.UserId = subscription.UserId;
            existing.P256dh = subscription.P256dh;
            existing.Auth = subscription.Auth;
            existing.UpdatedAt = subscription.UpdatedAt;
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeletePushSubscriptionAsync(
        Guid householdId, string endpoint, CancellationToken cancellationToken = default)
    {
        var existing = await _db.PushSubscriptions
            .FirstOrDefaultAsync(x => x.HouseholdId == householdId && x.Endpoint == endpoint, cancellationToken);
        if (existing is null) return false;
        _db.PushSubscriptions.Remove(existing);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<PushSubscription>> GetPushSubscriptionsAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        // Only owner devices and caregivers the owner enabled alert delivery
        // for. Revoked caregivers stop receiving push immediately.
        var allowedUserIds = await _db.HouseholdMembers.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.RevokedAt == null
                && (m.Role == HouseholdRole.Owner
                    || (m.Role == HouseholdRole.Caregiver && m.CanReceiveAlerts)))
            .Select(m => m.UserId).ToListAsync(cancellationToken);
        return await _db.PushSubscriptions
            .Where(x => x.HouseholdId == householdId && allowedUserIds.Contains(x.UserId))
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> TryCreatePushDeliveryAsync(
        PushDelivery delivery, CancellationToken cancellationToken = default)
    {
        _db.PushDeliveries.Add(delivery);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            _db.Entry(delivery).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<IReadOnlyList<PushDelivery>> GetDuePushDeliveriesAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        var pending = await _db.PushDeliveries
            .Include(x => x.Subscription)
            .Where(x => x.Status == PushDeliveryStatus.Pending)
            .ToListAsync(cancellationToken);
        return pending
            .Where(x => x.NextAttemptAt == null || x.NextAttemptAt <= now)
            .OrderBy(x => x.CreatedAt)
            .Take(batchSize)
            .ToList();
    }

    public async Task SavePushDeliveryAsync(
        PushDelivery delivery, CancellationToken cancellationToken = default)
    {
        _db.PushDeliveries.Update(delivery);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<PushDelivery?> GetLatestPushDeliveryAsync(
        Guid householdId, string dedupePrefix, CancellationToken cancellationToken = default)
    {
        var rows = await _db.PushDeliveries.AsNoTracking()
            .Where(x => x.HouseholdId == householdId && x.DedupeKey.StartsWith(dedupePrefix))
            .ToListAsync(cancellationToken);
        return rows.OrderByDescending(x => x.CreatedAt).FirstOrDefault();
    }

    public async Task DeletePushSubscriptionByIdAsync(
        Guid subscriptionId, CancellationToken cancellationToken = default)
    {
        var existing = await _db.PushSubscriptions
            .FirstOrDefaultAsync(x => x.Id == subscriptionId, cancellationToken);
        if (existing is null) return;
        _db.PushSubscriptions.Remove(existing);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private sealed record HealthSampleRow(
        DateTimeOffset SampledAt, bool OnlineState, int? BatteryPercent, string? SignalStrength);
}
