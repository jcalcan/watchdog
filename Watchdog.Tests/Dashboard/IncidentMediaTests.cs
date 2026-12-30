using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Core.Ring;
using Watchdog.Core.Security;
using Watchdog.Core.Vault;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Infrastructure.Ring;
using Watchdog.Tests.Discovery;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Dashboard;

/// <summary>
/// Vault media v2: Ring download contract, bounded retry, sensor/mixed enqueue,
/// authenticated media + ZIP report, and household isolation. Stubbed Ring only.
/// </summary>
public class IncidentMediaTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-21T18:00:00Z");

    [Fact]
    public async Task Ring_snapshot_follows_303_without_forwarding_authorization()
    {
        var requests = new List<HttpRequestMessage>();
        string? snapshotBody = null;
        var handler = new StubHandler(async request =>
        {
            requests.Add(request);
            if (request.Content != null)
                snapshotBody = await request.Content.ReadAsStringAsync();
            if (request.Method == HttpMethod.Post)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.SeeOther);
                redirect.Headers.Location = new Uri(
                    "https://download.example.test/v1/download?signature=fake");
                return redirect;
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 0xff, 0xd8, 0xff, 0xd9 }),
            };
            response.Content.Headers.ContentType =
                new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            response.Headers.TryAddWithoutValidation(
                "X-Media-Timestamp", T0.ToUnixTimeMilliseconds().ToString());
            response.Headers.TryAddWithoutValidation("X-Media-Origin", "recording");
            return response;
        });
        var client = BuildRingClient(handler);

        var result = await client.DownloadSnapshotAsync(
            "ring-access-secret", "device-1", T0, 1024 * 1024);

        Assert.Equal("image/jpeg", result.ContentType);
        Assert.Equal("recording", result.MediaOrigin);
        Assert.Equal(2, requests.Count);
        Assert.Equal("Bearer ring-access-secret",
            requests[0].Headers.Authorization?.ToString());
        Assert.True(requests[0].Headers.Contains("User-Agent"));
        Assert.True(requests[0].Headers.Contains("Hardware_Id"));
        Assert.Null(requests[1].Headers.Authorization);
        Assert.False(requests[1].Headers.Contains("Hardware_Id"));
        Assert.Contains("\"type\":\"at_timestamp\"", snapshotBody);
        Assert.Contains($"\"timestamp\":{T0.ToUnixTimeMilliseconds()}", snapshotBody);
    }

    [Fact]
    public async Task Ring_clip_posts_timestamp_duration_and_surfaces_425()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage((HttpStatusCode)425)
            {
                Content = new StringContent("{}"),
            };
        });
        var client = BuildRingClient(handler);

        var ex = await Assert.ThrowsAsync<RingApiException>(() =>
            client.DownloadClipAsync(
                "token", "device-1", T0, TimeSpan.FromSeconds(30), 1024 * 1024));

        Assert.Equal(425, ex.StatusCode);
        Assert.Contains($"\"timestamp\":{T0.ToUnixTimeMilliseconds()}", body);
        Assert.Contains("\"duration\":30000", body);
    }

    [Fact]
    public async Task Sensor_only_creates_no_media_mixed_creates_camera_media_once()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var store = new EfIncidentMediaStore(db, new IncidentMediaOptions());

        await store.EnsureForAlertAsync(
            seed.Household, seed.Group, seed.SensorAlert, seed.Sensor,
            "contact_sensor_faulted", null, T0, T0);
        Assert.Empty(db.IncidentMedia);

        await store.EnsureForAlertAsync(
            seed.Household, seed.Group, seed.CameraAlert, seed.Camera,
            "motion_detected", "human", T0.AddSeconds(10), T0.AddSeconds(10));
        await store.EnsureForAlertAsync(
            seed.Household, seed.Group, seed.CameraAlert, seed.Camera,
            "motion_detected", "human", T0.AddSeconds(10), T0.AddSeconds(11));
        Assert.Equal(2, db.IncidentMedia.Count());
        Assert.Contains(db.IncidentMedia, m => m.Kind == MediaKind.Snapshot);
        Assert.Contains(db.IncidentMedia, m => m.Kind == MediaKind.Clip);
    }

    [Fact]
    public async Task Fetch_retries_425_then_stores_ready_media()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedHousehold(db);
        var clock = new FakeClock(T0.AddMinutes(1));
        var ring = new FakeRingApiClient(clock) { MediaFailureStatus = 425 };
        var service = BuildFetchService(db, clock, ring);
        var store = new EfIncidentMediaStore(db, new IncidentMediaOptions());
        await store.EnsureForAlertAsync(
            seed.Household, seed.Group, seed.CameraAlert, seed.Camera,
            "motion_detected", "human", T0, T0);

        await service.RunOnceAsync();
        Assert.All(db.IncidentMedia, m =>
        {
            Assert.Equal(IncidentMediaStatus.Pending, m.Status);
            Assert.Equal("recording_not_ready", m.UnavailableReason);
            Assert.True(m.NextAttemptAt > clock.UtcNow);
        });

        ring.MediaFailureStatus = null;
        clock.UtcNow = db.IncidentMedia.AsEnumerable().Max(m => m.NextAttemptAt);
        await service.RunOnceAsync();
        Assert.All(db.IncidentMedia, m =>
        {
            Assert.Equal(IncidentMediaStatus.Ready, m.Status);
            Assert.NotNull(m.Data);
            Assert.NotNull(m.Sha256);
        });
        Assert.Equal(2, ring.SnapshotCalls);
        Assert.Equal(2, ring.ClipCalls);
    }

    [Fact]
    public async Task Vault_media_and_zip_require_household_session()
    {
        using var factory = new DeviceApiTestFactory();
        var client = factory.NewClient();
        await client.PostAsJsonAsync("/auth/request-link", new { email = "media@example.com" });
        var token = factory.Email.LastTokenFor("media@example.com")!;
        await client.GetAsync($"/auth/verify?token={token}&format=json");
        var me = await (await client.GetAsync("/auth/me")).Content.ReadFromJsonAsync<MeDto>();

        var groupId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            var deviceId = Guid.NewGuid();
            var eventId = Guid.NewGuid();
            var alertId = Guid.NewGuid();
            db.Devices.Add(new Device
            {
                Id = deviceId, HouseholdId = me!.HouseholdId,
                RingDeviceId = "ring-secret-device", Name = "Indoor cam",
            });
            db.WebhookEvents.Add(new WebhookEvent
            {
                Id = eventId, ProviderEventId = "evt-media", EventType = "motion_detected",
                DeviceId = deviceId, HouseholdId = me.HouseholdId,
                ReceivedAt = T0, EventTimeUtc = T0, SubType = "human",
            });
            db.Alerts.Add(new Alert
            {
                Id = alertId, HouseholdId = me.HouseholdId, DeviceId = deviceId,
                WebhookEventId = eventId, GroupId = groupId, CreatedAt = T0,
                ReasonCodes = "motion_detected:human",
            });
            db.IncidentMedia.Add(new IncidentMedia
            {
                Id = mediaId, HouseholdId = me.HouseholdId, GroupId = groupId,
                AlertId = alertId, DeviceId = deviceId, Kind = MediaKind.Snapshot,
                Status = IncidentMediaStatus.Ready, EventType = "motion_detected",
                EventAt = T0, RequestedStartAt = T0, ContentType = "image/jpeg",
                FileName = "snapshot.jpg", SizeBytes = 4, Sha256 = "abc",
                Data = new byte[] { 0xff, 0xd8, 0xff, 0xd9 },
                NextAttemptAt = T0, DeadlineAt = T0, CreatedAt = T0, UpdatedAt = T0,
                FetchedAt = T0,
            });
            await db.SaveChangesAsync();
            return true;
        });

        var media = await client.GetAsync($"/api/vault/incidents/{groupId}/media/{mediaId}");
        Assert.Equal(HttpStatusCode.OK, media.StatusCode);
        Assert.Equal("image/jpeg", media.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", media.Headers.CacheControl?.ToString());

        var zipBytes = await client.GetByteArrayAsync(
            $"/api/vault/incidents/{groupId}/export?format=zip");
        using var zip = new ZipArchive(new MemoryStream(zipBytes));
        Assert.Contains(zip.Entries, e => e.FullName == "summary.txt");
        Assert.Contains(zip.Entries, e => e.FullName == "summary.pdf");
        Assert.Contains(zip.Entries, e => e.FullName == "timeline.json");
        Assert.Contains(zip.Entries, e => e.FullName == "timeline.csv");
        Assert.Contains(zip.Entries, e => e.FullName == "media/snapshot.jpg");

        var anon = factory.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anon.GetAsync($"/api/vault/incidents/{groupId}/media/{mediaId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/vault/incidents/{Guid.NewGuid()}/media/{mediaId}")).StatusCode);
    }


    [Fact]
    public async Task Expire_retention_never_selects_bytes_and_batches()
    {
        var capture = new SqlCaptureInterceptor();
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        connection.Open();
        using var _ = connection;
        var options = new DbContextOptionsBuilder<WatchdogDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(capture)
            .Options;
        using var db = new WatchdogDbContext(options);
        db.Database.EnsureCreated();
        var seed = SeedHousehold(db);
        // 205 expired rows crosses the 100-row batch boundary twice; each
        // carries a payload so any bytea materialization is real work.
        var payload = new byte[64 * 1024];
        for (var i = 0; i < 205; i++)
        {
            db.IncidentMedia.Add(MediaRow(seed, Guid.NewGuid(), IncidentMediaStatus.Ready,
                payload, expiresAt: T0.AddDays(-1), groupId: Guid.NewGuid()));
        }
        var freshId = Guid.NewGuid();
        db.IncidentMedia.Add(MediaRow(seed, freshId, IncidentMediaStatus.Ready,
            payload, expiresAt: T0.AddDays(30)));
        db.SaveChanges();
        db.ChangeTracker.Clear();
        capture.Commands.Clear();

        var store = new EfIncidentMediaStore(db, new IncidentMediaOptions());
        var expired = await store.ExpireRetainedBytesAsync(T0);

        Assert.Equal(205, expired);
        // No SELECT may project the data column (WHERE data IS NOT NULL is
        // fine; returning bytes to the client is the OOM). Updates clear it
        // server-side.
        foreach (var sql in capture.Commands.Where(c =>
                     c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)))
        {
            var selectList = sql[..sql.IndexOf("FROM", StringComparison.OrdinalIgnoreCase)];
            Assert.DoesNotContain("\"data\"", selectList, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains(capture.Commands, c =>
            c.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));
        db.ChangeTracker.Clear();
        var fresh = await db.IncidentMedia.AsNoTracking()
            .Where(m => m.Id == freshId).Select(m => new { m.Status, HasData = m.Data != null })
            .SingleAsync();
        Assert.Equal(IncidentMediaStatus.Ready, fresh.Status);
        Assert.True(fresh.HasData);
        Assert.Equal(205, await db.IncidentMedia.CountAsync(m =>
            m.Status == IncidentMediaStatus.Unavailable
            && m.UnavailableReason == "retention_expired" && m.Data == null));
    }

    [Fact]
    public async Task Detail_and_metadata_queries_never_select_bytes()
    {
        var capture = new SqlCaptureInterceptor();
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        connection.Open();
        using var _ = connection;
        var options = new DbContextOptionsBuilder<WatchdogDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(capture)
            .Options;
        using var db = new WatchdogDbContext(options);
        db.Database.EnsureCreated();
        var seed = SeedHousehold(db);
        db.IncidentMedia.Add(MediaRow(seed, Guid.NewGuid(), IncidentMediaStatus.Ready,
            new byte[1024 * 1024], expiresAt: T0.AddDays(30)));
        db.SaveChanges();
        db.ChangeTracker.Clear();
        capture.Commands.Clear();

        var detail = await new EfDashboardQueries(db)
            .GetIncidentDetailAsync(seed.Household, seed.Group);
        var metadata = await new EfIncidentMediaStore(db, new IncidentMediaOptions())
            .GetMetadataForIncidentAsync(seed.Household, seed.Group);

        Assert.NotNull(detail);
        Assert.Single(detail!.Media);
        Assert.Single(metadata);
        foreach (var sql in capture.Commands.Where(c =>
                     c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                     && c.Contains("incident_media", StringComparison.OrdinalIgnoreCase)))
        {
            var selectList = sql[..sql.IndexOf("FROM", StringComparison.OrdinalIgnoreCase)];
            Assert.DoesNotContain("\"data\"", selectList, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IncidentMedia MediaRow(
        Seed seed, Guid id, IncidentMediaStatus status, byte[]? data,
        DateTimeOffset? expiresAt, Guid? groupId = null) => new()
    {
        Id = id, HouseholdId = seed.Household, GroupId = groupId ?? seed.Group,
        AlertId = seed.CameraAlert, DeviceId = seed.Camera, Kind = MediaKind.Clip,
        Status = status, EventType = "motion_detected", EventAt = T0,
        RequestedStartAt = T0, ContentType = "video/mp4", FileName = "clip.mp4",
        SizeBytes = data?.LongLength, Data = data,
        NextAttemptAt = T0, DeadlineAt = T0, CreatedAt = T0, UpdatedAt = T0,
        FetchedAt = T0, ExpiresAt = expiresAt,
    };

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();
        public override InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }
        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
        public override InterceptionResult<int> NonQueryExecuting(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result)
        {
            Commands.Add(command.CommandText);
            return base.NonQueryExecuting(command, eventData, result);
        }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
        public override InterceptionResult<object> ScalarExecuting(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result)
        {
            Commands.Add(command.CommandText);
            return base.ScalarExecuting(command, eventData, result);
        }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed record MeDto(Guid UserId, Guid HouseholdId);
    private sealed record Seed(
        Guid Household, Guid Sensor, Guid Camera, Guid Group,
        Guid SensorAlert, Guid CameraAlert);

    private static Seed SeedHousehold(WatchdogDbContext db)
    {
        var household = Guid.NewGuid();
        var sensor = Guid.NewGuid();
        var camera = Guid.NewGuid();
        var group = Guid.NewGuid();
        db.Households.Add(new Household { Id = household, CreatedAt = T0 });
        db.Devices.Add(new Device
        {
            Id = sensor, HouseholdId = household, RingDeviceId = "sensor-1", Name = "Backdoor",
        });
        db.Devices.Add(new Device
        {
            Id = camera, HouseholdId = household, RingDeviceId = "camera-1", Name = "Indoor cam",
        });
        var sensorAlert = AddAlert(db, household, sensor, group, "contact_sensor_faulted", null, T0);
        var cameraAlert = AddAlert(
            db, household, camera, group, "motion_detected", "human", T0.AddSeconds(10));
        db.RingAccountLinks.Add(new RingAccountLink
        {
            Id = Guid.NewGuid(), HouseholdId = household, RingAccountId = "acct-1",
            EncryptedAccessToken = "unused", EncryptedRefreshToken = "unused",
            TokenExpiresAt = T0.AddHours(4), LinkedAt = T0,
            ClaimStatus = ClaimStatus.Claimed,
        });
        db.SaveChanges();
        return new Seed(household, sensor, camera, group, sensorAlert, cameraAlert);
    }

    private static Guid AddAlert(
        WatchdogDbContext db, Guid household, Guid device, Guid group,
        string eventType, string? subType, DateTimeOffset at)
    {
        var eventId = Guid.NewGuid();
        var alertId = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId, ProviderEventId = "evt-" + eventId.ToString("N"),
            EventType = eventType, DeviceId = device, HouseholdId = household,
            ReceivedAt = at, EventTimeUtc = at, SubType = subType,
        });
        db.Alerts.Add(new Alert
        {
            Id = alertId, HouseholdId = household, DeviceId = device,
            WebhookEventId = eventId, GroupId = group, CreatedAt = at,
            ReasonCodes = eventType,
        });
        return alertId;
    }

    private static IncidentMediaFetchService BuildFetchService(
        WatchdogDbContext db, FakeClock clock, FakeRingApiClient ring)
    {
        var options = new IncidentMediaOptions();
        var protector = new PassthroughTokenProtector();
        var linking = new AccountLinkingService(
            new EfAccountLinkStore(db), ring, protector, clock,
            Microsoft.Extensions.Options.Options.Create(new RingOAuthOptions()),
            NullLogger<AccountLinkingService>.Instance);
        // Seed encrypted tokens with the passthrough protector values.
        foreach (var link in db.RingAccountLinks)
        {
            link.EncryptedAccessToken = protector.Protect("access-token");
            link.EncryptedRefreshToken = protector.Protect("refresh-token");
        }
        db.SaveChanges();
        return new IncidentMediaFetchService(
            new EfIncidentMediaStore(db, options), new EfAccountLinkStore(db),
            linking, ring, clock, options,
            NullLogger<IncidentMediaFetchService>.Instance);
    }

    private sealed class PassthroughTokenProtector : ITokenProtector
    {
        public string Protect(string plaintext) => "enc:" + plaintext;
        public string Unprotect(string ciphertext) =>
            ciphertext.StartsWith("enc:", StringComparison.Ordinal)
                ? ciphertext[4..]
                : throw new InvalidOperationException("bad ciphertext");
    }

    private static RingApiClient BuildRingClient(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler);
        return new RingApiClient(http, new RingApiOptions
        {
            BaseUrl = "https://api.example.test",
            AuthBaseUrl = "https://auth.example.test",
            ClientId = "test-client",
            ClientSecret = "test-secret",
        }, NullLogger<RingApiClient>.Instance);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _route;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> route) =>
            _route = request => Task.FromResult(route(request));
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> route) =>
            _route = route;
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            _route(request);
    }
}
