using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;
using Watchdog.Core.Vault;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF implementation of account export + self-service deletion. Every query
/// is household-scoped; export projections name safe fields explicitly so a
/// new secret column can never leak into an export by accident. Deletion runs
/// in one transaction and removes rows explicitly (not only via FK cascade)
/// so tables without a household FK (sessions, magic links, webhook rows)
/// are covered too.
/// </summary>
public sealed class EfAccountDataService : IAccountDataService
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);
    public const int MaxCodeAttempts = 5;
    public const int MaxCodesPerWindow = 5;
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(15);

    private readonly WatchdogDbContext _db;
    private readonly IEmailSender _email;
    private readonly IClock _clock;
    private readonly ILogger<EfAccountDataService> _logger;
    private readonly IVaultMediaObjectStore _objects;

    public EfAccountDataService(
        WatchdogDbContext db, IEmailSender email, IClock clock,
        ILogger<EfAccountDataService> logger,
        IVaultMediaObjectStore? objects = null)
    {
        _db = db;
        _email = email;
        _clock = clock;
        _logger = logger;
        _objects = objects ?? new DisabledVaultMediaObjectStore();
    }

    // --- Export -----------------------------------------------------------

    public async Task<AccountExportData?> GetExportAsync(
        Guid userId, Guid householdId, CancellationToken cancellationToken = default)
    {
        var member = await _db.HouseholdMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.HouseholdId == householdId)
            .Select(m => new { m.Role })
            .FirstOrDefaultAsync(cancellationToken);
        if (member is null)
        {
            return null;
        }

        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Email, u.CreatedAt, u.LastSignInAt })
            .FirstAsync(cancellationToken);
        var household = await _db.Households.AsNoTracking()
            .Where(h => h.Id == householdId)
            .Select(h => new { h.CreatedAt })
            .FirstAsync(cancellationToken);
        var link = (await _db.RingAccountLinks.AsNoTracking()
            .Where(l => l.HouseholdId == householdId)
            .Select(l => new { l.ClaimStatus, l.NeedsRelink, l.LinkedAt, l.UnlinkedAt })
            .ToListAsync(cancellationToken))
            .OrderByDescending(l => l.LinkedAt)
            .FirstOrDefault();
        var subscription = (await _db.Subscriptions.AsNoTracking()
            .Where(s => s.HouseholdId == householdId)
            .Select(s => new AccountExportSubscription(
                s.Plan, s.Status, s.PriceCents, s.FoundingOffer,
                s.CurrentPeriodEnd, s.ExpiresAt))
            .ToListAsync(cancellationToken))
            .OrderByDescending(s => s.CurrentPeriodEnd)
            .FirstOrDefault();

        var deviceRows = await _db.Devices.AsNoTracking()
            .Where(d => d.HouseholdId == householdId)
            .OrderBy(d => d.Name)
            .Select(d => new
            {
                d.Id, d.Name, d.Kind, d.PowerType, d.ManualPowerType,
                d.LastOnlineState, d.LastSeenAt, d.RemovedAt,
            })
            .ToListAsync(cancellationToken);
        var devices = deviceRows.Select(d => new AccountExportDevice(
            d.Id, d.Name, d.Kind, (d.ManualPowerType ?? d.PowerType).ToString(),
            d.ManualPowerType?.ToString(),
            d.LastOnlineState, d.LastSeenAt, d.RemovedAt)).ToList();
        var deviceNames = devices.ToDictionary(d => d.Id, d => d.Name);
        string NameOf(Guid deviceId) =>
            deviceNames.TryGetValue(deviceId, out var name) ? name : "Unknown device";

        var alertRows = await _db.Alerts.AsNoTracking()
            .Where(a => a.HouseholdId == householdId)
            .Join(_db.WebhookEvents.AsNoTracking(),
                a => a.WebhookEventId, e => e.Id,
                (a, e) => new
                {
                    a.Id, a.GroupId, a.DeviceId, e.EventType, e.SubType,
                    e.EventTimeUtc, a.CreatedAt, a.Score, a.ReasonCodes,
                    a.AcknowledgedAt,
                })
            .ToListAsync(cancellationToken);
        var alerts = alertRows.Select(a => new AccountExportAlert(
            a.Id,
            a.GroupId == Guid.Empty ? a.Id : a.GroupId,
            NameOf(a.DeviceId), a.EventType, a.SubType, a.EventTimeUtc,
            a.CreatedAt, a.Score, a.ReasonCodes, a.AcknowledgedAt))
            .OrderBy(a => a.CreatedAt).ToList();

        var incidentNotifications = await _db.IncidentNotifications.AsNoTracking()
            .Where(n => n.HouseholdId == householdId)
            .Select(n => new { n.GroupId, n.Status, n.SuppressedReason, n.SentAt })
            .ToListAsync(cancellationToken);
        var notificationByGroup = incidentNotifications.ToDictionary(n => n.GroupId);
        var incidents = alerts
            .GroupBy(a => a.GroupId)
            .Select(g =>
            {
                notificationByGroup.TryGetValue(g.Key, out var n);
                return new AccountExportIncident(
                    g.Key,
                    g.Min(a => a.CreatedAt), g.Max(a => a.CreatedAt), g.Count(),
                    g.Select(a => a.DeviceName).Distinct().ToList(),
                    g.Select(a => a.EventType).Distinct().ToList(),
                    n?.Status.ToString(), n?.SuppressedReason, n?.SentAt);
            })
            .OrderBy(i => i.StartedAt)
            .ToList();

        var deviceIds = devices.Select(d => d.Id).ToList();
        var sampleRows = await _db.HealthSamples.AsNoTracking()
            .Where(s => deviceIds.Contains(s.DeviceId))
            .Select(s => new
            {
                s.DeviceId, s.SampledAt, s.OnlineState, s.BatteryPercent,
                s.SignalStrength, s.Source, s.EventTimeUtc,
            })
            .ToListAsync(cancellationToken);
        var samples = sampleRows.Select(s => new AccountExportHealthSample(
            NameOf(s.DeviceId), s.SampledAt, s.OnlineState, s.BatteryPercent,
            s.SignalStrength, s.Source.ToString(), s.EventTimeUtc))
            .OrderBy(s => s.SampledAt).ToList();

        var conditionRows = await _db.DeviceHealthConditions.AsNoTracking()
            .Where(c => c.HouseholdId == householdId)
            .Select(c => new
            {
                c.DeviceId, c.Kind, c.Active, c.Since, c.LastSampleAt,
                c.LastNotifiedAt, c.ResolvedAt,
            })
            .ToListAsync(cancellationToken);
        var conditions = conditionRows.Select(c => new AccountExportHealthCondition(
            NameOf(c.DeviceId), c.Kind.ToString(), c.Active, c.Since,
            c.LastSampleAt, c.LastNotifiedAt, c.ResolvedAt))
            .OrderBy(c => c.Since).ToList();

        var healthNotificationRows = await _db.HealthNotifications.AsNoTracking()
            .Where(n => n.HouseholdId == householdId)
            .Select(n => new
            {
                n.DeviceId, n.Kind, n.Transition, n.OccurredAt, n.Status,
                n.SuppressedReason, n.SentAt, n.AttemptCount,
            })
            .ToListAsync(cancellationToken);
        var healthNotifications = healthNotificationRows
            .Select(n => new AccountExportHealthNotification(
                NameOf(n.DeviceId), n.Kind.ToString(), n.Transition.ToString(),
                n.OccurredAt, n.Status.ToString(), n.SuppressedReason,
                n.SentAt, n.AttemptCount)).OrderBy(n => n.OccurredAt).ToList();

        var preferenceRow = await _db.NotificationPreferences.AsNoTracking()
            .Where(p => p.HouseholdId == householdId)
            .Select(p => new
            {
                p.EmailAlertsEnabled, p.PushAlertsEnabled,
                p.QuietHoursStart, p.QuietHoursEnd, p.QuietHoursTimeZone,
                p.MinEventTypesCsv, p.DeviceOfflineAlertsEnabled,
                p.LowBatteryThreshold, p.PoorSignalAlertsEnabled,
                p.ReminderIntervalMinutes, p.UpdatedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);
        var preferences = preferenceRow is null
            ? null
            : new AccountExportPreferences(
                preferenceRow.EmailAlertsEnabled, preferenceRow.PushAlertsEnabled,
                preferenceRow.QuietHoursStart?.ToString("HH:mm"),
                preferenceRow.QuietHoursEnd?.ToString("HH:mm"),
                preferenceRow.QuietHoursTimeZone, preferenceRow.MinEventTypesCsv,
                preferenceRow.DeviceOfflineAlertsEnabled,
                preferenceRow.LowBatteryThreshold,
                preferenceRow.PoorSignalAlertsEnabled,
                preferenceRow.ReminderIntervalMinutes, preferenceRow.UpdatedAt);

        var mutedDeviceIds = await _db.DeviceMutes.AsNoTracking()
            .Where(m => m.HouseholdId == householdId)
            .Select(m => m.DeviceId)
            .ToListAsync(cancellationToken);

        var snoozeRows = await _db.NotificationSnoozes.AsNoTracking()
            .Where(s => s.HouseholdId == householdId)
            .Select(s => new { s.DeviceId, s.StartsAt, s.EndsAt, s.CreatedAt, s.CancelledAt })
            .ToListAsync(cancellationToken);
        var snoozes = snoozeRows.Select(s => new AccountExportSnooze(
            s.DeviceId == null ? null : NameOf(s.DeviceId.Value),
            s.StartsAt, s.EndsAt, s.CreatedAt, s.CancelledAt))
            .OrderBy(s => s.StartsAt).ToList();

        // Push subscriptions: count + creation times only. Endpoints and keys
        // are credentials for sending to that browser and never export.
        var pushCreatedAt = await _db.PushSubscriptions.AsNoTracking()
            .Where(p => p.HouseholdId == householdId)
            .Select(p => p.CreatedAt)
            .ToListAsync(cancellationToken);
        pushCreatedAt.Sort();

        var pushDeliveryRows = await _db.PushDeliveries.AsNoTracking()
            .Where(p => p.HouseholdId == householdId)
            .Select(p => new
            {
                p.Title, p.Body, p.Status, p.CreatedAt, p.SentAt, p.AttemptCount,
            })
            .ToListAsync(cancellationToken);
        var pushDeliveries = pushDeliveryRows.Select(p => new AccountExportPushDelivery(
            p.Title, p.Body, p.Status.ToString(), p.CreatedAt,
            p.SentAt, p.AttemptCount)).OrderBy(p => p.CreatedAt).ToList();

        var webhookRows = await _db.WebhookEvents.AsNoTracking()
            .Where(e => e.HouseholdId == householdId)
            .Select(e => new
            {
                e.EventType, e.SubType, e.DeviceId, e.ReceivedAt,
                e.EventTimeUtc, e.ProcessedAt,
            })
            .ToListAsync(cancellationToken);
        var webhookEvents = webhookRows.Select(e => new AccountExportWebhookEvent(
            e.EventType, e.SubType,
            e.DeviceId == null ? null : NameOf(e.DeviceId.Value),
            e.ReceivedAt, e.EventTimeUtc, e.ProcessedAt))
            .OrderBy(e => e.ReceivedAt).ToList();

        var packetRows = await _db.IncidentPackets.AsNoTracking()
            .Where(p => p.HouseholdId == householdId)
            .Select(p => new { p.Id, p.Title, p.CreatedAt, p.ExportedAt })
            .ToListAsync(cancellationToken);
        var packetIds = packetRows.Select(p => p.Id).ToList();
        var packetItemRows = await _db.IncidentItems.AsNoTracking()
            .Where(i => packetIds.Contains(i.PacketId))
            .Select(i => new { i.PacketId, i.DeviceId, i.MediaKind, i.CapturedAt })
            .ToListAsync(cancellationToken);
        var packets = packetRows.OrderBy(p => p.CreatedAt).Select(p => new AccountExportPacket(
            p.Title, p.CreatedAt, p.ExportedAt,
            packetItemRows.Where(i => i.PacketId == p.Id)
                .OrderBy(i => i.CapturedAt)
                .Select(i => new AccountExportPacketItem(
                    NameOf(i.DeviceId), i.MediaKind.ToString(), i.CapturedAt))
                .ToList())).ToList();

        // Media metadata WITHOUT bytes; caller streams ready items one by one.
        var mediaRows = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId)
            .Select(m => new
            {
                m.Id, m.GroupId, m.DeviceId, m.Kind, m.Status,
                m.UnavailableReason, m.EventType, m.SubType, m.EventAt,
                m.ContentType, m.FileName, m.SizeBytes, m.Sha256,
                m.FetchedAt, m.ExpiresAt, HasData = m.Data != null || m.ObjectKey != null,
            })
            .ToListAsync(cancellationToken);
        var media = mediaRows.OrderBy(m => m.EventAt).Select(m =>
        {
            var ready = m.Status == IncidentMediaStatus.Ready && m.HasData;
            var fileName = SafeFileName(m.FileName
                ?? $"{m.Kind.ToString().ToLowerInvariant()}-{m.Id:N}.bin");
            return new AccountExportMedia(
                m.Id, m.GroupId, NameOf(m.DeviceId), m.Kind.ToString(),
                m.Status.ToString(), m.UnavailableReason, m.EventType,
                m.SubType, m.EventAt, m.ContentType, m.FileName,
                m.SizeBytes, m.Sha256, m.FetchedAt, m.ExpiresAt,
                ready ? $"vault-media/{m.GroupId:N}/{fileName}" : null);
        }).ToList();

        var linkState = link is null || link.UnlinkedAt is not null
            ? "unlinked"
            : link.ClaimStatus != ClaimStatus.Claimed
                ? "awaiting"
                : link.NeedsRelink ? "needs_relink" : "claimed";

        var betaFeedbackRows = await _db.BetaFeedback.AsNoTracking()
            .Where(f => f.HouseholdId == householdId)
            .Select(f => new { f.Rating, f.Category, f.Message, f.CreatedAt })
            .ToListAsync(cancellationToken);
        var betaFeedback = betaFeedbackRows
            .Select(f => new AccountExportBetaFeedback(f.Rating, f.Category, f.Message, f.CreatedAt))
            .OrderBy(f => f.CreatedAt).ToList();

        return new AccountExportData(
            new AccountExportAccount(
                user.Email, user.CreatedAt, user.LastSignInAt,
                householdId, household.CreatedAt, member.Role.ToString(),
                linkState, link?.LinkedAt, link?.UnlinkedAt, subscription),
            devices, alerts, incidents, samples, conditions,
            healthNotifications, preferences,
            mutedDeviceIds.Select(NameOf).ToList(), snoozes,
            pushCreatedAt.Count, pushCreatedAt, pushDeliveries,
            webhookEvents, packets, media, betaFeedback);
    }

    public async Task<byte[]?> GetMediaBytesAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default)
    {
        await using var opened = await OpenMediaStreamAsync(
            householdId, mediaId, cancellationToken);
        if (opened is null)
        {
            return null;
        }
        using var buffer = new MemoryStream();
        await opened.Stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    public async Task<VaultMediaReadResult?> OpenMediaStreamAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default)
    {
        var meta = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.Id == mediaId
                        && m.Status == IncidentMediaStatus.Ready)
            .Select(m => new
            {
                m.GroupId, m.ContentType, m.FileName, m.SizeBytes,
                m.StorageBackend, m.ObjectKey, HasData = m.Data != null,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (meta is null)
        {
            return null;
        }
        if (meta.StorageBackend == "s3" && !string.IsNullOrWhiteSpace(meta.ObjectKey))
        {
            if (!_objects.IsConfigured)
            {
                return null;
            }
            var opened = await _objects.OpenReadAsync(meta.ObjectKey, null, cancellationToken);
            return new VaultMediaReadResult
            {
                MediaId = mediaId, GroupId = meta.GroupId,
                ContentType = meta.ContentType ?? opened.ContentType,
                FileName = meta.FileName,
                TotalLength = opened.TotalLength ?? meta.SizeBytes,
                Length = opened.Length, Stream = opened.Stream,
            };
        }
        if (!meta.HasData)
        {
            return null;
        }
        var row = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.Id == mediaId)
            .Select(m => new { m.Data })
            .FirstOrDefaultAsync(cancellationToken);
        if (row?.Data is null)
        {
            return null;
        }
        return new VaultMediaReadResult
        {
            MediaId = mediaId, GroupId = meta.GroupId,
            ContentType = meta.ContentType, FileName = meta.FileName,
            TotalLength = row.Data.LongLength, Length = row.Data.LongLength,
            Stream = new MemoryStream(row.Data, writable: false),
        };
    }

    // --- Deletion ---------------------------------------------------------

    public async Task<DeletionCodeOutcome> RequestDeletionCodeAsync(
        Guid userId, Guid householdId, CancellationToken cancellationToken = default)
    {
        var owner = await FindOwnerAsync(userId, householdId, cancellationToken);
        if (owner is null)
        {
            return DeletionCodeOutcome.NotOwner;
        }

        var now = _clock.UtcNow;
        // Timestamp compared in memory: SQLite cannot translate a
        // DateTimeOffset comparison (same posture as the identity store).
        var recent = (await _db.AccountDeletionCodes
            .Where(c => c.UserId == userId)
            .Select(c => c.CreatedAt)
            .ToListAsync(cancellationToken))
            .Count(createdAt => createdAt >= now - RateWindow);
        if (recent >= MaxCodesPerWindow)
        {
            _logger.LogWarning("Account deletion code request rate limited.");
            return DeletionCodeOutcome.RateLimited;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var row = new AccountDeletionCode
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            HouseholdId = householdId,
            CreatedAt = now,
            ExpiresAt = now + CodeLifetime,
            Attempts = 0,
        };
        row.CodeHash = CodeHashFor(row.Id, userId, code);
        _db.AccountDeletionCodes.Add(row);
        await _db.SaveChangesAsync(cancellationToken);

        try
        {
            await _email.SendAccountDeletionCodeAsync(owner.Email, code, cancellationToken);
        }
        catch (EmailSendException)
        {
            _logger.LogWarning("Account deletion code email failed to send.");
            return DeletionCodeOutcome.EmailFailed;
        }
        return DeletionCodeOutcome.Sent;
    }

    public async Task<AccountDeletionOutcome> DeleteAccountAsync(
        Guid userId, Guid householdId, string? confirmation, string? code,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(confirmation, "DELETE", StringComparison.Ordinal))
        {
            return AccountDeletionOutcome.InvalidConfirmation;
        }
        var owner = await FindOwnerAsync(userId, householdId, cancellationToken);
        if (owner is null)
        {
            return AccountDeletionOutcome.NotOwner;
        }

        var now = _clock.UtcNow;
        var presented = (code ?? string.Empty).Trim();
        var candidate = (await _db.AccountDeletionCodes
            .Where(c => c.UserId == userId && c.HouseholdId == householdId
                && c.ConsumedAt == null && c.Attempts < MaxCodeAttempts)
            .ToListAsync(cancellationToken))
            .Where(c => c.ExpiresAt > now)
            .FirstOrDefault();
        var codeOk = candidate is not null
            && presented.Length == 6 && presented.All(char.IsAsciiDigit)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(candidate.CodeHash),
                Encoding.UTF8.GetBytes(CodeHashFor(candidate.Id, userId, presented)));
        if (!codeOk)
        {
            if (candidate is not null)
            {
                candidate.Attempts++;
                await _db.SaveChangesAsync(cancellationToken);
            }
            _logger.LogWarning("Account deletion code verification failed.");
            return AccountDeletionOutcome.InvalidCode;
        }

        // Delete Vault objects first, one batch of keys at a time. If any
        // delete fails the account is NOT deleted and the code stays valid
        // for a retry; already-deleted objects simply read as unavailable
        // until the retry completes. Never orphan objects silently.
        if (_objects.IsConfigured)
        {
            while (true)
            {
                var keys = await _db.IncidentMedia.AsNoTracking()
                    .Where(m => m.HouseholdId == householdId && m.ObjectKey != null)
                    .OrderBy(m => m.Id)
                    .Take(100)
                    .Select(m => new { m.Id, m.ObjectKey })
                    .ToListAsync(cancellationToken);
                if (keys.Count == 0)
                {
                    break;
                }
                foreach (var row in keys)
                {
                    try
                    {
                        await _objects.DeleteAsync(row.ObjectKey!, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(
                            "Account deletion blocked: Vault object delete failed (category={Category}).",
                            ex.GetType().Name);
                        return AccountDeletionOutcome.StorageFailed;
                    }
                }
                var ids = keys.Select(k => k.Id).ToList();
                await _db.IncidentMedia
                    .Where(m => ids.Contains(m.Id))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(m => m.ObjectKey, (string?)null)
                        .SetProperty(m => m.StorageBackend, "database"),
                        cancellationToken);
            }
        }

        await using var transaction =
            await _db.Database.BeginTransactionAsync(cancellationToken);

        var deviceIds = await _db.Devices
            .Where(d => d.HouseholdId == householdId)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);
        var alertCount = await _db.Alerts
            .CountAsync(a => a.HouseholdId == householdId, cancellationToken);
        var mediaCount = await _db.IncidentMedia
            .CountAsync(m => m.HouseholdId == householdId, cancellationToken);
        var packetIds = await _db.IncidentPackets
            .Where(p => p.HouseholdId == householdId)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
        var webhookIds = await _db.WebhookEvents
            .Where(e => e.HouseholdId == householdId)
            .Select(e => e.Id)
            .ToListAsync(cancellationToken);

        // Explicit scoped deletes, children before parents. Ring tokens die
        // with the link row; nothing here calls Ring, so a Ring outage can
        // never block local deletion.
        await _db.CaregiverInvites.Where(i => i.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.CaregiverAudits.Where(a => a.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.BetaFeedback.Where(f => f.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.BetaInvites.Where(i => i.RedeemedHouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.PushDeliveries.Where(p => p.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.PushSubscriptions.Where(p => p.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.IncidentMedia.Where(m => m.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.HealthNotifications.Where(n => n.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.DeviceHealthConditions.Where(c => c.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.IncidentNotifications.Where(n => n.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.NotificationSnoozes.Where(s => s.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.DeviceMutes.Where(m => m.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.NotificationPreferences.Where(p => p.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.Alerts.Where(a => a.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.IncidentItems.Where(i => packetIds.Contains(i.PacketId))
            .ExecuteDeleteAsync(cancellationToken);
        await _db.IncidentPackets.Where(p => p.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.HealthSamples.Where(s => deviceIds.Contains(s.DeviceId))
            .ExecuteDeleteAsync(cancellationToken);
        await _db.WebhookOutbox.Where(o => webhookIds.Contains(o.WebhookEventId))
            .ExecuteDeleteAsync(cancellationToken);
        await _db.WebhookEvents.Where(e => e.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.Devices.Where(d => d.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.Subscriptions.Where(s => s.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.RingAccountLinks.Where(l => l.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.RingLinkStates.Where(s => s.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.UserSessions.Where(s => s.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.AccountDeletionCodes.Where(c => c.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.HouseholdMembers.Where(m => m.HouseholdId == householdId)
            .ExecuteDeleteAsync(cancellationToken);
        await _db.Households.Where(h => h.Id == householdId)
            .ExecuteDeleteAsync(cancellationToken);

        // Delete the user only when no memberships remain; a user who still
        // belongs to another household keeps their account and other data.
        var remainingMemberships = await _db.HouseholdMembers
            .CountAsync(m => m.UserId == userId, cancellationToken);
        if (remainingMemberships == 0)
        {
            await _db.UserSessions.Where(s => s.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);
            await _db.PushSubscriptions.Where(p => p.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);
            await _db.AccountDeletionCodes.Where(c => c.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);
            await _db.MagicLinkTokens.Where(t => t.Email == owner.Email)
                .ExecuteDeleteAsync(cancellationToken);
            await _db.Users.Where(u => u.Id == userId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        _db.AccountDeletionAudits.Add(new AccountDeletionAudit
        {
            Id = Guid.NewGuid(),
            DeletedAt = now,
            DeviceCount = deviceIds.Count,
            AlertCount = alertCount,
            MediaCount = mediaCount,
        });
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Account deleted: {DeviceCount} devices, {AlertCount} alerts, {MediaCount} media items.",
            deviceIds.Count, alertCount, mediaCount);
        return AccountDeletionOutcome.Deleted;
    }

    private async Task<OwnerInfo?> FindOwnerAsync(
        Guid userId, Guid householdId, CancellationToken cancellationToken)
    {
        var row = await _db.HouseholdMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.HouseholdId == householdId
                && m.Role == HouseholdRole.Owner)
            .Join(_db.Users.AsNoTracking(), m => m.UserId, u => u.Id,
                (m, u) => new { u.Email })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : new OwnerInfo(row.Email);
    }

    private sealed record OwnerInfo(string Email);

    private static string CodeHashFor(Guid codeId, Guid userId, string code) =>
        IdentityService.Sha256Hex($"{codeId:N}:{userId:N}:{code}");

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value.Select(c => invalid.Contains(c) ? '-' : c).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "media.bin" : safe;
    }
}
