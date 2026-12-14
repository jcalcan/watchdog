using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Watchdog.Core.Webhooks;

namespace Watchdog.Tests.Webhooks;

/// <summary>
/// End-to-end webhook tests through the REAL API host. They exercise real HMAC
/// verification, account/device ownership resolution (W3), audit-only handling
/// (W4), and the transactional outbox (W2/W5) on SQLite (which enforces UNIQUE
/// indexes), so they fail if any guard is reverted.
///
/// Every signed payload carries account_id; the household is resolved from it
/// through ring_account_links — there is no demo household.
/// </summary>
public class RingWebhookEndpointTests
{
    private const string AccountId = "ring-account-abc";
    private const string MotionDeviceRingId = "ring-device-0001";

    private static WebhookSignatureVerifier Signer() =>
        new(Options.Create(new WebhookOptions
        {
            Secret = WebhookTestFactory.WebhookSecret,
            SignatureHeader = WebhookTestFactory.SignatureHeader,
        }));

    private static string MotionBody(string eventId, string account = AccountId, string device = MotionDeviceRingId) =>
        $$"""
        {"event_type":"motion_detected","account_id":"{{account}}","device_id":"{{device}}","event_id":"{{eventId}}","event_time":"2026-12-15T10:00:00Z"}
        """;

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
    public async Task Happy_path_motion_stored_once_and_one_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = MotionBody("evt-motion-123");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);

        var pendingOutbox = await factory.WithDbAsync(db => db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null));
        Assert.Equal(1, pendingOutbox); // duplicate enqueued nothing

        Assert.Equal(1, await factory.DrainOutboxAsync());

        var (events, alerts) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(x => x.ProviderEventId == "evt-motion-123"),
            await db.Alerts.CountAsync()));
        Assert.Equal(1, events);
        Assert.Equal(1, alerts);

        Assert.Equal(0, await factory.DrainOutboxAsync()); // idempotent
        Assert.Equal(1, await factory.WithDbAsync(db => db.Alerts.CountAsync()));
    }

    [Fact]
    public async Task Bad_signature_returns_401_and_stores_nothing()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var raw = Encoding.UTF8.GetBytes(MotionBody("evt-bad-sig"));
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/ring")
        {
            Content = new ByteArrayContent(raw),
        };
        request.Headers.TryAddWithoutValidation(
            WebhookTestFactory.SignatureHeader, "deadbeefdeadbeefdeadbeefdeadbeef");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var (events, alerts) = await factory.WithDbAsync(async db =>
            (await db.WebhookEvents.CountAsync(), await db.Alerts.CountAsync()));
        Assert.Equal(0, events);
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
    public async Task Unknown_account_stores_audit_row_200_no_side_effect()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        // No linked household for this account id.

        var body = MotionBody("evt-unknown-acct", account: "no-such-account");
        var response = await client.SendAsync(SignedRequest(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (events, outbox, alerts) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-unknown-acct"),
            await db.WebhookOutbox.CountAsync(),
            await db.Alerts.CountAsync()));

        Assert.Equal(1, events);  // minimal audit row
        Assert.Equal(0, outbox);  // NO side-effect work
        Assert.Equal(0, alerts);  // no downstream action
    }

    [Fact]
    public async Task Foreign_device_stores_audit_row_200_no_side_effect()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        // Account is linked, but the device id is not owned by that household.
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = MotionBody("evt-foreign-dev", device: "not-my-device");
        var response = await client.SendAsync(SignedRequest(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (outbox, alerts) = await factory.WithDbAsync(async db => (
            await db.WebhookOutbox.CountAsync(),
            await db.Alerts.CountAsync()));
        Assert.Equal(0, outbox); // no side-effect work for a foreign device
        Assert.Equal(0, alerts);
    }

    [Fact]
    public async Task Unknown_event_type_stores_one_minimal_audit_row_no_downstream()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = $$"""{"event_type":"doorbell_dinged","account_id":"{{AccountId}}","device_id":"{{MotionDeviceRingId}}","event_id":"evt-unknown-type"}""";
        var response = await client.SendAsync(SignedRequest(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (events, outbox, alerts, samples) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-unknown-type"),
            await db.WebhookOutbox.CountAsync(),
            await db.Alerts.CountAsync(),
            await db.HealthSamples.CountAsync()));

        Assert.Equal(1, events);  // exactly one minimal audit row
        Assert.Equal(0, outbox);  // no side-effect work
        Assert.Equal(0, alerts);  // no alert
        Assert.Equal(0, samples); // no health sample

        // The stored audit row keeps only minimal fields; no device attached.
        var stored = await factory.WithDbAsync(db =>
            db.WebhookEvents.SingleAsync(e => e.ProviderEventId == "evt-unknown-type"));
        Assert.Equal("doorbell_dinged", stored.EventType);
        Assert.Null(stored.DeviceId);
        Assert.Null(stored.EventTimeUtc);
        Assert.False(string.IsNullOrEmpty(stored.RawPayloadHash));

        // The full payload is NOT stored: raw_payload_hash is a 64-char SHA-256
        // hex digest, and it does not contain the body text.
        Assert.Equal(64, stored.RawPayloadHash!.Length);
        Assert.DoesNotContain("doorbell_dinged", stored.RawPayloadHash);
        Assert.DoesNotContain(MotionDeviceRingId, stored.RawPayloadHash);
    }

    [Fact]
    public async Task Unknown_event_duplicate_delivery_stays_one_audit_row()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = $$"""{"event_type":"some_future_event","account_id":"{{AccountId}}","device_id":"{{MotionDeviceRingId}}","event_id":"evt-unknown-dup"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);

        var (events, outbox) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-unknown-dup"),
            await db.WebhookOutbox.CountAsync()));
        Assert.Equal(1, events); // duplicate audit delivery dedupes to one row
        Assert.Equal(0, outbox); // still no side-effect work
    }

    [Fact]
    public async Task Ingest_commits_event_and_outbox_but_no_side_effect_until_drained()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var response = await client.SendAsync(SignedRequest(MotionBody("evt-crash-1")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (events, pending, alertsBefore) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-crash-1"),
            await db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null),
            await db.Alerts.CountAsync()));
        Assert.Equal(1, events);
        Assert.Equal(1, pending);
        Assert.Equal(0, alertsBefore); // side effect NOT yet applied (crash-safe)

        Assert.Equal(1, await factory.DrainOutboxAsync());

        var (alertsAfter, pendingAfter) = await factory.WithDbAsync(async db => (
            await db.Alerts.CountAsync(),
            await db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null)));
        Assert.Equal(1, alertsAfter);
        Assert.Equal(0, pendingAfter);
    }

    [Fact]
    public async Task Online_then_offline_writes_samples_and_updates_state_out_of_order_safe()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        const string deviceRingId = "ring-device-0002";
        await factory.SeedLinkedHouseholdAsync(AccountId, deviceRingId, "Backyard");

        string Evt(string type, string id, string time) =>
            $$"""{"event_type":"{{type}}","account_id":"{{AccountId}}","device_id":"{{deviceRingId}}","event_id":"{{id}}","event_time":"{{time}}"}""";

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(Evt("device_online", "on-1", "2026-12-15T10:00:00Z")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(Evt("device_offline", "off-1", "2026-12-15T11:00:00Z")))).StatusCode);
        // A LATE online stamped 09:00 arrives last; must NOT flip current state.
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(Evt("device_online", "on-late", "2026-12-15T09:00:00Z")))).StatusCode);

        await factory.DrainOutboxAsync();

        var (sampleCount, lastOnline) = await factory.WithDbAsync(async db =>
        {
            var device = await db.Devices.SingleAsync(d => d.RingDeviceId == deviceRingId);
            var count = await db.HealthSamples.CountAsync(s => s.DeviceId == device.Id);
            return (count, device.LastOnlineState);
        });

        Assert.Equal(3, sampleCount);     // every webhook wrote a sample
        Assert.False(lastOnline);         // still offline despite the late online event
    }

    [Fact]
    public async Task Button_press_creates_one_alert_ranked_above_motion()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = $$"""{"event_type":"button_press","account_id":"{{AccountId}}","device_id":"{{MotionDeviceRingId}}","event_id":"evt-button","event_time":"2026-12-15T10:00:00Z"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        await factory.DrainOutboxAsync();

        var alert = await factory.WithDbAsync(db => db.Alerts.SingleAsync());
        Assert.Equal("button_press", alert.ReasonCodes);
        Assert.Equal(1.0, alert.Score); // button ranked above motion (0.5)
    }

    [Fact]
    public async Task Motion_unknown_subtype_is_preserved_in_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        // A sub_type we do not recognize must be passed through, not dropped.
        var body = $$"""{"event_type":"motion_detected","account_id":"{{AccountId}}","device_id":"{{MotionDeviceRingId}}","event_id":"evt-subtype","sub_type":"spaceship","event_time":"2026-12-15T10:00:00Z"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        await factory.DrainOutboxAsync();

        var (storedSubType, reason) = await factory.WithDbAsync(async db =>
        {
            var evt = await db.WebhookEvents.SingleAsync(e => e.ProviderEventId == "evt-subtype");
            var alert = await db.Alerts.SingleAsync();
            return (evt.SubType, alert.ReasonCodes);
        });

        Assert.Equal("spaceship", storedSubType);              // preserved on the event
        Assert.Equal("motion_detected:spaceship", reason);     // carried into the alert
    }

    [Fact]
    public async Task App_integration_removed_deletes_tokens_and_stops_polling()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = $$"""{"event_type":"app_integration_removed","account_id":"{{AccountId}}","event_id":"evt-removed"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        await factory.DrainOutboxAsync();

        var link = await factory.WithDbAsync(db =>
            db.RingAccountLinks.SingleAsync(l => l.RingAccountId == AccountId));
        Assert.NotNull(link.UnlinkedAt);                 // polling stops (link unlinked)
        Assert.Equal(string.Empty, link.EncryptedAccessToken);  // tokens deleted
        Assert.Equal(string.Empty, link.EncryptedRefreshToken);
    }

    [Fact]
    public async Task Subscription_activated_then_deactivated_stores_state_only()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var activated = $$"""{"event_type":"subscription_activated","account_id":"{{AccountId}}","event_id":"evt-sub-on","sub_type":"paid"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(activated))).StatusCode);
        await factory.DrainOutboxAsync();

        var afterActivate = await factory.WithDbAsync(db =>
            db.Subscriptions.SingleAsync(s => s.HouseholdId == householdId));
        Assert.Equal("active", afterActivate.Status);
        Assert.Equal("paid", afterActivate.SubType);

        var deactivated = $$"""{"event_type":"subscription_deactivated","account_id":"{{AccountId}}","event_id":"evt-sub-off","sub_type":"paid"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(deactivated))).StatusCode);
        await factory.DrainOutboxAsync();

        var afterDeactivate = await factory.WithDbAsync(db =>
            db.Subscriptions.SingleAsync(s => s.HouseholdId == householdId));
        Assert.Equal("inactive", afterDeactivate.Status); // state only; no paid gate anywhere
    }

    [Fact]
    public async Task Contact_sensor_event_is_stored_under_contact_scope_no_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Front Door Sensor");

        var body = $$"""{"event_type":"contact_sensor_faulted","account_id":"{{AccountId}}","device_id":"{{MotionDeviceRingId}}","event_id":"evt-contact","event_time":"2026-12-15T10:00:00Z"}""";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        await factory.DrainOutboxAsync();

        var (events, alerts) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-contact"),
            await db.Alerts.CountAsync()));
        Assert.Equal(1, events); // stored (contact scope active)
        Assert.Equal(0, alerts); // no alert in Week 1
    }

    [Fact]
    public async Task Duplicate_delivery_enqueues_no_second_outbox_row()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        var body = MotionBody("evt-dup-outbox");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);

        var (events, outboxRows) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-dup-outbox"),
            await db.WebhookOutbox.CountAsync()));
        Assert.Equal(1, events);
        Assert.Equal(1, outboxRows);
    }
}
