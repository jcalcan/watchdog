using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Watchdog.Tests.Webhooks;

/// <summary>
/// Webhook RECEIPT-diagnostic tests. They prove the controller emits safe,
/// structural log lines for every delivery (received before validation,
/// signature valid/invalid, parse ok/failed, outcome category, side-effect
/// alert-created) and returns the DOCUMENTED status codes. The logs carry no
/// payload values, ids, tokens, secrets, or signature values.
/// </summary>
public class RingWebhookDiagnosticsTests
{
    private const string AccountId = "ring-account-abc";
    private const string DeviceRingId = "ring-device-0001";

    /// <summary>A real v1.1 motion envelope for a device-scoped event.</summary>
    private static string MotionEnvelope(string eventId, string account = AccountId, string device = DeviceRingId) =>
        "{\"meta\":{\"version\":\"1.1\",\"time\":\"2026-12-15T10:00:00Z\"," +
        $"\"request_id\":\"{eventId}\",\"account_id\":\"{account}\"}}," +
        $"\"data\":{{\"id\":\"data-{eventId}\",\"type\":\"motion_detected\"," +
        $"\"attributes\":{{\"source\":\"{device}\",\"source_type\":\"devices\",\"timestamp\":1797148800000}}}}}}";

    private static HttpRequestMessage Signed(WebhookTestFactory factory, string body)
    {
        var raw = Encoding.UTF8.GetBytes(body);
        using var scope = factory.Services.CreateScope();
        var verifier = scope.ServiceProvider
            .GetRequiredService<Watchdog.Core.Webhooks.WebhookSignatureVerifier>();
        var signature = verifier.ComputeSignature(raw);
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/ring")
        {
            Content = new ByteArrayContent(raw),
        };
        request.Headers.TryAddWithoutValidation(WebhookTestFactory.SignatureHeader, signature);
        return request;
    }

    [Fact]
    public async Task Receipt_is_logged_before_validation_with_safe_structural_facts()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, DeviceRingId);

        var response = await client.SendAsync(Signed(factory, MotionEnvelope("evt-receipt")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Receipt line emitted BEFORE validation: content length + signature-header
        // presence + a 'received' category. No signature value is logged.
        Assert.Contains("Webhook receipt:", factory.Logs.All());
        Assert.Contains("result=received", factory.Logs.All());
        Assert.Contains("signature_header_present=True", factory.Logs.All());
        Assert.Contains("content_length=", factory.Logs.All());
    }

    [Fact]
    public async Task Valid_signed_motion_logs_signature_valid_parse_ok_stored_and_alert()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, DeviceRingId, "Backdoor");

        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(Signed(factory, MotionEnvelope("evt-ok")))).StatusCode);
        await factory.DrainOutboxAsync();

        var logs = factory.Logs.All();
        Assert.Contains("Webhook signature: result=valid.", logs);
        Assert.Contains("Webhook parse: result=ok, event_type=motion_detected.", logs);
        Assert.Contains("Webhook outcome: result=stored.", logs);
        Assert.Contains("alert_created=True", logs);
    }

    [Fact]
    public async Task Invalid_signature_logs_invalid_category_and_returns_401()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, DeviceRingId);

        var raw = Encoding.UTF8.GetBytes(MotionEnvelope("evt-bad-sig"));
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/ring")
        {
            Content = new ByteArrayContent(raw),
        };
        request.Headers.TryAddWithoutValidation(
            WebhookTestFactory.SignatureHeader, "deadbeefdeadbeefdeadbeefdeadbeef");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Webhook signature: result=invalid", factory.Logs.All());
        // The receipt line still fired first, and it recorded a present header.
        Assert.Contains("result=received", factory.Logs.All());
        Assert.Contains("signature_header_present=True", factory.Logs.All());
    }

    [Fact]
    public async Task Missing_signature_header_is_logged_present_false_and_401()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();

        var raw = Encoding.UTF8.GetBytes(MotionEnvelope("evt-no-sig"));
        var response = await client.PostAsync("/webhooks/ring", new ByteArrayContent(raw));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("signature_header_present=False", factory.Logs.All());
        Assert.Contains("Webhook signature: result=invalid", factory.Logs.All());
    }

    [Fact]
    public async Task Malformed_but_signed_body_logs_parse_failed_and_returns_200_not_4xx()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, DeviceRingId);

        // Signed but not a parseable Ring envelope. Must be 200 (never a 4xx) so a
        // valid Ring lifecycle variant can never trip the WAF disable threshold.
        var response = await client.SendAsync(Signed(factory, "{\"not\":\"a ring envelope\"}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var logs = factory.Logs.All();
        Assert.Contains("Webhook signature: result=valid.", logs);
        Assert.Contains("Webhook parse: result=failed", logs);
        Assert.Contains("Webhook outcome: result=parse_failed.", logs);
    }

    [Fact]
    public async Task Unknown_account_logs_audit_only_outcome_and_200()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        // No linked household for this account id -> audit-only.

        var response = await client.SendAsync(
            Signed(factory, MotionEnvelope("evt-audit", account: "no-such-account")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Webhook outcome: result=audit_only.", factory.Logs.All());
    }

    [Fact]
    public async Task Duplicate_delivery_logs_duplicate_outcome_and_200()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, DeviceRingId);

        var body = MotionEnvelope("evt-dup");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Signed(factory, body))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Signed(factory, body))).StatusCode);

        Assert.Contains("Webhook outcome: result=duplicate.", factory.Logs.All());
    }

    [Fact]
    public async Task Diagnostic_logs_never_contain_payload_values_ids_or_signature()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await factory.SeedLinkedHouseholdAsync(AccountId, DeviceRingId);

        var request = Signed(factory, MotionEnvelope("evt-privacy"));
        var signatureValue = request.Headers.GetValues(WebhookTestFactory.SignatureHeader).Single();
        await client.SendAsync(request);
        await factory.DrainOutboxAsync();

        var logs = factory.Logs.All();
        Assert.DoesNotContain(AccountId, logs);          // no Ring account id
        Assert.DoesNotContain(DeviceRingId, logs);       // no Ring device id
        Assert.DoesNotContain("evt-privacy", logs);      // no request_id / dedupe key
        Assert.DoesNotContain(signatureValue, logs);     // no signature value
        // The event TYPE (a Ring category string) is allowed and expected.
        Assert.Contains("event_type=motion_detected", logs);
    }
}
