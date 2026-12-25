using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;
using Watchdog.Core.Vault;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Dashboard;

/// <summary>
/// Vault object storage: fake S3-compatible store, backfill idempotency,
/// ranged streaming reads, retention/deletion object removal, failure modes.
/// Database bytea remains the default when no bucket is configured.
/// </summary>
public class VaultObjectStorageTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-22T18:00:00Z");

    private sealed class FakeObjectStore : IVaultMediaObjectStore
    {
        public Dictionary<string, byte[]> Objects { get; } = new();
        public bool FailDelete { get; set; }
        public bool IsConfigured => true;

        public Task PutAsync(
            string key, ReadOnlyMemory<byte> data, string? contentType,
            string? sha256, CancellationToken cancellationToken = default)
        {
            Objects[key] = data.ToArray();
            return Task.CompletedTask;
        }

        public Task<VaultMediaReadResult> OpenReadAsync(
            string key, VaultMediaRange? range,
            CancellationToken cancellationToken = default)
        {
            if (!Objects.TryGetValue(key, out var data))
            {
                throw new FileNotFoundException("missing object");
            }
            long start = 0;
            long length = data.LongLength;
            if (range is not null)
            {
                start = Math.Clamp(range.Start, 0, Math.Max(data.LongLength - 1, 0));
                var end = Math.Min(range.End ?? data.LongLength - 1, data.LongLength - 1);
                length = Math.Max(end - start + 1, 0);
            }
            return Task.FromResult(new VaultMediaReadResult
            {
                MediaId = Guid.Empty, GroupId = Guid.Empty,
                ContentType = "video/mp4", FileName = null,
                TotalLength = data.LongLength, Length = length,
                Range = range is null ? null : new VaultMediaRange(start, start + length - 1),
                Stream = new MemoryStream(data, (int)start, (int)length, writable: false),
            });
        }

        public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        {
            if (FailDelete)
            {
                throw new IOException("bucket unreachable");
            }
            Objects.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed record Seed(Guid Household, Guid Device, Guid Group, Guid Alert);

    private static Seed SeedHousehold(WatchdogDbContext db)
    {
        var household = Guid.NewGuid();
        var device = Guid.NewGuid();
        var group = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var alert = Guid.NewGuid();
        db.Households.Add(new Household { Id = household, CreatedAt = T0 });
        db.Devices.Add(new Device
        {
            Id = device, HouseholdId = household, RingDeviceId = "cam-1", Name = "Indoor cam",
        });
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId, ProviderEventId = "evt-" + eventId.ToString("N"),
            EventType = "motion_detected", DeviceId = device, HouseholdId = household,
            ReceivedAt = T0, EventTimeUtc = T0, SubType = "human",
        });
        db.Alerts.Add(new Alert
        {
            Id = alert, HouseholdId = household, DeviceId = device,
            WebhookEventId = eventId, GroupId = group, CreatedAt = T0,
        });
        db.SaveChanges();
        return new Seed(household, device, group, alert);
    }

    private static IncidentMedia ReadyRow(
        Seed seed, byte[] data, string? sha256 = null,
        DateTimeOffset? expiresAt = null, string backend = "database",
        string? objectKey = null) => new()
    {
        Id = Guid.NewGuid(), HouseholdId = seed.Household, GroupId = seed.Group,
        AlertId = seed.Alert, DeviceId = seed.Device, Kind = MediaKind.Clip,
        Status = IncidentMediaStatus.Ready, EventType = "motion_detected",
        EventAt = T0, RequestedStartAt = T0, ContentType = "video/mp4",
        FileName = "clip.mp4", SizeBytes = data.LongLength,
        Sha256 = sha256 ?? Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
        Data = backend == "database" ? data : null,
        StorageBackend = backend, ObjectKey = objectKey,
        NextAttemptAt = T0, DeadlineAt = T0, CreatedAt = T0, UpdatedAt = T0,
        FetchedAt = T0, ExpiresAt = expiresAt ?? T0.AddDays(90),
    };

    [Fact]
    public async Task Backfill_moves_bytea_to_object_storage_idempotently()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var row = ReadyRow(seed, data);
        db.IncidentMedia.Add(row);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var fake = new FakeObjectStore();
        var store = new EfIncidentMediaStore(
            db, new IncidentMediaOptions(), fake, new VaultObjectStorageOptions());

        Assert.Equal(1, await store.BackfillObjectStorageAsync(10, T0));
        Assert.Equal(0, await store.BackfillObjectStorageAsync(10, T0));
        db.ChangeTracker.Clear();
        var migrated = await db.IncidentMedia.AsNoTracking().SingleAsync(m => m.Id == row.Id);
        Assert.Equal("s3", migrated.StorageBackend);
        Assert.Null(migrated.Data);
        Assert.NotNull(migrated.ObjectKey);
        Assert.Equal(data, fake.Objects[migrated.ObjectKey!]);

        // Ranged streaming read through the household check.
        await using var opened = await store.OpenReadAsync(
            seed.Household, row.Id, new VaultMediaRange(2, 4));
        Assert.NotNull(opened);
        Assert.Equal(8, opened!.TotalLength);
        Assert.Equal(3, opened.Length);
        using var buffer = new MemoryStream();
        await opened.Stream.CopyToAsync(buffer);
        Assert.Equal(new byte[] { 3, 4, 5 }, buffer.ToArray());

        // Other household cannot open it.
        Assert.Null(await store.OpenReadAsync(Guid.NewGuid(), row.Id));
    }

    [Fact]
    public async Task Backfill_skips_hash_mismatch_and_noops_unconfigured()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var row = ReadyRow(seed, new byte[] { 9, 9, 9 }, sha256: "deadbeef");
        db.IncidentMedia.Add(row);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var fake = new FakeObjectStore();
        var store = new EfIncidentMediaStore(
            db, new IncidentMediaOptions(), fake, new VaultObjectStorageOptions());
        Assert.Equal(0, await store.BackfillObjectStorageAsync(10, T0));
        Assert.Empty(fake.Objects);
        db.ChangeTracker.Clear();
        Assert.NotNull((await db.IncidentMedia.AsNoTracking()
            .SingleAsync(m => m.Id == row.Id)).Data);

        var unconfigured = new EfIncidentMediaStore(db, new IncidentMediaOptions());
        Assert.Equal(0, await unconfigured.BackfillObjectStorageAsync(10, T0));
    }

    [Fact]
    public async Task Retention_deletes_object_and_failure_keeps_row_ready()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var fake = new FakeObjectStore();
        var key = "vault/test/clip.mp4";
        fake.Objects[key] = new byte[] { 1, 2, 3 };
        var row = ReadyRow(seed, new byte[] { 1, 2, 3 },
            expiresAt: T0.AddDays(-1), backend: "s3", objectKey: key);
        db.IncidentMedia.Add(row);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var store = new EfIncidentMediaStore(
            db, new IncidentMediaOptions(), fake, new VaultObjectStorageOptions());
        fake.FailDelete = true;
        Assert.Equal(0, await store.ExpireRetainedBytesAsync(T0));
        db.ChangeTracker.Clear();
        Assert.Equal(IncidentMediaStatus.Ready,
            (await db.IncidentMedia.AsNoTracking().SingleAsync(m => m.Id == row.Id)).Status);
        Assert.True(fake.Objects.ContainsKey(key));

        fake.FailDelete = false;
        Assert.Equal(1, await store.ExpireRetainedBytesAsync(T0));
        Assert.False(fake.Objects.ContainsKey(key));
        db.ChangeTracker.Clear();
        var expired = await db.IncidentMedia.AsNoTracking().SingleAsync(m => m.Id == row.Id);
        Assert.Equal(IncidentMediaStatus.Unavailable, expired.Status);
        Assert.Equal("retention_expired", expired.UnavailableReason);
        Assert.Null(expired.ObjectKey);
    }

    [Fact]
    public void Storage_config_fails_closed_on_partial_or_unknown()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new VaultObjectStorageOptions { Provider = "s3", Bucket = "b" }.Validate());
        Assert.Throws<InvalidOperationException>(() =>
            new VaultObjectStorageOptions { Provider = "gcs" }.Validate());
        Assert.Throws<InvalidOperationException>(() =>
            new VaultObjectStorageOptions
            {
                Provider = "s3", Bucket = "b", AccessKeyId = "k",
                SecretAccessKey = "s", Endpoint = "http://insecure.example",
            }.Validate());
        // Default/database and complete R2 config validate clean.
        new VaultObjectStorageOptions().Validate();
        new VaultObjectStorageOptions
        {
            Provider = "s3", Bucket = "b", AccessKeyId = "k",
            SecretAccessKey = "s",
            Endpoint = "https://acct.r2.cloudflarestorage.com", Region = "auto",
        }.Validate();
    }

    private static Guid SeedOwner(WatchdogDbContext db, Guid household)
    {
        var user = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = user, Email = $"owner-{user:N}@example.com", CreatedAt = T0,
        });
        db.HouseholdMembers.Add(new HouseholdMember
        {
            Id = Guid.NewGuid(), HouseholdId = household, UserId = user,
            Role = HouseholdRole.Owner, CreatedAt = T0,
        });
        db.SaveChanges();
        return user;
    }

    [Fact]
    public async Task Purge_deletes_all_media_preserving_account_devices_alerts()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var owner = SeedOwner(db, seed.Household);
        var other = SeedHousehold(db);
        var fake = new FakeObjectStore();
        // >100 rows proves bounded batching; mix DB bytea, object, pending.
        for (var i = 0; i < 205; i++)
        {
            var row = ReadyRow(seed, new byte[] { 1, 2, 3 });
            row.GroupId = Guid.NewGuid(); // unique (group, device, kind)
            db.IncidentMedia.Add(row);
        }
        var key = "vault/test/purge-clip.mp4";
        fake.Objects[key] = new byte[] { 4, 5 };
        var objectRow = ReadyRow(seed, new byte[] { 4, 5 },
            backend: "s3", objectKey: key);
        objectRow.GroupId = Guid.NewGuid();
        db.IncidentMedia.Add(objectRow);
        var pending = ReadyRow(seed, Array.Empty<byte>());
        pending.Status = IncidentMediaStatus.Pending;
        pending.Data = null;
        pending.GroupId = Guid.NewGuid();
        db.IncidentMedia.Add(pending);
        var otherRow = ReadyRow(other, new byte[] { 9 });
        db.IncidentMedia.Add(otherRow);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var store = new EfIncidentMediaStore(
            db, new IncidentMediaOptions(), fake, new VaultObjectStorageOptions());

        // Wrong confirmation and non-owner delete nothing.
        Assert.Equal(VaultMediaPurgeOutcome.InvalidConfirmation,
            (await store.PurgeAllForHouseholdAsync(
                owner, seed.Household, "delete media", T0)).Outcome);
        Assert.Equal(VaultMediaPurgeOutcome.NotOwner,
            (await store.PurgeAllForHouseholdAsync(
                Guid.NewGuid(), seed.Household, "DELETE MEDIA", T0)).Outcome);
        Assert.Equal(205, await db.IncidentMedia.CountAsync(
            m => m.HouseholdId == seed.Household && m.Data != null));

        var result = await store.PurgeAllForHouseholdAsync(
            owner, seed.Household, "DELETE MEDIA", T0);
        Assert.Equal(VaultMediaPurgeOutcome.Purged, result.Outcome);
        Assert.Equal(207, result.PurgedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Empty(fake.Objects);
        db.ChangeTracker.Clear();
        Assert.Equal(207, await db.IncidentMedia.CountAsync(m =>
            m.HouseholdId == seed.Household
            && m.Status == IncidentMediaStatus.Unavailable
            && m.UnavailableReason == "retention_expired"
            && m.Data == null && m.ObjectKey == null));
        // Preserved: household, owner, device, alert/timeline; other household intact.
        Assert.Equal(1, await db.Households.CountAsync(h => h.Id == seed.Household));
        Assert.Equal(1, await db.Devices.CountAsync(d => d.HouseholdId == seed.Household));
        Assert.Equal(1, await db.Alerts.CountAsync(a => a.HouseholdId == seed.Household));
        var untouched = await db.IncidentMedia.AsNoTracking()
            .SingleAsync(m => m.Id == otherRow.Id);
        Assert.Equal(IncidentMediaStatus.Ready, untouched.Status);
        Assert.NotNull(untouched.Data);
        // Idempotent re-run.
        Assert.Equal(207, (await store.PurgeAllForHouseholdAsync(
            owner, seed.Household, "DELETE MEDIA", T0)).PurgedCount);
    }

    [Fact]
    public async Task Purge_partial_object_failure_keeps_row_ready_for_retry()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var owner = SeedOwner(db, seed.Household);
        var fake = new FakeObjectStore { FailDelete = true };
        var key = "vault/test/stuck.mp4";
        fake.Objects[key] = new byte[] { 1 };
        var objectRow = ReadyRow(seed, new byte[] { 1 },
            backend: "s3", objectKey: key);
        db.IncidentMedia.Add(objectRow);
        var dbRow = ReadyRow(seed, new byte[] { 2 });
        dbRow.GroupId = Guid.NewGuid();
        db.IncidentMedia.Add(dbRow);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var store = new EfIncidentMediaStore(
            db, new IncidentMediaOptions(), fake, new VaultObjectStorageOptions());
        var result = await store.PurgeAllForHouseholdAsync(
            owner, seed.Household, "DELETE MEDIA", T0);
        Assert.Equal(VaultMediaPurgeOutcome.PartialFailure, result.Outcome);
        Assert.Equal(1, result.PurgedCount);
        Assert.Equal(1, result.FailedCount);
        db.ChangeTracker.Clear();
        Assert.Equal(IncidentMediaStatus.Ready, (await db.IncidentMedia
            .AsNoTracking().SingleAsync(m => m.Id == objectRow.Id)).Status);
        Assert.True(fake.Objects.ContainsKey(key));

        fake.FailDelete = false;
        Assert.Equal(VaultMediaPurgeOutcome.Purged,
            (await store.PurgeAllForHouseholdAsync(
                owner, seed.Household, "DELETE MEDIA", T0)).Outcome);
        Assert.Empty(fake.Objects);
    }
}
