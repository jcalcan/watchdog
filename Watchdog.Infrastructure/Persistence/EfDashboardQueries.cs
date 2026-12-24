using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core read model for the dashboard. Every query filters by household_id so
/// no household can ever see another household's data.
/// </summary>
public sealed class EfDashboardQueries : IDashboardQueries
{
    private readonly WatchdogDbContext _db;

    public EfDashboardQueries(WatchdogDbContext db) => _db = db;

    public async Task<IReadOnlyList<DeviceView>> GetDevicesAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        var devices = await _db.Devices
            .Where(d => d.HouseholdId == householdId)
            .OrderBy(d => d.Name)
            .ToListAsync(cancellationToken);

        // Active tracked conditions + preference threshold, for attention badges.
        // Badges surface regardless of quiet hours/mutes/alert toggles.
        var activeConditions = await _db.DeviceHealthConditions
            .Where(c => c.HouseholdId == householdId && c.Active)
            .ToListAsync(cancellationToken);
        var pref = await _db.NotificationPreferences
            .FirstOrDefaultAsync(p => p.HouseholdId == householdId, cancellationToken);
        var lowBatteryThreshold = pref?.LowBatteryThreshold ?? 20;

        var views = new List<DeviceView>(devices.Count);
        foreach (var d in devices)
        {
            // Materialize this device's samples once (small, 7-day retention) and
            // compute the latest readings client-side: the SQLite test provider
            // cannot ORDER BY a DateTimeOffset; Postgres would order server-side.
            var samples = await _db.HealthSamples
                .Where(s => s.DeviceId == d.Id)
                .Select(s => new { s.SampledAt, s.OnlineState, s.BatteryPercent, s.SignalStrength })
                .ToListAsync(cancellationToken);

            // Latest battery: newest sample that actually reported a battery value.
            var latestBattery = samples
                .Where(s => s.BatteryPercent != null)
                .OrderByDescending(s => s.SampledAt)
                .Select(s => s.BatteryPercent)
                .FirstOrDefault();

            // Latest signal + sampled_at: the newest sample overall (null if none).
            var newest = samples.OrderByDescending(s => s.SampledAt).FirstOrDefault();

            views.Add(new DeviceView(
                d.Id, d.RingDeviceId, d.Name, d.Kind, d.EffectivePowerType,
                d.PowerType, d.ManualPowerType,
                d.LastOnlineState, d.LastSeenAt, latestBattery, d.RemovedAt,
                newest?.SignalStrength, newest?.SampledAt,
                BuildAttention(d, samples.Select(x => new SampleRow(
                    x.SampledAt, x.OnlineState, x.BatteryPercent, x.SignalStrength, string.Empty)).ToList(),
                    activeConditions.Where(c => c.DeviceId == d.Id).ToList(),
                    lowBatteryThreshold)));
        }

