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
    public async Task Refresh_request_matches_documented_contract_exactly()
    {
        // Ring cite: refresh_tokens.md — POST {auth}/oauth/token,
        // Content-Type: application/x-www-form-urlencoded, body carries grant_type=
        // refresh_token & refresh_token & client_id & client_secret (client auth in
        // the BODY, not HTTP Basic); the response is JSON so we send Accept:
        // application/json.
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"at-new","refresh_token":"rt-rotated","expires_in":14400,"scope":"ava.v1:read","token_type":"Bearer"}""",
            null));
        var client = Build(handler);

        await client.RefreshTokenAsync("rt-old");

        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, req.Method);                                   // method
        Assert.Equal($"{Auth}/oauth/token", req.RequestUri!.ToString());             // URL
        Assert.Equal("application/x-www-form-urlencoded",                            // content type
            req.Content!.Headers.ContentType!.MediaType);
        // Accept: application/json — the documented fix for the staging 406.
        Assert.Contains(req.Headers.Accept, h => h.MediaType == "application/json");
        Assert.Null(req.Headers.Authorization);                                      // NOT HTTP Basic

        var body = handler.RequestBodies.Single()!;
        Assert.Contains("grant_type=refresh_token", body);
        Assert.Contains("refresh_token=rt-old", body);
        Assert.Contains("client_id=test-client-id", body);                           // client auth in body
        Assert.Contains("client_secret=test-client-secret", body);
    }

    [Fact]
    public async Task Refresh_and_authorization_code_exchange_send_identical_request_shape()
    {
        // The two token calls must be byte-for-byte equivalent except for the
        // grant-specific fields, so a 406 can never affect only one of them.
        var okJson =
            """{"access_token":"a","refresh_token":"r","expires_in":14400,"scope":"s","token_type":"Bearer"}""";

        var exchangeHandler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, okJson, null));
        await Build(exchangeHandler).ExchangeAuthorizationCodeAsync("auth-code-xyz");
        var exchangeReq = exchangeHandler.Requests.Single();

        var refreshHandler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, okJson, null));
        await Build(refreshHandler).RefreshTokenAsync("rt-old");
        var refreshReq = refreshHandler.Requests.Single();

        Assert.Equal(exchangeReq.Method, refreshReq.Method);
        Assert.Equal(exchangeReq.RequestUri, refreshReq.RequestUri);
        Assert.Equal(
            exchangeReq.Content!.Headers.ContentType!.MediaType,
            refreshReq.Content!.Headers.ContentType!.MediaType);
        Assert.Equal(
            exchangeReq.Headers.Accept.ToString(),
            refreshReq.Headers.Accept.ToString());
    }

    [Fact]
    public async Task Token_406_surfaces_safe_oauth_error_diagnostics_without_leaking()
    {
        // The staging symptom: the token endpoint returns 406 with an OAuth error
        // body. We capture only error / error_description, never tokens or body.
        var handler = new FakeHttpMessageHandler(_ => ((HttpStatusCode)406,
            """{"error":"not_acceptable","error_description":"Accept header not supported"}""",
            null));
        var client = Build(handler);

        var ex = await Assert.ThrowsAsync<RingApiException>(() => client.RefreshTokenAsync("rt-secret"));

        Assert.Equal(406, ex.StatusCode);
        Assert.Equal("not_acceptable", ex.OAuthError);
        Assert.Equal("Accept header not supported", ex.OAuthErrorDescription);
        Assert.DoesNotContain("rt-secret", ex.Message);               // no refresh token
        Assert.DoesNotContain("test-client-secret", ex.Message);      // no client secret
    }

    [Fact]
    public async Task Refresh_sends_required_user_agent_and_hardware_id_headers()
    {
        // Ring cite: error_handling.md "Required HTTP Headers" + api_reference.md
        // Authentication Endpoints — every request to oauth.ring.com must carry
        // User-Agent and Hardware_Id, or the WAF returns 406 Not Acceptable. This
        // is the real cause of the staging 406 (empty OAuth body).
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"a","refresh_token":"r","expires_in":14400,"scope":"s","token_type":"Bearer"}""",
            null));
        var client = Build(handler);

        await client.RefreshTokenAsync("rt-old");

        var req = handler.Requests.Single();
        Assert.True(req.Headers.Contains("User-Agent"));
        Assert.True(req.Headers.Contains("Hardware_Id"));
        Assert.False(string.IsNullOrWhiteSpace(req.Headers.GetValues("User-Agent").Single()));
        Assert.False(string.IsNullOrWhiteSpace(req.Headers.GetValues("Hardware_Id").Single()));
    }

    [Fact]
    public async Task Authorization_code_exchange_sends_required_user_agent_and_hardware_id_headers()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"a","refresh_token":"r","expires_in":14400,"scope":"s","token_type":"Bearer"}""",
            null));
        var client = Build(handler);

        await client.ExchangeAuthorizationCodeAsync("auth-code-xyz");

        var req = handler.Requests.Single();
        Assert.True(req.Headers.Contains("User-Agent"));
        Assert.True(req.Headers.Contains("Hardware_Id"));
    }

    [Fact]
    public async Task Configured_user_agent_and_hardware_id_are_used_verbatim()
    {
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"a","refresh_token":"r","expires_in":14400,"scope":"s"}""", null));
        var http = new HttpClient(handler);
        var options = new RingApiOptions
        {
            BaseUrl = Api,
            AuthBaseUrl = Auth,
            ClientId = "test-client-id",
            ClientSecret = "test-client-secret",
            UserAgent = "Watchdog/9.9",
            HardwareId = "11111111-2222-4333-8444-555566667777",
        };
        var client = new RingApiClient(http, options, NullLogger<RingApiClient>.Instance);

        await client.RefreshTokenAsync("rt-old");

        var req = handler.Requests.Single();
        Assert.Equal("Watchdog/9.9", req.Headers.GetValues("User-Agent").Single());
        Assert.Equal("11111111-2222-4333-8444-555566667777", req.Headers.GetValues("Hardware_Id").Single());
    }

    [Fact]
    public async Task Device_discovery_also_sends_required_headers()
    {
        // The WAF requirement covers api.amazonvision.com too — the devices call
        // must carry the headers or it would 406 even after a successful refresh.
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, """{"data":[]}""", null));
        var client = Build(handler);

        await client.DiscoverDevicesAsync("at-123");

        var req = handler.Requests.Single();
        Assert.True(req.Headers.Contains("User-Agent"));
        Assert.True(req.Headers.Contains("Hardware_Id"));
        Assert.Equal("Bearer at-123", req.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task Refresh_round_trips_the_stored_refresh_token_field_identity()
    {
        // Exchange yields a refresh token; the NEXT refresh must send exactly that
        // value — proving the mapping access_token->AccessToken,
        // refresh_token->RefreshToken has no swap/truncation. Placeholder values.
        const string issuedRefresh = "refresh-token-ROUNDTRIP-abc.def+ghi/jkl=";
        var exchangeHandler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            $$"""{"access_token":"access-RT","refresh_token":"{{issuedRefresh}}","expires_in":14400,"scope":"s"}""",
            null));
        var exchanged = await Build(exchangeHandler).ExchangeAuthorizationCodeAsync("code-1");

        // The DTO carried the refresh token field verbatim.
        Assert.Equal(issuedRefresh, exchanged.RefreshToken);
        Assert.Equal("access-RT", exchanged.AccessToken);

        // Feeding that stored refresh token into a refresh sends it unchanged,
        // encoded exactly once in the form body.
        var refreshHandler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"a2","refresh_token":"r2","expires_in":14400,"scope":"s"}""", null));
        await Build(refreshHandler).RefreshTokenAsync(exchanged.RefreshToken);

        var body = refreshHandler.RequestBodies.Single()!;
        var pairs = body.Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(kv => kv[0], kv => Uri.UnescapeDataString(kv[1]));

        Assert.Equal("refresh_token", pairs["grant_type"]);                 // correct grant spelling
        Assert.Equal(issuedRefresh, pairs["refresh_token"]);                // exact value, decoded once
        Assert.DoesNotContain("code", pairs.Keys);                          // not the auth code
        Assert.DoesNotContain("nonce", pairs.Keys);                         // not a nonce
        Assert.Equal(1, body.Split('&').Count(p => p.StartsWith("refresh_token="))); // no duplicate field
        // A '+' in the token is encoded (not left as a literal space) exactly once.
        Assert.Contains("refresh_token=refresh-token-ROUNDTRIP-abc.def%2Bghi", body);
    }

    [Fact]
    public async Task Refresh_form_encodes_special_characters_in_client_secret_once()
    {
        // A client secret with +, /, = must be percent-encoded exactly once and
        // round-trip to the original value (no double-encoding, no JSON).
        const string trickySecret = "sec+ret/with=chars";
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK,
            """{"access_token":"a","refresh_token":"r","expires_in":14400,"scope":"s"}""", null));
        var http = new HttpClient(handler);
        var options = new RingApiOptions
        {
            BaseUrl = Api,
            AuthBaseUrl = Auth,
            ClientId = "client-id",
            ClientSecret = trickySecret,
        };
        var client = new RingApiClient(http, options, NullLogger<RingApiClient>.Instance);

        await client.RefreshTokenAsync("rt-old");

        var body = handler.RequestBodies.Single()!;
        var secretPair = body.Split('&').Single(p => p.StartsWith("client_secret="));
        var decodedOnce = Uri.UnescapeDataString(secretPair.Substring("client_secret=".Length));
        Assert.Equal(trickySecret, decodedOnce);           // decodes exactly once to the original
        Assert.DoesNotContain("sec+ret", body);            // '+' was encoded, not left literal
        Assert.Equal("application/x-www-form-urlencoded",
            handler.Requests.Single().Content!.Headers.ContentType!.MediaType); // form, not JSON
    }

    [Fact]
    public async Task Token_406_with_non_json_body_carries_no_oauth_fields()
    {
        // A 406 can return an HTML/text body: the parser must not throw, and the
        // exception simply has no OAuth fields (status still 406).
        var handler = new FakeHttpMessageHandler(_ => ((HttpStatusCode)406,
            "<html><body>Not Acceptable</body></html>", null));
        var client = Build(handler);

        var ex = await Assert.ThrowsAsync<RingApiException>(() => client.RefreshTokenAsync("rt-old"));
        Assert.Equal(406, ex.StatusCode);
        Assert.Null(ex.OAuthError);
        Assert.Null(ex.OAuthErrorDescription);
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
        // Device 1 proves battery; device 2 battery_status null proves nothing (Unknown).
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
        Assert.Equal(PowerType.Unknown, devices.Single(d => d.RingDeviceId == "dev-2").PowerType);
        Assert.All(devices, d => Assert.Null(d.Kind)); // no documented kind field (OH#19)
    }

    [Fact]
    public async Task D1_discovery_maps_camera_doorbell_contact_and_missing_battery()
    {
        // doorbell (battery), camera (battery_status null => Unknown, not line), contact (battery),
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
        Assert.Equal(PowerType.Unknown, devices.Single(d => d.RingDeviceId == "camera-1").PowerType);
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
    public async Task Discovery_status_percentage_proves_battery_and_255_proves_line()
    {
        const string body = """
        {
          "data": [
            {"id":"doorbell-1","attributes":{"name":"Front Door"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-db"}},
                              "status":{"data":{"type":"device-status","id":"st-db"}}}},
            {"id":"cam-1","attributes":{"name":"Indoor cam"},
             "relationships":{"status":{"data":{"type":"device-status","id":"st-cam"}}}},
            {"id":"cam-2","attributes":{"name":"Explicit line"},
             "relationships":{"capabilities":{"data":{"type":"device-capabilities","id":"cap-line"}}}}
          ],
          "included": [
            {"type":"device-capabilities","id":"cap-db","attributes":{"battery_status":null}},
            {"type":"device-status","id":"st-db","attributes":{"online":true,"battery_status":{"percentage":91},"signal_strength":{"rssi":-32}}},
            {"type":"device-status","id":"st-cam","attributes":{"online":true,"battery_status":{"percentage":255}}},
            {"type":"device-capabilities","id":"cap-line","attributes":{"battery_status":{"supported":false}}}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, body, null));
        var devices = await Build(handler).DiscoverDevicesAsync("at-123");
        Assert.Equal(PowerType.Battery, devices.Single(d => d.RingDeviceId == "doorbell-1").PowerType);
        Assert.Equal(PowerType.LinePowered, devices.Single(d => d.RingDeviceId == "cam-1").PowerType);
        Assert.Equal(PowerType.LinePowered, devices.Single(d => d.RingDeviceId == "cam-2").PowerType);
    }

    [Fact]
    public async Task Status_parses_battery_and_signal_variants()
    {
        var cases = new (string Body, int? Battery, string Signal, PowerType Power)[]
        {
            ("""{"data":{"attributes":{"online":true,"battery_status":{"percentage":"88"},"signal_strength":"good"}}}""", 88, "good", PowerType.Battery),
            ("""{"data":{"attributes":{"online":true,"battery_status":{"level":77},"signal_strength":{"value":"fair"}}}}""", 77, "fair", PowerType.Battery),
            ("""{"data":{"attributes":{"online":true,"battery_status":{"percentage":255},"signal_strength":{"rssi":-32}}}}""", null, "-32 dBm", PowerType.LinePowered),
            ("""{"data":{"attributes":{"online":true,"signal_strength":-45}}}""", null, "-45 dBm", PowerType.Unknown),
            ("""{"data":{"attributes":{"online":true,"battery_percentage":64,"wifi_rssi":-51}}}""", 64, "-51 dBm", PowerType.Battery),
            ("""{"data":{"attributes":{"online":true,"power_source":"mains","wifi_signal_strength":{"quality":"excellent"}}}}""", null, "excellent", PowerType.LinePowered),
            ("""{"data":{"attributes":{"online":true,"battery_status":{"is_supported":false}}}}""", null, null!, PowerType.LinePowered),
        };
        foreach (var (body, battery, signal, power) in cases)
        {
            var handler = new FakeHttpMessageHandler(_ => (HttpStatusCode.OK, body, null));
            var health = await Build(handler).GetDeviceHealthAsync("at-123", "dev-1");
            Assert.Equal(battery, health.BatteryPercent);
            Assert.Equal(signal, health.SignalStrength);
            Assert.Equal(power, health.PowerType);
        }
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
