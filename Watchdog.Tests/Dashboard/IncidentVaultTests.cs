using System.Net;
using System.Net.Http.Json;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Domain;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Discovery;
using Watchdog.Tests.Persistence;

namespace Watchdog.Tests.Dashboard;

/// <summary>
/// Incident Vault: filtered list, detail timeline (alerts + overlapping health
/// + delivery/suppression), honest media note, household isolation, safe
/// fields, and JSON/CSV export through the real host.
/// </summary>
public class IncidentVaultTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-21T18:00:00Z");

    private sealed record Seed(Guid Backdoor, Guid Indoor, Guid Group1, Guid Group2, Guid LegacyAlert);

    private static Seed SeedData(WatchdogDbContext db)
    {
        db.Households.Add(new Household { Id = HouseholdA, CreatedAt = T0 });
        db.Households.Add(new Household { Id = HouseholdB, CreatedAt = T0 });
        var backdoor = Device(db, HouseholdA, "Backdoor");
        var indoor = Device(db, HouseholdA, "Indoor cam");
        var other = Device(db, HouseholdB, "Neighbor cam");

        var g1 = Guid.NewGuid();
        Alert(db, HouseholdA, backdoor, g1, "contact_sensor_faulted", null, T0);
        Alert(db, HouseholdA, indoor, g1, "motion_detected", "human", T0.AddSeconds(20));
        db.IncidentNotifications.Add(new IncidentNotification
        {
            Id = Guid.NewGuid(), GroupId = g1, HouseholdId = HouseholdA, FirstEventAt = T0,
            Status = IncidentNotificationStatus.Suppressed, SuppressedReason = "snoozed_all",
            CreatedAt = T0,
        });
        db.PushDeliveries.Add(new PushDelivery
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, DedupeKey = $"incident:{g1:N}",
            Title = "t", Body = "b", Url = "/", Status = PushDeliveryStatus.Sent,
            SentAt = T0.AddMinutes(1), CreatedAt = T0.AddMinutes(1),
        });
        // Overlapping health condition + health delivery inside the window.
        db.DeviceHealthConditions.Add(new DeviceHealthCondition
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, DeviceId = backdoor,
            Kind = HealthConditionKind.PoorSignal, Active = true,
            Since = T0.AddHours(-2), LastSampleAt = T0,
        });
        db.HealthNotifications.Add(new HealthNotification
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, DeviceId = backdoor,
            Kind = HealthConditionKind.PoorSignal, Transition = HealthTransition.PoorSignal,
            DedupeKey = "k1", OccurredAt = T0.AddSeconds(5),
            Status = HealthNotificationStatus.Suppressed, SuppressedReason = "quiet_hours",
            CreatedAt = T0,
        });

        var g2 = Guid.NewGuid();
        Alert(db, HouseholdA, indoor, g2, "motion_detected", null, T0.AddDays(1));

        // Legacy empty-group alert = its own singleton incident.
        var legacy = Alert(db, HouseholdA, backdoor, Guid.Empty, "button_press", null, T0.AddDays(2));

        // Another household's incident must never surface.
        Alert(db, HouseholdB, other, Guid.NewGuid(), "motion_detected", null, T0);
        db.SaveChanges();
        return new Seed(backdoor, indoor, g1, g2, legacy);
    }

    [Fact]
    public async Task List_groups_filters_and_isolates()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedData(db);
        var queries = new EfDashboardQueries(db);

        var all = await queries.GetIncidentsAsync(HouseholdA,
            new IncidentFilter(null, null, null, null, null, 50));
        Assert.Equal(3, all.Count); // g1, g2, legacy singleton; B excluded
        Assert.Equal(seed.LegacyAlert, all[0].GroupId); // newest first
        var first = all.Single(i => i.GroupId == seed.Group1);
        Assert.Equal(2, first.EventCount);
        Assert.Equal("suppressed", first.NotificationStatus);
        Assert.Equal("snoozed_all", first.SuppressedReason);
        Assert.Contains("Backdoor", first.DeviceNames);

        var byDevice = await queries.GetIncidentsAsync(HouseholdA,
            new IncidentFilter(seed.Backdoor, null, null, null, null, 50));
        Assert.Equal(2, byDevice.Count);

        var byType = await queries.GetIncidentsAsync(HouseholdA,
            new IncidentFilter(null, "button_press", null, null, null, 50));
        Assert.Single(byType);

        var bySearch = await queries.GetIncidentsAsync(HouseholdA,
            new IncidentFilter(null, null, null, null, "human", 50));
        Assert.Single(bySearch);

        var byDate = await queries.GetIncidentsAsync(HouseholdA,
            new IncidentFilter(null, null, T0.AddHours(12), T0.AddDays(1).AddHours(12), null, 50));
        Assert.Single(byDate);
        Assert.Equal(seed.Group2, byDate[0].GroupId);
    }

    [Fact]
    public async Task Detail_timeline_health_delivery_and_honest_media()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var seed = SeedData(db);
        var queries = new EfDashboardQueries(db);

        var detail = await queries.GetIncidentDetailAsync(HouseholdA, seed.Group1);
        Assert.NotNull(detail);
        Assert.Equal(2, detail!.Alerts.Count);
        Assert.Contains(detail.Timeline, t => t.Kind == "alert" && t.Title.Contains("human"));
        Assert.Contains(detail.Timeline, t => t.Kind == "health" && t.Title.Contains("Poor signal"));
        Assert.Contains(detail.Timeline,
            t => t.Kind == "health_delivery" && t.Detail!.Contains("quiet_hours"));
        Assert.Contains(detail.Timeline,
            t => t.Kind == "delivery" && t.Detail!.Contains("snoozed_all"));
        Assert.Contains(detail.Timeline, t => t.Kind == "push" && t.Detail!.StartsWith("Sent"));
        Assert.Contains("Fetch media", detail.MediaNote, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(detail.Media);
        Assert.Equal(detail.Timeline.OrderBy(t => t.At).Select(t => t.At),
            detail.Timeline.Select(t => t.At));

        // Cross-household and unknown groups resolve to null.
        Assert.Null(await queries.GetIncidentDetailAsync(HouseholdB, seed.Group1));
        Assert.Null(await queries.GetIncidentDetailAsync(HouseholdA, Guid.NewGuid()));
        // Legacy singleton resolves by alert id.
        Assert.NotNull(await queries.GetIncidentDetailAsync(HouseholdA, seed.LegacyAlert));
    }

    [Fact]
    public async Task Vault_api_requires_session_and_exports_safe_files()
    {
        using var factory = new DeviceApiTestFactory();
        var anon = factory.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anon.GetAsync("/api/vault/incidents")).StatusCode);

        var client = factory.NewClient();
        await client.PostAsJsonAsync("/auth/request-link", new { email = "vault@example.com" });
        var token = factory.Email.LastTokenFor("vault@example.com")!;
        await client.GetAsync($"/auth/verify?token={token}&format=json");
        var me = await (await client.GetAsync("/auth/me")).Content.ReadFromJsonAsync<MeDto>();

        var empty = await (await client.GetAsync("/api/vault/incidents"))
            .Content.ReadFromJsonAsync<List<IncidentSummaryView>>();
        Assert.Empty(empty!);

        // Seed one incident for this household and verify list/detail/export.
        var groupId = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            var device = Device(db, me!.HouseholdId, "Backdoor");
            Alert(db, me.HouseholdId, device, groupId, "motion_detected", "human", T0);
            await db.SaveChangesAsync();
            return true;
        });
        var list = await (await client.GetAsync("/api/vault/incidents?q=backdoor"))
            .Content.ReadFromJsonAsync<List<IncidentSummaryView>>();
        Assert.Single(list!);
        var json = await (await client.GetAsync($"/api/vault/incidents/{groupId}/export"))
            .Content.ReadAsStringAsync();
        Assert.Contains("Backdoor", json);
        Assert.DoesNotContain("ring-secret", json);
        var csv = await (await client.GetAsync($"/api/vault/incidents/{groupId}/export?format=csv"))
            .Content.ReadAsStringAsync();
        Assert.Contains("at_utc,kind,title,detail,device", csv);
        Assert.Contains("Motion (human)", csv);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/vault/incidents/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/vault/incidents/{Guid.NewGuid()}/export?format=csv")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.GetAsync(
                "/api/vault/incidents?from=2026-12-22T00:00:00Z&to=2026-12-21T00:00:00Z")).StatusCode);
        Assert.NotEqual(Guid.Empty, me!.HouseholdId);
    }

    private sealed record MeDto(Guid UserId, Guid HouseholdId);

    private static Guid Device(WatchdogDbContext db, Guid householdId, string name)
    {
        var id = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = id, HouseholdId = householdId, RingDeviceId = "ring-secret-" + id.ToString("N"),
            Name = name, PowerType = PowerType.LinePowered,
        });
        return id;
    }

    private static Guid Alert(
        WatchdogDbContext db, Guid householdId, Guid deviceId, Guid groupId,
        string eventType, string? subType, DateTimeOffset at)
    {
        var eventId = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId, ProviderEventId = "evt-" + eventId.ToString("N"),
            EventType = eventType, DeviceId = deviceId, HouseholdId = householdId,
            ReceivedAt = at, EventTimeUtc = at, SubType = subType,
            RawPayloadHash = "hash",
        });
        var alertId = Guid.NewGuid();
        db.Alerts.Add(new Alert
        {
            Id = alertId, HouseholdId = householdId, DeviceId = deviceId,
            WebhookEventId = eventId, Score = 0.5, ReasonCodes = eventType,
            GroupId = groupId, CreatedAt = at,
        });
        return alertId;
    }
}