        return views;
    }


    /// <summary>
    /// Attention badges for one device: tracked active conditions UNION conditions
    /// derived from the latest honest samples. The derived half covers rows that
    /// predate tracking (e.g. poor signal while alerts were off) so the badge
    /// shows immediately, with Since = start of the trailing run of samples
    /// satisfying the condition.
    /// </summary>
    public async Task<bool> SetManualPowerTypeAsync(
        Guid householdId, Guid deviceId, PowerType? manualPowerType,
        CancellationToken cancellationToken = default)
    {
        var device = await _db.Devices.FirstOrDefaultAsync(
            d => d.Id == deviceId && d.HouseholdId == householdId, cancellationToken);
        if (device is null) return false;
        device.ManualPowerType = manualPowerType;
        // A wired device cannot be low-battery: resolve any stale condition
        // silently (no "battery recovered" alert for a setting change).
        if (device.EffectivePowerType == PowerType.LinePowered)
        {
            var stale = await _db.DeviceHealthConditions
                .Where(c => c.HouseholdId == householdId && c.DeviceId == deviceId
                    && c.Kind == HealthConditionKind.LowBattery && c.Active)
                .ToListAsync(cancellationToken);
            foreach (var c in stale)
            {
                c.Active = false;
                c.ResolvedAt = DateTimeOffset.UtcNow;
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static IReadOnlyList<DeviceAttentionView> BuildAttention(
        Device device,
        List<SampleRow> samples,
        List<DeviceHealthCondition> active,
        int lowBatteryThreshold)
    {
        var byKind = new Dictionary<HealthConditionKind, DeviceAttentionView>();
        foreach (var c in active)
        {
            if (c.Kind == HealthConditionKind.LowBattery
                && device.EffectivePowerType == PowerType.LinePowered) continue;
            byKind[c.Kind] = new DeviceAttentionView(
                c.Kind.ToString(), HealthGuardian.KindLabel(c.Kind), c.Since, c.LastSampleAt);
        }

        var ordered = samples.OrderBy(x => x.SampledAt).ToList();
        void Derive(HealthConditionKind kind, Func<SampleRow, bool?> satisfies)
        {
            // Walk newest-first over samples that carry this signal; stop at the
            // first sample that honestly does not satisfy the condition.
            DateTimeOffset? since = null;
            DateTimeOffset? last = null;
            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                var v = satisfies(ordered[i]);
                if (v is null) continue;
                if (v == false) break;
                since = ordered[i].SampledAt;
                last ??= ordered[i].SampledAt;
            }
            if (since is not null && !byKind.ContainsKey(kind))
            {
                byKind[kind] = new DeviceAttentionView(
                    kind.ToString(), HealthGuardian.KindLabel(kind), since.Value, last!.Value);
            }
        }

        Derive(HealthConditionKind.Offline, x => !x.OnlineState);
        if (device.EffectivePowerType != PowerType.LinePowered)
            Derive(HealthConditionKind.LowBattery,
                x => x.BatteryPercent is { } b ? b <= lowBatteryThreshold : null);
        Derive(HealthConditionKind.PoorSignal,
            x => string.IsNullOrWhiteSpace(x.SignalStrength) ? null : HealthGuardian.IsPoorSignal(x.SignalStrength));

        if (device.RemovedAt is not null)
        {
            return Array.Empty<DeviceAttentionView>();
        }
        return byKind.Values.OrderBy(a => a.Since).ToList();
    }

    public async Task<AlertPage> GetAlertsAsync(
        Guid householdId, int limit, string? cursor, CancellationToken cancellationToken = default)
    {
        var pageSize = Math.Clamp(limit, 1, DashboardLimits.MaxAlerts);

        // Join alert -> device to surface the device NAME (never the Ring device
        // id). Scoped strictly to the household. Materialize then order in memory:
        // the SQLite test provider cannot ORDER BY a DateTimeOffset in SQL, and a
        // household's alert set is bounded.
        var rows = await (
            from a in _db.Alerts
            where a.HouseholdId == householdId
            join d in _db.Devices on a.DeviceId equals d.Id into dj
            from d in dj.DefaultIfEmpty()
            join e in _db.WebhookEvents on a.WebhookEventId equals e.Id into ej
            from e in ej.DefaultIfEmpty()
            select new
            {
                a.Id,
                DeviceName = d != null ? d.Name : "Unknown device",
                EventType = e != null ? e.EventType : (a.ReasonCodes ?? string.Empty),
                SubType = e != null ? e.SubType : null,
                EventTimeUtc = e != null ? e.EventTimeUtc : null,
                a.CreatedAt,
                a.GroupId,
            }).ToListAsync(cancellationToken);

        // Newest first; (CreatedAt desc, Id desc) is a stable total order.
        var ordered = rows
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .ToList();

        // Cursor = the last (CreatedAt, Id) returned; skip past it for the next page.
        if (TryDecodeAlertCursor(cursor, out var afterTicks, out var afterId))
        {
            var afterCreated = new DateTimeOffset(afterTicks, TimeSpan.Zero);
            ordered = ordered
                .Where(r => r.CreatedAt < afterCreated
                    || (r.CreatedAt == afterCreated && r.Id.CompareTo(afterId) < 0))
                .ToList();
        }

        var page = ordered.Take(pageSize).ToList();
        var views = page
            .Select(r => new AlertView(
                r.Id, r.DeviceName, r.EventType, r.SubType, r.EventTimeUtc, r.CreatedAt,
                // An empty group id (pre-grouping rows) is NOT a real incident:
                // surface each such alert as its own singleton group (its own id),
                // so legacy rows never collapse into one bogus incident.
                r.GroupId == Guid.Empty ? r.Id : r.GroupId))
            .ToList();

        // Emit a next cursor only when a full page was returned AND more remain.
        string? nextCursor = null;
        if (page.Count == pageSize && ordered.Count > pageSize)
        {
            var last = page[^1];
            nextCursor = EncodeAlertCursor(last.CreatedAt, last.Id);
        }

        return new AlertPage(views, nextCursor);
    }

    /// <summary>Opaque cursor: base64url of "{utcTicks}:{guid}". Carries no secret.</summary>
    private static string EncodeAlertCursor(DateTimeOffset createdAt, Guid id)
    {
        var raw = $"{createdAt.UtcTicks}:{id:N}";
        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static bool TryDecodeAlertCursor(string? cursor, out long ticks, out Guid id)
    {
        ticks = 0;
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var parts = raw.Split(':', 2);
            return parts.Length == 2
                && long.TryParse(parts[0], out ticks)
                && Guid.TryParseExact(parts[1], "N", out id);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<HealthSampleView>?> GetDeviceHealthAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        ValidateRange(from, to);

        // Confirm the device belongs to the household before returning any samples.
        if (!await OwnsDeviceAsync(householdId, deviceId, cancellationToken))
        {
            return null;
        }

        var rows = await LoadSamplesAsync(deviceId, from, to, cancellationToken);
        return rows
            .OrderBy(s => s.SampledAt)
            .Take(DashboardLimits.MaxPoints)
            .Select(s => new HealthSampleView(
                s.SampledAt, s.OnlineState, s.BatteryPercent, s.SignalStrength, s.Source.ToString()))
            .ToList();
    }

    public async Task<DeviceHealthHistory?> GetDeviceHistoryAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        ValidateRange(from, to);

        if (!await OwnsDeviceAsync(householdId, deviceId, cancellationToken))
        {
            return null;
        }

        var ordered = (await LoadSamplesAsync(deviceId, from, to, cancellationToken))
            .OrderBy(s => s.SampledAt)
            .Take(DashboardLimits.MaxPoints)
            .ToList();

        // Battery series excludes null points so the line is not broken by
        // line-powered / unreported readings.
        var battery = ordered
            .Where(s => s.BatteryPercent is not null)
            .Select(s => new BatteryPoint(s.SampledAt, s.BatteryPercent!.Value))
            .ToList();

        var online = ordered
            .Select(s => new OnlinePoint(s.SampledAt, s.OnlineState))
            .ToList();

        // Signal is rendered as a list, newest first. Battery/online stay
        // oldest first because they feed the time-series chart.
        var signal = ordered
            .Where(s => !string.IsNullOrEmpty(s.SignalStrength))
            .OrderByDescending(s => s.SampledAt)
            .Select(s => new SignalPoint(s.SampledAt, s.SignalStrength!))
            .ToList();

        return new DeviceHealthHistory(battery, online, signal);
    }

    public async Task<LinkStatusView> GetLinkStatusAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        // Project ONLY the fields the UI needs; never load/return account id,
        // tokens, nonce, scopes, or any secret.
        var link = await _db.RingAccountLinks
            .Where(l => l.HouseholdId == householdId)
            .Select(l => new
            {
                l.ClaimStatus,
                l.NeedsRelink,
                l.LinkedAt,
                l.UnlinkedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (link is null || link.UnlinkedAt is not null)
        {
            // No link, or it was unlinked -> unlinked.
            return new LinkStatusView(LinkStatus.Unlinked, LinkedAt: null, link?.UnlinkedAt);
        }
        if (link.NeedsRelink)
        {
            return new LinkStatusView(LinkStatus.NeedsRelink, link.LinkedAt, null);
        }

        var state = link.ClaimStatus == Watchdog.Core.Domain.ClaimStatus.Claimed
            ? LinkStatus.Claimed
            : LinkStatus.Awaiting;
        // LinkedAt is only meaningful once claimed.
        return new LinkStatusView(state, state == LinkStatus.Claimed ? link.LinkedAt : null, null);
    }

    public async Task<OnboardingStatusView> GetOnboardingStatusAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        var link = await GetLinkStatusAsync(householdId, cancellationToken);
        var deviceCount = await _db.Devices
            .CountAsync(d => d.HouseholdId == householdId && d.RemovedAt == null, cancellationToken);
        var pushCount = await _db.PushSubscriptions
            .CountAsync(x => x.HouseholdId == householdId, cancellationToken);
        // Materialize sent times client-side (SQLite cannot order DateTimeOffset).
        var testSent = await _db.PushDeliveries.AsNoTracking()
            .Where(x => x.HouseholdId == householdId
                && x.DedupeKey.StartsWith("test:")
                && x.Status == PushDeliveryStatus.Sent
                && x.SentAt != null)
            .Select(x => x.SentAt)
            .ToListAsync(cancellationToken);
        return new OnboardingStatusView(
            link.State, deviceCount, pushCount,
            testSent.Count == 0 ? null : testSent.Max());
    }


    // --- Incident Vault ---------------------------------------------------
    // Built entirely from existing rows (alerts, health conditions/notifications,
    // incident notifications, push deliveries); no extra table. Every query is
    // household-scoped and projects safe fields only: device NAMES, event
    // labels, timestamps, delivery status/reason. Never Ring ids or payloads.

    private sealed record VaultAlertRow(
        Guid Id, Guid DeviceId, string DeviceName, string EventType, string? SubType,
        DateTimeOffset? EventTimeUtc, DateTimeOffset CreatedAt, Guid GroupId)
    {
        /// <summary>Legacy empty-group alerts are singletons keyed by their own id.</summary>
        public Guid EffectiveGroupId => GroupId == Guid.Empty ? Id : GroupId;
    }

    private async Task<List<VaultAlertRow>> LoadVaultAlertsAsync(
        Guid householdId, CancellationToken cancellationToken)
    {
        var rows = await (
            from a in _db.Alerts
            where a.HouseholdId == householdId
            join d in _db.Devices on a.DeviceId equals d.Id into dj
            from d in dj.DefaultIfEmpty()
            join e in _db.WebhookEvents on a.WebhookEventId equals e.Id into ej
            from e in ej.DefaultIfEmpty()
            select new
            {
                a.Id, a.DeviceId,
                DeviceName = d != null ? d.Name : "Unknown device",
                EventType = e != null ? e.EventType : (a.ReasonCodes ?? string.Empty),
                SubType = e != null ? e.SubType : null,
                EventTimeUtc = e != null ? e.EventTimeUtc : null,
                a.CreatedAt, a.GroupId,
            }).ToListAsync(cancellationToken);
        return rows.Select(r => new VaultAlertRow(
            r.Id, r.DeviceId, r.DeviceName, r.EventType, r.SubType,
            r.EventTimeUtc, r.CreatedAt, r.GroupId)).ToList();
    }

    public async Task<IReadOnlyList<IncidentSummaryView>> GetIncidentsAsync(
        Guid householdId, IncidentFilter filter, CancellationToken cancellationToken = default)
    {
        var alerts = await LoadVaultAlertsAsync(householdId, cancellationToken);
        var notifications = await _db.IncidentNotifications
            .AsNoTracking().Where(n => n.HouseholdId == householdId)
            .ToListAsync(cancellationToken);
        var byGroup = notifications.GroupBy(n => n.GroupId)
            .ToDictionary(g => g.Key, g => g.First());

        var incidents = alerts
            .GroupBy(a => a.EffectiveGroupId)
            .Select(g => new
            {
                GroupId = g.Key,
                Alerts = g.OrderBy(a => a.CreatedAt).ToList(),
                StartedAt = g.Min(a => a.CreatedAt),
                EndedAt = g.Max(a => a.CreatedAt),
            })
            .Where(i => filter.DeviceId is null || i.Alerts.Any(a => a.DeviceId == filter.DeviceId))
            .Where(i => string.IsNullOrWhiteSpace(filter.EventType)
                || i.Alerts.Any(a => string.Equals(a.EventType, filter.EventType, StringComparison.OrdinalIgnoreCase)))
            .Where(i => filter.From is null || i.StartedAt >= filter.From.Value)
            .Where(i => filter.To is null || i.StartedAt <= filter.To.Value)
            .Where(i => MatchesSearch(i.Alerts, filter.Search))
            .OrderByDescending(i => i.EndedAt)
            .ThenByDescending(i => i.StartedAt)
            .Take(Math.Clamp(filter.Limit, 1, DashboardLimits.MaxIncidents))
            .Select(i =>
            {
                byGroup.TryGetValue(i.GroupId, out var n);
                return new IncidentSummaryView(
                    i.GroupId, i.StartedAt, i.EndedAt, i.Alerts.Count,
                    i.Alerts.Select(a => a.DeviceName).Distinct().ToList(),
                    i.Alerts.Select(a => a.EventType).Distinct().ToList(),
                    n?.Status.ToString().ToLowerInvariant(), n?.SuppressedReason);
            })
            .ToList();
        return incidents;
    }

    private static bool MatchesSearch(List<VaultAlertRow> alerts, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var q = search.Trim();
        return alerts.Any(a =>
            a.DeviceName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || a.EventType.Contains(q, StringComparison.OrdinalIgnoreCase)
            || NotificationService.EventLabel(a.EventType).Contains(q, StringComparison.OrdinalIgnoreCase)
            || (a.SubType?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    public async Task<IncidentDetailView?> GetIncidentDetailAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var alerts = (await LoadVaultAlertsAsync(householdId, cancellationToken))
            .Where(a => a.EffectiveGroupId == groupId)
            .OrderBy(a => a.CreatedAt)
            .ToList();
        if (alerts.Count == 0)
        {
            return null; // unknown group, or another household's incident
        }
        var started = alerts.Min(a => a.CreatedAt);
        var ended = alerts.Max(a => a.CreatedAt);
        var deviceIds = alerts.Select(a => a.DeviceId).Distinct().ToHashSet();
        var deviceNames = alerts.GroupBy(a => a.DeviceId)
            .ToDictionary(g => g.Key, g => g.First().DeviceName);

        var timeline = new List<IncidentTimelineEntry>();
        foreach (var a in alerts)
        {
            var label = NotificationService.EventLabel(a.EventType);
            timeline.Add(new IncidentTimelineEntry(
                a.EventTimeUtc ?? a.CreatedAt, "alert",
                string.IsNullOrWhiteSpace(a.SubType) ? label : $"{label} ({a.SubType})",
                null, a.DeviceName));
        }

        // Health conditions on the incident's devices overlapping the window.
        var conditions = await _db.DeviceHealthConditions
            .AsNoTracking()
            .Where(c => c.HouseholdId == householdId && deviceIds.Contains(c.DeviceId))
            .ToListAsync(cancellationToken);
        foreach (var c in conditions.Where(c =>
            c.Since <= ended && (c.ResolvedAt is null || c.ResolvedAt.Value >= started)))
        {
            var name = deviceNames.GetValueOrDefault(c.DeviceId, "Unknown device");
            timeline.Add(new IncidentTimelineEntry(
                c.Since, "health", $"{name}: {HealthGuardian.KindLabel(c.Kind)}",
                c.Active ? "Still active" : $"Resolved {c.ResolvedAt:yyyy-MM-dd HH:mm} UTC", name));
        }

        // Health notification delivery/suppression during the window.
        var healthNotes = await _db.HealthNotifications
            .AsNoTracking()
            .Where(n => n.HouseholdId == householdId && deviceIds.Contains(n.DeviceId))
            .ToListAsync(cancellationToken);
        foreach (var n in healthNotes.Where(n => n.OccurredAt >= started && n.OccurredAt <= ended))
        {
            var name = deviceNames.GetValueOrDefault(n.DeviceId, "Unknown device");
            timeline.Add(new IncidentTimelineEntry(
                n.OccurredAt, "health_delivery",
                HealthGuardian.Label(n.Transition, name,
                    n.Transition == HealthTransition.Recovered
                    && n.ConditionSince is { } since && n.OccurredAt >= since
                        ? n.OccurredAt - since
                        : null),
                DeliveryDetail(n.Status.ToString(), n.SuppressedReason, n.SentAt), name));
        }

        // Incident notification + push delivery history.
        var notification = await _db.IncidentNotifications
            .AsNoTracking()
            .FirstOrDefaultAsync(
                n => n.HouseholdId == householdId && n.GroupId == groupId, cancellationToken);
        if (notification is not null)
        {
            timeline.Add(new IncidentTimelineEntry(
                notification.SentAt ?? notification.FirstEventAt, "delivery",
                "Incident notification",
                DeliveryDetail(notification.Status.ToString(),
                    notification.SuppressedReason, notification.SentAt),
                null));
        }
        var pushKey = $"incident:{groupId:N}";
        var pushes = await _db.PushDeliveries
            .AsNoTracking()
            .Where(x => x.HouseholdId == householdId && x.DedupeKey == pushKey)
            .ToListAsync(cancellationToken);
        foreach (var push in pushes)
        {
            timeline.Add(new IncidentTimelineEntry(
                push.SentAt ?? push.CreatedAt, "push", "Phone push",
                DeliveryDetail(push.Status.ToString(), null, push.SentAt), null));
        }

        // Project metadata in SQL: detail views must never materialize the
        // stored snapshot/clip bytes (bytea) just to render status.
        var mediaRows = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.GroupId == groupId)
            .Select(m => new
            {
                m.Id, m.Kind, m.Status, m.UnavailableReason, m.DeviceId,
                DeviceName = m.Device != null ? m.Device.Name : null,
                m.EventAt, m.ContentType, m.FileName, m.SizeBytes, m.Sha256,
                m.MediaTimestampAt, m.MediaDurationMs, m.AttemptCount,
                m.NextAttemptAt, m.FetchedAt, m.ExpiresAt,
            })
            .ToListAsync(cancellationToken);
        var media = mediaRows
            .OrderBy(m => m.EventAt).ThenBy(m => m.Kind)
            .Select(m => new IncidentMediaView(
                m.Id,
                m.Kind.ToString().ToLowerInvariant(),
                m.Status.ToString().ToLowerInvariant(),
                m.UnavailableReason,
                m.DeviceName ?? deviceNames.GetValueOrDefault(m.DeviceId, "Unknown device"),
                m.EventAt, m.ContentType, m.FileName, m.SizeBytes, m.Sha256,
                m.MediaTimestampAt, m.MediaDurationMs, m.AttemptCount,
                m.Status == IncidentMediaStatus.Pending ? m.NextAttemptAt : null,
                m.FetchedAt, m.ExpiresAt))
            .ToList();
        var hasCameraEvent = alerts.Any(a =>
            Watchdog.Core.Vault.IncidentMediaPolicy.IsCameraEvent(a.EventType, a.SubType));
        var mediaNote = !hasCameraEvent
            ? "Sensor-only incident: timeline only. Contact sensors have no camera, so there is no photo or video to attach."
            : media.Count == 0
                ? "Camera media was not captured for this incident yet. Use Fetch media to request the snapshot and clip from Ring."
                : media.Any(m => m.Status == "ready")
                    ? "Snapshot and clip are stored in Watchdog and included in the report package."
                    : media.Any(m => m.Status == "pending")
                        ? "Camera media is pending while Ring finishes recording and processing."
                        : "Camera media is unavailable for this incident. The reason is shown with each item.";

        return new IncidentDetailView(
            groupId, started, ended,
            alerts.Select(a => new AlertView(
                a.Id, a.DeviceName, a.EventType, a.SubType, a.EventTimeUtc, a.CreatedAt, groupId)).ToList(),
            timeline.OrderBy(t => t.At).ToList(),
            notification?.Status.ToString().ToLowerInvariant(),
            notification?.SuppressedReason,
            notification?.SentAt,
            mediaNote,
            media);
    }

    private static string DeliveryDetail(string status, string? reason, DateTimeOffset? sentAt) =>
        status.ToLowerInvariant() switch
        {
            "sent" => sentAt is { } at ? $"Sent {at:yyyy-MM-dd HH:mm} UTC" : "Sent",
            "suppressed" => $"Suppressed ({reason ?? "unspecified"})",
            "failed" => "Delivery failed",
            "pending" => "Pending delivery",
            "pruned" => "Subscription expired and was removed",
            var other => other,
        };

    private async Task<bool> OwnsDeviceAsync(Guid householdId, Guid deviceId, CancellationToken ct) =>
        await _db.Devices.AnyAsync(d => d.Id == deviceId && d.HouseholdId == householdId, ct);

    private async Task<List<SampleRow>> LoadSamplesAsync(
        Guid deviceId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        // Materialize then order/compare client-side: the SQLite test provider
        // cannot ORDER BY or compare DateTimeOffset in SQL. Per-device sample
        // volume is small (7-day retention), so this is cheap; Postgres would do
        // it server-side fine.
        var rows = await _db.HealthSamples
            .Where(s => s.DeviceId == deviceId)
            .Select(s => new SampleRow(s.SampledAt, s.OnlineState, s.BatteryPercent, s.SignalStrength, s.Source.ToString()))
            .ToListAsync(ct);

        return rows
            .Where(s => (from is null || s.SampledAt >= from.Value)
                     && (to is null || s.SampledAt <= to.Value))
            .ToList();
    }

    private static void ValidateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is not null && to is not null && from.Value > to.Value)
        {
            throw new InvalidTimeRangeException("'from' must not be after 'to'.");
        }
    }

    private sealed record SampleRow(
        DateTimeOffset SampledAt, bool OnlineState, int? BatteryPercent, string? SignalStrength, string Source);
}
