using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Watchdog.Core.Domain;
using Watchdog.Core.Webhooks;

namespace Watchdog.Tests.Webhooks;

/// <summary>
/// End-to-end webhook tests through the REAL API host. They exercise the real
/// HMAC verification and the real unique-constraint catch on SQLite (which
/// enforces UNIQUE indexes), so they FAIL if either guard is reverted.
/// </summary>
public class RingWebhookEndpointTests
{
    private static readonly Guid DemoHouseholdId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private const string MotionDeviceRingId = "mock-ring-device-0001";

    private static WebhookSignatureVerifier Signer() =>
        new(Options.Create(new WebhookOptions
        {
            Secret = WebhookTestFactory.WebhookSecret,
            SignatureHeader = WebhookTestFactory.SignatureHeader,
            // Defaults (HMACSHA256 / hex) match production defaults.
        }));

    private static string MotionBody(string eventId) =>
        $$"""
        {"event_type":"motion_detected","device_id":"{{MotionDeviceRingId}}","event_id":"{{eventId}}","event_time":"2026-12-15T10:00:00Z"}
        """;

    private static async Task SeedDeviceAsync(WebhookTestFactory factory, string ringDeviceId)
    {
        await factory.WithDbAsync<object?>(async db =>
        {
            if (!await db.Households.AnyAsync(h => h.Id == DemoHouseholdId))
            {
                db.Households.Add(new Household { Id = DemoHouseholdId, CreatedAt = factory.Clock.UtcNow });
            }
            if (!await db.Devices.AnyAsync(d => d.HouseholdId == DemoHouseholdId && d.RingDeviceId == ringDeviceId))
            {
                db.Devices.Add(new Device
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = DemoHouseholdId,
                    RingDeviceId = ringDeviceId,
                    Name = "Front Door",
                    PowerType = PowerType.Battery,
                });
            }
            await db.SaveChangesAsync();
            return null;
        });
    }

    private static HttpRequestMessage SignedRequest(string body)
    {
        var raw = Encoding.UTF8.GetBytes(body);
        var signature = Signer().ComputeSignature(raw);
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/ring")
        {
            Content = new ByteArrayContent(raw),
        };
        request.Headers.TryAddWithoutValidation(WebhookTestFactory.SignatureHeader, signature);
        return request;
    }

    [Fact]
    public async Task Signed_motion_delivered_twice_stores_one_event_and_one_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await SeedDeviceAsync(factory, MotionDeviceRingId);

        var body = MotionBody("evt-motion-123");

        var first = await client.SendAsync(SignedRequest(body));
        var second = await client.SendAsync(SignedRequest(body));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode); // duplicate is success, not error

        // Ingest is transactional; side effects run from the outbox. Exactly one
        // outbox row should exist (duplicate enqueued nothing), and draining it
        // must create exactly one alert.
        var pendingOutbox = await factory.WithDbAsync(db =>
            db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null));
        Assert.Equal(1, pendingOutbox);

        var processed = await factory.DrainOutboxAsync();
        Assert.Equal(1, processed);

        var (events, alerts, processedOutbox) = await factory.WithDbAsync(async db =>
        {
            var e = await db.WebhookEvents.CountAsync(x => x.ProviderEventId == "evt-motion-123");
            var a = await db.Alerts.CountAsync();
            var po = await db.WebhookOutbox.CountAsync(o => o.ProcessedAt != null);
            return (e, a, po);
        });

        Assert.Equal(1, events); // exactly ONE row despite two deliveries
        Assert.Equal(1, alerts); // exactly ONE alert
        Assert.Equal(1, processedOutbox); // outbox row stamped processed

        // Draining again is a no-op (idempotent): still one alert.
        Assert.Equal(0, await factory.DrainOutboxAsync());
        var alertsAfter = await factory.WithDbAsync(db => db.Alerts.CountAsync());
        Assert.Equal(1, alertsAfter);
    }

    [Fact]
    public async Task Bad_signature_returns_401_and_stores_nothing()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await SeedDeviceAsync(factory, MotionDeviceRingId);

        var raw = Encoding.UTF8.GetBytes(MotionBody("evt-bad-sig"));
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/ring")
        {
            Content = new ByteArrayContent(raw),
        };
        // Wrong signature.
        request.Headers.TryAddWithoutValidation(
            WebhookTestFactory.SignatureHeader, "deadbeefdeadbeefdeadbeefdeadbeef");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var (events, alerts) = await factory.WithDbAsync(async db =>
            (await db.WebhookEvents.CountAsync(), await db.Alerts.CountAsync()));

        Assert.Equal(0, events); // nothing stored
        Assert.Equal(0, alerts);
    }

    [Fact]
    public async Task Missing_signature_is_rejected_401()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();

        var raw = Encoding.UTF8.GetBytes(MotionBody("evt-no-sig"));
        var response = await client.PostAsync("/webhooks/ring", new ByteArrayContent(raw));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_event_type_returns_200_and_stores_nothing()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();

        var body = """{"event_type":"doorbell_dinged","device_id":"mock-ring-device-0001"}""";
        var response = await client.SendAsync(SignedRequest(body));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var events = await factory.WithDbAsync(db => db.WebhookEvents.CountAsync());
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task Online_then_offline_writes_samples_and_updates_state_out_of_order_safe()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        const string deviceRingId = "mock-ring-device-0002";
        await SeedDeviceAsync(factory, deviceRingId);

        // online at 10:00, then offline at 11:00 (in order) -> current = offline.
        var online = $$"""{"event_type":"device_online","device_id":"{{deviceRingId}}","event_id":"on-1","event_time":"2026-12-15T10:00:00Z"}""";
        var offline = $$"""{"event_type":"device_offline","device_id":"{{deviceRingId}}","event_id":"off-1","event_time":"2026-12-15T11:00:00Z"}""";

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(online))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(offline))).StatusCode);

        // A LATE online event stamped 09:00 arrives last; it must NOT flip current
        // state back to online (out-of-order must not corrupt current state).
        var lateOnline = $$"""{"event_type":"device_online","device_id":"{{deviceRingId}}","event_id":"on-late","event_time":"2026-12-15T09:00:00Z"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(lateOnline))).StatusCode);

        // Apply the enqueued side effects in delivery order.
        await factory.DrainOutboxAsync();

        var (sampleCount, lastOnline) = await factory.WithDbAsync(async db =>
        {
            var device = await db.Devices.SingleAsync(d => d.RingDeviceId == deviceRingId);
            var count = await db.HealthSamples.CountAsync(s => s.DeviceId == device.Id);
            return (count, device.LastOnlineState);
        });

        Assert.Equal(3, sampleCount); // every webhook wrote a health sample
        Assert.Equal(false, lastOnline); // still offline despite the late online event
    }

    [Fact]
    public async Task Ingest_commits_event_and_outbox_but_no_side_effect_until_drained()
    {
        // Proves the transactional-outbox contract and crash recovery: after the
        // HTTP 200, the event + a PENDING outbox row exist but NO alert yet. A
        // crash here would leave exactly this state; the processor recovers it.
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await SeedDeviceAsync(factory, MotionDeviceRingId);

        var response = await client.SendAsync(SignedRequest(MotionBody("evt-crash-1")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (events, pending, alertsBefore) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-crash-1"),
            await db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null),
            await db.Alerts.CountAsync()));

        Assert.Equal(1, events);        // event committed
        Assert.Equal(1, pending);       // outbox work recorded, still pending
        Assert.Equal(0, alertsBefore);  // side effect NOT yet applied

        // "Restart": the processor drains the pending outbox and applies it once.
        var processed = await factory.DrainOutboxAsync();
        Assert.Equal(1, processed);

        var (alertsAfter, pendingAfter) = await factory.WithDbAsync(async db => (
            await db.Alerts.CountAsync(),
            await db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null)));

        Assert.Equal(1, alertsAfter);   // recovered: exactly one alert
        Assert.Equal(0, pendingAfter);  // nothing left pending
    }

    [Fact]
    public async Task Duplicate_delivery_enqueues_no_second_outbox_row()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await SeedDeviceAsync(factory, MotionDeviceRingId);

        var body = MotionBody("evt-dup-outbox");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);

        var (events, outboxRows) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-dup-outbox"),
            await db.WebhookOutbox.CountAsync()));

        Assert.Equal(1, events);     // one event
        Assert.Equal(1, outboxRows); // one outbox row — duplicate enqueued nothing
    }
}
