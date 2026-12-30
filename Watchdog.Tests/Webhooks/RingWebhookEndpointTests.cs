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

    // Fixed reference instant used wherever a test does not care about the exact
    // time; 2026-12-15T10:00:00Z == 1797148800000 ms since the Unix epoch.
    private const long DefaultTimestampMs = 1797148800000L;

    /// <summary>
    /// Builds the REAL Ring v1.1 webhook envelope. Device-scoped events (motion,
    /// button, online/offline, contact) carry the device id in
    /// <c>data.attributes.source</c> with <c>source_type:"devices"</c>. Pass
    /// <paramref name="device"/> = null for user/account-scoped events
    /// (app_integration_*, subscription_*) which use <c>source_type:"users"</c>
    /// and the account id as the source, with no device.
    /// </summary>
    private static string Envelope(
        string eventType,
        string eventId,
        string account = AccountId,
        string? device = MotionDeviceRingId,
        string? subType = null,
        long? timestampMs = DefaultTimestampMs)
    {
        var isDeviceScoped = device is not null;
        var source = isDeviceScoped ? device : account;
        var sourceType = isDeviceScoped ? "devices" : "users";

        var attrs = new StringBuilder();
        attrs.Append($"\"source\":\"{source}\",\"source_type\":\"{sourceType}\"");
        if (timestampMs is { } ms)
        {
            attrs.Append($",\"timestamp\":{ms}");
        }
        if (subType is not null)
        {
            attrs.Append($",\"sub_type\":\"{subType}\"");
        }

        return
            "{\"meta\":{\"version\":\"1.1\",\"time\":\"2026-12-15T10:00:00Z\"," +
            $"\"request_id\":\"{eventId}\",\"account_id\":\"{account}\"}}," +
            $"\"data\":{{\"id\":\"data-{eventId}\",\"type\":\"{eventType}\"," +
            $"\"attributes\":{{{attrs}}}}}}}";
    }

    private static string MotionBody(string eventId, string account = AccountId, string device = MotionDeviceRingId) =>
        Envelope("motion_detected", eventId, account, device);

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

        var body = Envelope("doorbell_dinged", "evt-unknown-type", device: MotionDeviceRingId, timestampMs: null);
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

        var body = Envelope("some_future_event", "evt-unknown-dup", device: MotionDeviceRingId, timestampMs: null);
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

        string Evt(string type, string id, DateTimeOffset time) =>
            Envelope(type, id, device: deviceRingId, timestampMs: time.ToUnixTimeMilliseconds());

        var at10 = DateTimeOffset.Parse("2026-12-15T10:00:00Z");
        var at11 = DateTimeOffset.Parse("2026-12-15T11:00:00Z");
        var at09 = DateTimeOffset.Parse("2026-12-15T09:00:00Z");

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(Evt("device_online", "on-1", at10)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(Evt("device_offline", "off-1", at11)))).StatusCode);
        // A LATE online stamped 09:00 arrives last; must NOT flip current state.
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(Evt("device_online", "on-late", at09)))).StatusCode);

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

        var body = Envelope("button_press", "evt-button", device: MotionDeviceRingId);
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
        var body = Envelope("motion_detected", "evt-subtype", device: MotionDeviceRingId, subType: "spaceship");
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

        var body = Envelope("app_integration_removed", "evt-removed", device: null, timestampMs: null);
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

        var activated = Envelope("subscription_activated", "evt-sub-on", device: null, subType: "paid", timestampMs: null);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(activated))).StatusCode);
        await factory.DrainOutboxAsync();

        var afterActivate = await factory.WithDbAsync(db =>
            db.Subscriptions.SingleAsync(s => s.HouseholdId == householdId));
        Assert.Equal("active", afterActivate.Status);
        Assert.Equal("paid", afterActivate.SubType);

        var deactivated = Envelope("subscription_deactivated", "evt-sub-off", device: null, subType: "paid", timestampMs: null);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(deactivated))).StatusCode);
        await factory.DrainOutboxAsync();

        var afterDeactivate = await factory.WithDbAsync(db =>
            db.Subscriptions.SingleAsync(s => s.HouseholdId == householdId));
        Assert.Equal("inactive", afterDeactivate.Status); // state only; no paid gate anywhere
    }

    [Fact]
    public async Task Motion_for_a_discovered_device_creates_an_alert_not_audit_only()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        // The device exists because discovery ran (seeded here): motion for it must
        // be device-scoped and create an alert — NOT fall through to audit-only.
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");

        var body = Envelope("motion_detected", "evt-motion-discovered", device: MotionDeviceRingId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        await factory.DrainOutboxAsync();

        var (event_, alerts, outboxPending) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.SingleAsync(e => e.ProviderEventId == "evt-motion-discovered"),
            await db.Alerts.CountAsync(),
            await db.WebhookOutbox.CountAsync(o => o.ProcessedAt == null)));

        Assert.NotNull(event_.DeviceId);   // bound to the discovered device (device-scoped)
        Assert.Equal(1, alerts);           // an alert, not audit-only
        Assert.Equal(0, outboxPending);    // side effect applied

        // Contrast: the SAME event for a NOT-discovered device is audit-only (no alert).
        var foreign = Envelope("motion_detected", "evt-motion-undiscovered", device: "not-discovered-device");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(foreign))).StatusCode);
        await factory.DrainOutboxAsync();
        Assert.Equal(1, await factory.WithDbAsync(db => db.Alerts.CountAsync())); // still just the one
    }

    [Fact]
    public async Task App_integration_added_lifecycle_payload_parses_and_audits_200()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId);

        // The exact shape Ring sends for the account-link lifecycle event
        // (amazon_vision_api/notifications/app_integration_added.md): a nested
        // v1.1 envelope with source_type "users" and NO device, timestamp in
        // epoch milliseconds.
        var body =
            "{\"meta\":{\"version\":\"1.1\",\"time\":\"2026-12-17T04:12:00Z\"," +
            $"\"request_id\":\"evt-app-added\",\"account_id\":\"{AccountId}\"}}," +
            "\"data\":{\"id\":\"data-app-added\",\"type\":\"app_integration_added\"," +
            $"\"attributes\":{{\"source\":\"{AccountId}\",\"source_type\":\"users\",\"timestamp\":1797148800000}}}}}}";

        var response = await client.SendAsync(SignedRequest(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The envelope parsed: an event row is stored for this household with no
        // device (account-scoped), and the dedupe key is meta.request_id.
        var stored = await factory.WithDbAsync(db =>
            db.WebhookEvents.SingleAsync(e => e.ProviderEventId == "evt-app-added"));
        Assert.Equal("app_integration_added", stored.EventType);
        Assert.Equal(householdId, stored.HouseholdId);
        Assert.Null(stored.DeviceId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1797148800000), stored.EventTimeUtc);

        // The side effect is a documented no-op (the link already exists from the
        // OAuth flow): draining must not error and must leave the link intact.
        await factory.DrainOutboxAsync();
        var link = await factory.WithDbAsync(db =>
            db.RingAccountLinks.SingleAsync(l => l.RingAccountId == AccountId));
        Assert.Null(link.UnlinkedAt);
    }

    [Fact]
    public async Task Contact_sensor_event_is_stored_and_surfaced_as_an_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Front Door Sensor");

        var body = Envelope("contact_sensor_faulted", "evt-contact", device: MotionDeviceRingId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        await factory.DrainOutboxAsync();

        var (events, alerts) = await factory.WithDbAsync(async db => (
            await db.WebhookEvents.CountAsync(e => e.ProviderEventId == "evt-contact"),
            await db.Alerts.CountAsync()));
        Assert.Equal(1, events); // stored (contact scope active)
        // Verified Alerts v1: contact-sensor events now surface in the feed so they
        // can join an incident group with nearby motion.
        Assert.Equal(1, alerts);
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

    [Fact]
    public async Task Cross_device_events_within_60s_share_one_incident_group()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");
        const string secondDeviceRingId = "ring-device-0002";
        await factory.SeedDeviceAsync(householdId, secondDeviceRingId, "Indoor cam");

        // Motion on device A, then contact on device B 30s later (within window).
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-g1", device: MotionDeviceRingId)))).StatusCode);
        factory.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("contact_sensor_faulted", "evt-g2", device: secondDeviceRingId)))).StatusCode);
        await factory.DrainOutboxAsync();

        var groups = await factory.WithDbAsync(db =>
            db.Alerts.Where(a => a.HouseholdId == householdId).Select(a => a.GroupId).ToListAsync());
        Assert.Equal(2, groups.Count);                 // two alerts preserved (one per event)
        Assert.Single(groups.Distinct());              // but a single incident group
    }

    [Fact]
    public async Task Events_more_than_60s_apart_form_separate_groups()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");

        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-w1", device: MotionDeviceRingId)))).StatusCode);
        // 61 seconds later: outside the 60s window -> a new incident group.
        factory.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-w2", device: MotionDeviceRingId)))).StatusCode);
        await factory.DrainOutboxAsync();

        var groups = await factory.WithDbAsync(db =>
            db.Alerts.Where(a => a.HouseholdId == householdId).Select(a => a.GroupId).ToListAsync());
        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups.Distinct().Count());    // two separate incidents
    }

    [Fact]
    public async Task Events_exactly_at_the_60s_boundary_group_together()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");

        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-b1", device: MotionDeviceRingId)))).StatusCode);
        // Exactly 60s: the window is inclusive, so this joins the same group.
        factory.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-b2", device: MotionDeviceRingId)))).StatusCode);
        await factory.DrainOutboxAsync();

        var groups = await factory.WithDbAsync(db =>
            db.Alerts.Where(a => a.HouseholdId == householdId).Select(a => a.GroupId).ToListAsync());
        Assert.Equal(2, groups.Count);
        Assert.Single(groups.Distinct());
    }

    [Fact]
    public async Task One_incident_notification_per_group_idempotent_under_duplicate_and_retry()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");

        // Two grouped motion events + a duplicate of the first.
        var first = Envelope("motion_detected", "evt-n1", device: MotionDeviceRingId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(first))).StatusCode);
        factory.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-n2", device: MotionDeviceRingId)))).StatusCode);
        // Duplicate delivery of the first event.
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(first))).StatusCode);

        // Drain twice to exercise an outbox re-run.
        await factory.DrainOutboxAsync();
        await factory.DrainOutboxAsync();

        var (groups, notifications) = await factory.WithDbAsync(async db => (
            await db.Alerts.Where(a => a.HouseholdId == householdId).Select(a => a.GroupId).Distinct().CountAsync(),
            await db.IncidentNotifications.CountAsync(n => n.HouseholdId == householdId)));

        Assert.Equal(1, groups);          // the two events grouped into one incident
        Assert.Equal(1, notifications);   // exactly one notification row for the group
    }

    [Fact]
    public async Task New_alert_does_not_join_a_legacy_empty_group_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, deviceId) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");

        // A pre-grouping alert exists with the EMPTY group id, timestamped "now".
        await factory.WithDbAsync<object?>(async db =>
        {
            var evt = new Watchdog.Core.Domain.WebhookEvent
            {
                Id = Guid.NewGuid(),
                ProviderEventId = "evt-legacy",
                EventType = "motion_detected",
                DeviceId = deviceId,
                HouseholdId = householdId,
                ReceivedAt = factory.Clock.UtcNow,
            };
            db.WebhookEvents.Add(evt);
            db.Alerts.Add(new Watchdog.Core.Domain.Alert
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                DeviceId = deviceId!.Value,
                WebhookEventId = evt.Id,
                Score = 0.5,
                ReasonCodes = "motion_detected",
                GroupId = Guid.Empty,          // legacy empty group
                CreatedAt = factory.Clock.UtcNow,
            });
            await db.SaveChangesAsync();
            return null;
        });

        // A fresh motion arrives within the 60s window of the legacy alert.
        factory.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(SignedRequest(Envelope("motion_detected", "evt-new", device: MotionDeviceRingId)))).StatusCode);
        await factory.DrainOutboxAsync();

        var newAlertGroup = await factory.WithDbAsync(db =>
            db.Alerts.Where(a => a.WebhookEventId != Guid.Empty)
                .Join(db.WebhookEvents, a => a.WebhookEventId, e => e.Id, (a, e) => new { a.GroupId, e.ProviderEventId })
                .Where(x => x.ProviderEventId == "evt-new")
                .Select(x => x.GroupId)
                .SingleAsync());

        // The new alert got its OWN non-empty group, not the legacy empty one.
        Assert.NotEqual(Guid.Empty, newAlertGroup);
    }

    [Fact]
    public async Task Duplicate_delivery_does_not_create_a_second_group_or_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        var (householdId, _) = await factory.SeedLinkedHouseholdAsync(AccountId, MotionDeviceRingId, "Backdoor");

        var body = Envelope("motion_detected", "evt-dup-group", device: MotionDeviceRingId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(SignedRequest(body))).StatusCode);
        // Drain twice to also exercise an outbox re-run.
        await factory.DrainOutboxAsync();
        await factory.DrainOutboxAsync();

        var groups = await factory.WithDbAsync(db =>
            db.Alerts.Where(a => a.HouseholdId == householdId).Select(a => a.GroupId).ToListAsync());
        Assert.Single(groups);                         // exactly one alert
        Assert.Single(groups.Distinct());              // exactly one group
    }
}
