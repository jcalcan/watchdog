using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Ring;
using Watchdog.Infrastructure.Ring;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Ring;

/// <summary>
/// LA1–LA5 contract tests for the live <see cref="RingApiClient"/>. They drive it
/// against a stubbed HTTP handler with recorded JSON fixtures — NO network, NO
/// real secrets (placeholder tokens only). They assert both the request shape
/// (method, URL, headers, body encoding) and the parsed response.
/// </summary>
public class RingApiClientContractTests
{
    private const string Api = "https://api.example.test";    // stands in for api.amazonvision.com
    private const string Auth = "https://auth.example.test";  // stands in for oauth.ring.com

    private static RingApiClient Build(FakeHttpMessageHandler handler)
    {
        var http = new HttpClient(handler);
        var options = new RingApiOptions
        {
            BaseUrl = Api,
            AuthBaseUrl = Auth,
            ClientId = "test-client-id",
            ClientSecret = "test-client-secret",
        };
        return new RingApiClient(http, options, NullLogger<RingApiClient>.Instance);
    }

    [Fact]
    public async Task LA1_token_exchange_posts_form_body_and_parses_tokens()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"at-123","refresh_token":"rt-456","expires_in":14400,"scope":"ava.v1:read","token_type":"Bearer"}""",
            null));
        var client = Build(handler);

        var result = await client.ExchangeAuthorizationCodeAsync("auth-code-xyz");

        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal($"{Auth}/oauth/token", req.RequestUri!.ToString());
        Assert.Equal("application/x-www-form-urlencoded", req.Content!.Headers.ContentType!.MediaType);
        var body = handler.RequestBodies.Single()!;
        Assert.Contains("grant_type=authorization_code", body);
        Assert.Contains("code=auth-code-xyz", body);
        Assert.Contains("client_id=test-client-id", body);     // client auth in BODY
        Assert.Contains("client_secret=test-client-secret", body);
        Assert.Null(req.Headers.Authorization);                // not HTTP Basic

        Assert.Equal("at-123", result.AccessToken);
        Assert.Equal("rt-456", result.RefreshToken);
        Assert.Equal("ava.v1:read", result.Scopes);
    }

    [Fact]
    public async Task LA1_refresh_uses_refresh_grant_and_rotates()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"at-new","refresh_token":"rt-rotated","expires_in":14400,"scope":"ava.v1:read"}""",
            null));
        var client = Build(handler);

        var result = await client.RefreshTokenAsync("rt-old");

        var body = handler.RequestBodies.Single()!;
        Assert.Contains("grant_type=refresh_token", body);
        Assert.Contains("refresh_token=rt-old", body);
        Assert.Equal("rt-rotated", result.RefreshToken); // rotation
    }

    [Fact]
    public async Task LA2_users_me_sends_bearer_and_parses_account_id()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"data":{"type":"users","id":"ring-account-9"}}""", null));
        var client = Build(handler);

        var accountId = await client.GetAccountIdAsync("at-123");

        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal($"{Api}/v1/users/me", req.RequestUri!.ToString());
        Assert.Equal("Bearer at-123", req.Headers.Authorization?.ToString());
        Assert.Equal("ring-account-9", accountId);
    }

    [Fact]
    public async Task LA3_claim_posts_then_patches_with_bearer_and_json()
    {
        var handler = new FakeHttpMessageHandler(req => req.Method == HttpMethod.Post
            ? (HttpStatusCode.OK, """{"status":"awaiting"}""", null)
            : (HttpStatusCode.OK, """{"account_identifier":"wd:u","status":"completed","updated_at":"2026-12-15T00:00:00Z"}""", null));
        var client = Build(handler);

        await client.ConfirmAccountLinkAsync("at-123", "wd:u", "nonce-abc");
        await client.CompleteAppIntegrationAsync("at-123", "wd:u");

        var post = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal($"{Api}/v1/accounts/me/app-integrations", post.RequestUri!.ToString());
        Assert.Equal("Bearer at-123", post.Headers.Authorization?.ToString());
        Assert.Contains("nonce-abc", handler.RequestBodies[0]);

        var patch = handler.Requests[1];
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Contains("completed", handler.RequestBodies[1]);
    }

    [Fact]
    public async Task LA3_error_status_is_mapped_without_leaking_secrets()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.BadRequest,
            """{"errors":[{"status":"400","title":"Invalid Nonce"}]}""", null));
        var client = Build(handler);

        var ex = await Assert.ThrowsAsync<RingApiException>(
            () => client.ConfirmAccountLinkAsync("at-secret", "wd:u", "bad-nonce"));
        Assert.Equal(400, ex.StatusCode);
        Assert.DoesNotContain("at-secret", ex.Message); // no token leak
        Assert.DoesNotContain("bad-nonce", ex.Message);
    }

    [Fact]
    public async Task LA4_discovery_parses_jsonapi_and_derives_power_type()
    {
        // Device 1 has a battery capability (battery), device 2 does not (line-powered).
        const string body = """
        {
          "data": [
            {"id":"dev-1","attributes":{"name":"Front Door"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-1"}}}},
            {"id":"dev-2","attributes":{"name":"Driveway"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-2"}}}}
          ],
          "included": [
            {"type":"device-capabilities","id":"cap-1","attributes":{"battery_status":{"supported":true}}},
            {"type":"device-capabilities","id":"cap-2","attributes":{"battery_status":null}}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, body, null));
        var client = Build(handler);

        var devices = await client.DiscoverDevicesAsync("at-123");

        var req = handler.Requests.Single();
        Assert.Equal($"{Api}/v1/devices?include=status,capabilities", req.RequestUri!.ToString());
        Assert.Equal(2, devices.Count);
        Assert.Equal(PowerType.Battery, devices.Single(d => d.RingDeviceId == "dev-1").PowerType);
        Assert.Equal(PowerType.LinePowered, devices.Single(d => d.RingDeviceId == "dev-2").PowerType);
        Assert.All(devices, d => Assert.Null(d.Kind)); // no documented kind field (OH#19)
    }

    [Fact]
    public async Task D1_discovery_maps_camera_doorbell_contact_and_missing_battery()
    {
        // doorbell (battery), camera (line-powered), contact sensor (battery),
        // and a device whose capabilities are missing entirely (power Unknown).
        const string body = """
        {
          "data": [
            {"id":"doorbell-1","attributes":{"name":"Front Doorbell"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-db"}}}},
            {"id":"camera-1","attributes":{"name":"Driveway Cam"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-cam"}}}},
            {"id":"contact-1","attributes":{"name":"Back Door Sensor"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-contact"}}}},
            {"id":"nocaps-1","attributes":{"name":"Mystery Device"},
             "relationships":{}}
          ],
          "included": [
            {"type":"device-capabilities","id":"cap-db","attributes":{"battery_status":{"supported":true},"button_press":{"supported":true}}},
            {"type":"device-capabilities","id":"cap-cam","attributes":{"battery_status":null,"video":{"codecs":["HEVC"]}}},
            {"type":"device-capabilities","id":"cap-contact","attributes":{"battery_status":{"supported":true},"contact_detection":{"supported":true}}}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, body, null));
        var client = Build(handler);

        var devices = await client.DiscoverDevicesAsync("at-123");

        Assert.Equal(4, devices.Count);
        Assert.Equal(PowerType.Battery, devices.Single(d => d.RingDeviceId == "doorbell-1").PowerType);
        Assert.Equal(PowerType.LinePowered, devices.Single(d => d.RingDeviceId == "camera-1").PowerType);
        Assert.Equal(PowerType.Battery, devices.Single(d => d.RingDeviceId == "contact-1").PowerType);
        // No capabilities relationship at all -> power type cannot be derived -> Unknown.
        Assert.Equal(PowerType.Unknown, devices.Single(d => d.RingDeviceId == "nocaps-1").PowerType);
    }

    [Fact]
    public async Task D1_discovery_ignores_unknown_fields_and_duplicate_included()
    {
        // Unknown top-level and attribute fields must be ignored; a duplicate
        // included capability id must not break mapping.
        const string body = """
        {
          "meta": {"time":"2026-12-16T00:00:00Z"},
          "links": {"self":"/v1/devices"},
          "data": [
            {"id":"dev-x","type":"devices","attributes":{"name":"X","future_field":"ignored"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-x"}}},
             "unknown_rel":{"data":null}}
          ],
          "included": [
            {"type":"device-capabilities","id":"cap-x","attributes":{"battery_status":{"supported":true}}},
            {"type":"device-capabilities","id":"cap-x","attributes":{"battery_status":{"supported":true}}},
            {"type":"some-future-type","id":"z-1","attributes":{"whatever":true}}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, body, null));
        var client = Build(handler);

        var devices = await client.DiscoverDevicesAsync("at-123");
        var dev = Assert.Single(devices);
        Assert.Equal("dev-x", dev.RingDeviceId);
        Assert.Equal("X", dev.Name);
        Assert.Equal(PowerType.Battery, dev.PowerType);
    }

    [Fact]
    public async Task D1_discovery_empty_data_yields_no_devices()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, """{"data":[]}""", null));
        var client = Build(handler);
        Assert.Empty(await client.DiscoverDevicesAsync("at-123"));
    }

    [Fact]
    public async Task D1_discovery_401_surfaces_as_unauthorized()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.Unauthorized, """{"errors":[{"status":"401"}]}""", null));
        var client = Build(handler);
        await Assert.ThrowsAsync<RingUnauthorizedException>(() => client.DiscoverDevicesAsync("at-expired"));
    }

    [Fact]
    public async Task LA5_status_maps_online_and_null_battery_sentinel()
    {
        // battery_status.percentage = 255 is the sentinel -> null, never 255.
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"data":{"type":"device-status","id":"s1","attributes":{"online":true,"battery_status":{"percentage":255}}}}""",
            null));
        var client = Build(handler);

        var health = await client.GetDeviceHealthAsync("at-123", "dev-2");

        Assert.True(health.OnlineState);
        Assert.Null(health.BatteryPercent); // 255 sentinel -> null
    }

    [Fact]
    public async Task LA5_status_reads_real_battery_percentage()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"data":{"type":"device-status","id":"s1","attributes":{"online":true,"battery_status":{"percentage":73}}}}""",
            null));
        var client = Build(handler);

        var health = await client.GetDeviceHealthAsync("at-123", "dev-1");
        Assert.Equal(73, health.BatteryPercent);
    }

    [Fact]
    public async Task Retries_429_then_succeeds()
    {
        var calls = 0;
        var handler = new FakeHttpMessageHandler(_ =>
        {
            calls++;
            return calls == 1
                ? ((HttpStatusCode)429, """{"errors":[{"status":"429"}]}""", "0") // Retry-After: 0s
                : (HttpStatusCode.OK, """{"data":{"type":"device-status","id":"s1","attributes":{"online":false}}}""", null);
        });
        var client = Build(handler);

        var health = await client.GetDeviceHealthAsync("at-123", "dev-1");
        Assert.False(health.OnlineState);
        Assert.Equal(2, calls); // retried once after the 429
    }
}
