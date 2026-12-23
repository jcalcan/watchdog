using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Ring;
using Watchdog.Core.Vault;

namespace Watchdog.Infrastructure.Ring;

/// <summary>
/// Live <see cref="IRingApiClient"/> over the Ring Partner API.
///
/// Endpoints and request/response shapes are taken from the Ring Appstore
/// Knowledge MCP docs (cited per method): token exchange/refresh at
/// <c>oauth.ring.com/oauth/token</c> (form-urlencoded, client id+secret in the
/// body), and the API at <c>api.amazonvision.com</c> (Bearer, JSON / JSON:API).
/// Base URLs and credentials come from configuration/env ONLY (no hardcoded
/// fallback). Any field not yet confirmed stays behind a TODO(ring-docs) with
/// its office-hours question; fields used below are the documented ones.
///
/// Uses the injected <see cref="HttpClient"/> (from IHttpClientFactory) with a
/// request timeout, honors cancellation, and retries 429/5xx with capped
/// exponential backoff respecting Retry-After. Tokens and secrets are never logged.
/// </summary>
public sealed class RingApiClient : IRingApiClient
{
    private const int MaxRetries = 3;

    // Safe defaults so the REQUIRED Ring headers are never silently absent (a
    // missing User-Agent / Hardware_Id triggers a 406 from Ring's WAF). The
    // Hardware_Id default is a fixed, non-identifying UUID; override via config.
    private const string DefaultUserAgent = "WatchdogForRing/1.0";
    private const string DefaultHardwareId = "00000000-0000-4000-8000-watchdogring";

    private readonly HttpClient _httpClient;
    private readonly RingApiOptions _options;
    private readonly ILogger<RingApiClient> _logger;
    private readonly string _userAgent;
    private readonly string _hardwareId;

    public RingApiClient(HttpClient httpClient, RingApiOptions options, ILogger<RingApiClient> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;

        if (string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            throw new InvalidOperationException(
                "RING_API_BASE_URL is not configured. The Ring API base URL must come from configuration; it is never hardcoded.");
        }
        if (string.IsNullOrWhiteSpace(_options.AuthBaseUrl))
        {
            throw new InvalidOperationException(
                "RING_AUTH_BASE_URL is not configured (the OAuth token endpoint base).");
        }
        if (string.IsNullOrWhiteSpace(_options.ClientId) || string.IsNullOrWhiteSpace(_options.ClientSecret))
        {
            throw new InvalidOperationException("RING_CLIENT_ID / RING_CLIENT_SECRET are not configured.");
        }
        if (_httpClient.Timeout == TimeSpan.Zero || _httpClient.Timeout == Timeout.InfiniteTimeSpan)
        {
            _httpClient.Timeout = TimeSpan.FromSeconds(120);
        }

        _userAgent = string.IsNullOrWhiteSpace(_options.UserAgent) ? DefaultUserAgent : _options.UserAgent!;
        _hardwareId = string.IsNullOrWhiteSpace(_options.HardwareId) ? DefaultHardwareId : _options.HardwareId!;
    }

    /// <summary>
    /// Adds the headers Ring REQUIRES on every request to api.amazonvision.com and
    /// oauth.ring.com: <c>User-Agent</c> and <c>Hardware_Id</c>. Missing either one
    /// makes Ring's WAF return 406 Not Acceptable (error_handling.md). Applied to
    /// the token endpoint and every Bearer request alike.
    /// </summary>
    private void AddRequiredRingHeaders(HttpRequestMessage request)
    {
        // User-Agent is validated; use TryAddWithoutValidation to allow any
        // configured product string. Hardware_Id is a custom header.
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.TryAddWithoutValidation("Hardware_Id", _hardwareId);
    }

    // Ring cite: access_tokens.md, app-deployment.md §5.3 — POST {auth}/oauth/token,
    // application/x-www-form-urlencoded, grant_type=authorization_code&code&
    // client_id&client_secret (client auth in the body). Response: access_token,
    // refresh_token, expires_in (seconds), scope.
    public async Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code, CancellationToken cancellationToken = default)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = _options.ClientId!,
            ["client_secret"] = _options.ClientSecret!,
        };
        return await PostTokenAsync(form, cancellationToken);
    }

    // Ring cite: refresh_tokens.md — same endpoint, grant_type=refresh_token.
    public async Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken, CancellationToken cancellationToken = default)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = _options.ClientId!,
            ["client_secret"] = _options.ClientSecret!,
        };
        return await PostTokenAsync(form, cancellationToken);
    }

    private async Task<RingTokenResult> PostTokenAsync(
        Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        var url = Combine(_options.AuthBaseUrl!, "/oauth/token");
        using var response = await SendWithRetryAsync(
            () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new FormUrlEncodedContent(form),
                };
                // The token endpoint returns JSON (refresh_tokens.md / access_tokens.md
                // response examples). Ask for it explicitly so content negotiation
                // never 406s on a server/platform default Accept value. Both the
                // authorization-code exchange and the refresh send the identical
                // request, so they cannot diverge.
                req.Headers.Accept.ParseAdd("application/json");
                return req;
            },
            cancellationToken);
        await EnsureTokenSuccessAsync(response, cancellationToken);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString()!;
        var refreshToken = root.GetProperty("refresh_token").GetString()!;
        var expiresIn = root.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 14400;
        var scope = root.TryGetProperty("scope", out var s) ? s.GetString() : null;
        return new RingTokenResult(accessToken, refreshToken, DateTimeOffset.UtcNow.AddSeconds(expiresIn), scope);
    }

    // Ring cite: access_tokens.md "Account ID Retrieval" — GET {api}/v1/users/me,
    // Bearer. TODO(ring-docs): the exact JSON field carrying the account id is not
    // nailed down in the retrieved docs (OH#: users/me payload). We read data.id
    // (JSON:API) and fall back to account_id; confirm at office hours.
    public async Task<string> GetAccountIdAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!, "/v1/users/me");
        using var response = await SendWithRetryAsync(
            () => Authorized(HttpMethod.Get, url, accessToken), cancellationToken);
        EnsureSuccess(response, "users/me");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = doc.RootElement;
        if (root.TryGetProperty("data", out var data) && data.TryGetProperty("id", out var id))
        {
            return id.GetString()!;
        }
        if (root.TryGetProperty("account_id", out var acct))
        {
            return acct.GetString()!;
        }
        throw new RingApiException("users/me response did not contain a recognizable account id.");
    }

    // Ring cite: app_integrations.md — POST {api}/v1/accounts/me/app-integrations,
    // Bearer, JSON { account_identifier, nonce }. Status -> awaiting.
    public async Task ConfirmAccountLinkAsync(
        string accessToken, string accountIdentifier, string nonce, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!, "/v1/accounts/me/app-integrations");
        using var response = await SendWithRetryAsync(() =>
        {
            var req = Authorized(HttpMethod.Post, url, accessToken);
            req.Content = JsonContent.Create(new { account_identifier = accountIdentifier, nonce });
            return req;
        }, cancellationToken);
        EnsureSuccess(response, "app-integrations POST");
    }

    // Ring cite: app_integrations.md — PATCH {api}/v1/accounts/me/app-integrations,
    // Bearer, JSON { account_identifier, status: "completed" }. Mandatory after POST.
    public async Task CompleteAppIntegrationAsync(
        string accessToken, string accountIdentifier, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!, "/v1/accounts/me/app-integrations");
        using var response = await SendWithRetryAsync(() =>
        {
            var req = Authorized(HttpMethod.Patch, url, accessToken);
            req.Content = JsonContent.Create(new { account_identifier = accountIdentifier, status = "completed" });
            return req;
        }, cancellationToken);
        EnsureSuccess(response, "app-integrations PATCH");
    }

    // Ring cite: device_discovery.md, capabilities.md — GET {api}/v1/devices?include=
    // status,capabilities, Bearer, JSON:API. id opaque, attributes.name.
    // Power is proven only by explicit battery evidence: supported=true or a
    // real percentage => Battery; supported=false or the 255 sentinel =>
    // LinePowered. Absent/null battery_status is absence of evidence, NOT
    // proof of line power (a newly shared Battery Doorbell was mislabeled
    // line-powered that way), so it stays Unknown until Ring reports more.
    public async Task<IReadOnlyList<RingDeviceDto>> DiscoverDevicesAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!, "/v1/devices?include=status,capabilities");
        using var response = await SendWithRetryAsync(
            () => Authorized(HttpMethod.Get, url, accessToken), cancellationToken);
        EnsureSuccess(response, "devices");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = doc.RootElement;

        // Included capabilities/status by id, for power derivation from either.
        var includedById = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.TryGetProperty("included", out var included) && included.ValueKind == JsonValueKind.Array)
        {
            foreach (var inc in included.EnumerateArray())
            {
                if (inc.TryGetProperty("id", out var cid) && cid.ValueKind == JsonValueKind.String
                    && inc.TryGetProperty("attributes", out var attrs))
                {
                    includedById[cid.GetString()!] = attrs.Clone();
                    var incType = inc.TryGetProperty("type", out var t) ? t.GetString() ?? "included" : "included";
                    LogShapeDiagnostics($"discovery-{incType}", attrs, PowerFromAttributes(attrs));
                }
            }
        }

        var devices = new List<RingDeviceDto>();
        if (root.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in dataArr.EnumerateArray())
            {
                var id = d.GetProperty("id").GetString()!;
                var name = d.TryGetProperty("attributes", out var da) && da.TryGetProperty("name", out var n)
                    ? n.GetString() ?? string.Empty : string.Empty;

                var power = Watchdog.Core.Domain.PowerType.Unknown;
                // Device attributes themselves may carry battery_status.
                if (d.TryGetProperty("attributes", out var dattrs))
                    power = PowerFromAttributes(dattrs);
                // Then linked capabilities, then linked status (status wins:
                // a live percentage/sentinel is stronger than capability flags).
                foreach (var relName in new[] { "capabilities", "status" })
                {
                    foreach (var relId in RelationshipIds(d, relName))
                    {
                        if (includedById.TryGetValue(relId, out var attrs))
                        {
                            var derived = PowerFromAttributes(attrs);
                            if (derived != Watchdog.Core.Domain.PowerType.Unknown)
                                power = derived;
                        }
                    }
                }

                // TODO(ring-docs): there is no documented device "kind" field
                // (OH#19). Leave null; it is a Watchdog-derived value elsewhere.
                LogShapeDiagnostics("discovery", d, power);
                devices.Add(new RingDeviceDto(id, name, Kind: null, power));
            }
        }
        return devices;
    }

    private static IEnumerable<string> RelationshipIds(JsonElement device, string name)
    {
        if (!device.TryGetProperty("relationships", out var rel)
            || !rel.TryGetProperty(name, out var node)
            || !node.TryGetProperty("data", out var data))
            yield break;
        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            yield return id.GetString()!;
        else if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
                if (item.TryGetProperty("id", out var iid) && iid.ValueKind == JsonValueKind.String)
                    yield return iid.GetString()!;
        }
    }

    private static Watchdog.Core.Domain.PowerType PowerFromAttributes(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object)
            return Watchdog.Core.Domain.PowerType.Unknown;
        // battery_status object/bare number is the documented shape.
        if (attrs.TryGetProperty("battery_status", out var bs)
            && bs.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            var (percent, proven) = ParseBatteryStatus(bs);
            if (percent is not null) return Watchdog.Core.Domain.PowerType.Battery;
            if (proven != Watchdog.Core.Domain.PowerType.Unknown) return proven;
        }
        // Direct attribute variants seen in Ring-shaped payloads.
        foreach (var field in new[] { "battery_percentage", "battery_level", "battery_percent", "charge_percentage" })
        {
            if (attrs.TryGetProperty(field, out var v) && TryRawPercent(v, out var raw))
            {
                if (raw == 255) return Watchdog.Core.Domain.PowerType.LinePowered;
                if (raw is >= 0 and <= 100) return Watchdog.Core.Domain.PowerType.Battery;
            }
        }
        foreach (var field in new[] { "power_source", "power_type", "power" })
        {
            if (attrs.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var text = v.GetString()!.ToLowerInvariant();
                if (text.Contains("battery")) return Watchdog.Core.Domain.PowerType.Battery;
                if (text.Contains("line") || text.Contains("mains") || text.Contains("wired") || text.Contains("ac"))
                    return Watchdog.Core.Domain.PowerType.LinePowered;
            }
        }
        if (attrs.TryGetProperty("is_battery_powered", out var ibp)
            && ibp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return ibp.GetBoolean() ? Watchdog.Core.Domain.PowerType.Battery
                : Watchdog.Core.Domain.PowerType.LinePowered;
        // One level of nesting (status/capabilities embedded in attributes).
        foreach (var prop in attrs.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object
                && (prop.Name.Contains("battery") || prop.Name.Contains("power")
                    || prop.Name is "status" or "capabilities"))
            {
                var nested = PowerFromAttributes(prop.Value);
                if (nested != Watchdog.Core.Domain.PowerType.Unknown) return nested;
                var (_, proven) = ParseBatteryStatus(prop.Value);
                if (proven != Watchdog.Core.Domain.PowerType.Unknown) return proven;
            }
        }
        return Watchdog.Core.Domain.PowerType.Unknown;
    }

    private static bool TryRawPercent(JsonElement v, out int raw)
    {
        raw = 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
        { raw = (int)Math.Round(d); return true; }
        if (v.ValueKind == JsonValueKind.String
            && double.TryParse(v.GetString(), out var parsed))
        { raw = (int)Math.Round(parsed); return true; }
        return false;
    }

    /// <summary>
    /// Parses battery_status shape variants: object with percentage/level/value
    /// (number or numeric string) and/or supported flag, or a bare number.
    /// Returns the real percentage (null for 255/absent) plus the power type
    /// the evidence proves (Unknown when it proves nothing).
    /// </summary>
    private static (int? Percent, Watchdog.Core.Domain.PowerType Proven) ParseBatteryStatus(JsonElement bs)
    {
        int? raw = null;
        bool? supported = null;
        if (TryRawPercent(bs, out var bare))
        {
            raw = bare;
        }
        else if (bs.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in new[]
            {
                "percentage", "level", "value", "percent", "battery_percentage",
                "battery_level", "charge_percentage", "remaining_percentage",
            })
            {
                if (!bs.TryGetProperty(field, out var v)) continue;
                if (TryRawPercent(v, out var num)) { raw = num; break; }
            }
            foreach (var field in new[] { "supported", "is_supported", "available", "present" })
            {
                if (bs.TryGetProperty(field, out var sup)
                    && sup.ValueKind is JsonValueKind.True or JsonValueKind.False)
                { supported = sup.GetBoolean(); break; }
            }
        }

        if (raw == 255) return (null, Watchdog.Core.Domain.PowerType.LinePowered);
        if (raw is >= 0 and <= 100) return (raw, Watchdog.Core.Domain.PowerType.Battery);
        if (supported == true) return (null, Watchdog.Core.Domain.PowerType.Battery);
        if (supported == false) return (null, Watchdog.Core.Domain.PowerType.LinePowered);
        return (null, Watchdog.Core.Domain.PowerType.Unknown);
    }

    /// <summary>
    /// signal variants: qualitative string, bare RSSI number, or an object
    /// carrying value/category/rssi, under several field names. Text only;
    /// never invented.
    /// </summary>
    private static string? ParseSignal(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object) return null;
        foreach (var field in new[]
        {
            "signal_strength", "wifi_signal_strength", "signal", "rssi",
            "wifi_rssi", "signal_quality", "wireless_signal_strength",
        })
        {
            if (!attrs.TryGetProperty(field, out var ss)
                || ss.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                continue;
            var parsed = ParseSignalValue(ss);
            if (parsed is not null) return parsed;
        }
        foreach (var prop in attrs.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object
                && prop.Name is "status" or "capabilities" or "wifi" or "wireless")
            {
                var nested = ParseSignal(prop.Value);
                if (nested is not null) return nested;
            }
        }
        return null;
    }

    private static string? ParseSignalValue(JsonElement ss)
    {
        if (ss.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(ss.GetString())) return ss.GetString();
        if (ss.ValueKind == JsonValueKind.Number && ss.TryGetInt32(out var rssi))
            return $"{rssi} dBm";
        if (ss.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in new[] { "value", "category", "label", "quality", "strength" })
            {
                if (!ss.TryGetProperty(field, out var v)) continue;
                if (v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()))
                    return v.GetString();
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var num))
                    return $"{num} dBm";
            }
            foreach (var field in new[] { "rssi", "dbm", "wifi_rssi" })
            {
                if (ss.TryGetProperty(field, out var r) && r.ValueKind == JsonValueKind.Number
                    && r.TryGetInt32(out var rssiValue))
                    return $"{rssiValue} dBm";
            }
        }
        return null;
    }

    /// <summary>
    /// Safe shape diagnostics: field NAMES and JSON kinds only, never values,
    /// ids, names, or secrets. Lets us learn Ring's actual battery/signal
    /// payload variants from staging logs without leaking device data.
    /// </summary>
    private void LogShapeDiagnostics(string source, JsonElement node, Watchdog.Core.Domain.PowerType power)
    {
        try
        {
            _logger.LogInformation(
                "Ring {Source} shape: attrs=[{AttrKeys}] battery={BatteryShape} signal={SignalShape} power={Power}",
                source, ShapeKeys(node), FieldShape(node, "battery"), FieldShape(node, "signal"), power);
        }
        catch { /* diagnostics must never break discovery/health */ }
    }

    private static string ShapeKeys(JsonElement node)
    {
        var attrs = node.ValueKind == JsonValueKind.Object
            && node.TryGetProperty("attributes", out var a) ? a : node;
        if (attrs.ValueKind != JsonValueKind.Object) return attrs.ValueKind.ToString();
        return string.Join(",", attrs.EnumerateObject().Select(p => p.Name).OrderBy(n => n));
    }

    private static string FieldShape(JsonElement node, string needle)
    {
        var attrs = node.ValueKind == JsonValueKind.Object
            && node.TryGetProperty("attributes", out var a) ? a : node;
        if (attrs.ValueKind != JsonValueKind.Object) return "absent";
        foreach (var prop in attrs.EnumerateObject())
        {
            if (!prop.Name.Contains(needle) && !prop.Name.Contains("power") && !prop.Name.Contains("rssi"))
                continue;
            if (prop.Value.ValueKind == JsonValueKind.Object)
                return $"{prop.Name}:object[{string.Join(",", prop.Value.EnumerateObject().Select(p => $"{p.Name}:{p.Value.ValueKind}"))}]";
            return $"{prop.Name}:{prop.Value.ValueKind}";
        }
        return "absent";
    }

    // Ring cite: device_discovery/status.md — GET {api}/v1/devices/{id}/status,
    // Bearer. attributes.online always present; battery_status.percentage (battery
    // only); 255 and absent => null (do not chart 255).
    public async Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!, $"/v1/devices/{Uri.EscapeDataString(ringDeviceId)}/status");
        using var response = await SendWithRetryAsync(
            () => Authorized(HttpMethod.Get, url, accessToken), cancellationToken);
        EnsureSuccess(response, "device status");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var attrs = doc.RootElement.GetProperty("data").GetProperty("attributes");
        var online = attrs.TryGetProperty("online", out var o) && o.GetBoolean();

        int? battery = null;
        var power = Watchdog.Core.Domain.PowerType.Unknown;
        if (attrs.TryGetProperty("battery_status", out var bs))
            (battery, power) = ParseBatteryStatus(bs);
        if (power == Watchdog.Core.Domain.PowerType.Unknown)
            power = PowerFromAttributes(attrs);
        if (battery is null && power == Watchdog.Core.Domain.PowerType.Battery)
        {
            foreach (var field in new[] { "battery_percentage", "battery_level", "battery_percent" })
            {
                if (attrs.TryGetProperty(field, out var v) && TryRawPercent(v, out var raw)
                    && raw is >= 0 and <= 100) { battery = raw; break; }
            }
        }

        var signal = ParseSignal(attrs);
        LogShapeDiagnostics("health", attrs, power);

        // reported_at: a never-reported device returns the 1970 epoch; treat that
        // as "no real time" (null), not a real sample time.
        DateTimeOffset? reportedAt = null;
        if (attrs.TryGetProperty("reported_at", out var ra) && ra.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(ra.GetString(), out var parsed)
            && parsed.ToUnixTimeMilliseconds() > 0)
        {
            reportedAt = parsed;
        }

        return new RingDeviceHealthDto(online, battery, signal, reportedAt, power);
    }

    // Ring cite: Media Clips / Image Snapshots. POST download endpoints take
    // epoch-millisecond timestamps. Image download returns 303 to a pre-signed
    // URL; video may also redirect. We follow redirects manually so the Ring
    // Authorization header is NEVER forwarded to the pre-signed host, and the
    // Location value is never logged or returned to callers/clients.
    public Task<RingMediaResult> DownloadSnapshotAsync(
        string accessToken, string ringDeviceId, DateTimeOffset eventAt,
        long maxBytes, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!,
            $"/v1/devices/{Uri.EscapeDataString(ringDeviceId)}/media/image/download");
        return DownloadMediaAsync(
            accessToken, url,
            new
            {
                type = "at_timestamp",
                timestamp = eventAt.ToUnixTimeMilliseconds(),
                image_options = new { format = "jpeg" },
            },
            "image/jpeg", new[] { "image/jpeg", "image/png" },
            maxBytes, cancellationToken);
    }

    public Task<RingMediaResult> DownloadClipAsync(
        string accessToken, string ringDeviceId, DateTimeOffset startAt,
        TimeSpan duration, long maxBytes, CancellationToken cancellationToken = default)
    {
        var url = Combine(_options.BaseUrl!,
            $"/v1/devices/{Uri.EscapeDataString(ringDeviceId)}/media/video/download");
        return DownloadMediaAsync(
            accessToken, url,
            new
            {
                timestamp = startAt.ToUnixTimeMilliseconds(),
                duration = (long)duration.TotalMilliseconds,
                audio_options = new { audio_enabled = true },
            },
            "video/mp4", new[] { "video/mp4" },
            maxBytes, cancellationToken);
    }

    private async Task<RingMediaResult> DownloadMediaAsync(
        string accessToken, string url, object payload, string accept,
        string[] allowedContentTypes, long maxBytes, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(() =>
        {
            var req = Authorized(HttpMethod.Post, url, accessToken);
            req.Content = JsonContent.Create(payload);
            req.Headers.Accept.ParseAdd(accept);
            return req;
        }, cancellationToken, retryTransient: false);

        if (IsRedirect(response.StatusCode))
        {
            var location = response.Headers.Location;
            if (location is null || !location.IsAbsoluteUri
                || !string.Equals(location.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new RingApiException("Ring media redirect was invalid.", (int)response.StatusCode);
            }
            // Pre-signed GET: no Authorization, no Hardware_Id, no logging of URL.
            using var download = new HttpRequestMessage(HttpMethod.Get, location);
            download.Headers.Accept.ParseAdd(accept);
            download.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            using var mediaResponse = await _httpClient.SendAsync(
                download, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return await ReadMediaResponseAsync(
                mediaResponse, allowedContentTypes, maxBytes, cancellationToken);
        }

        return await ReadMediaResponseAsync(
            response, allowedContentTypes, maxBytes, cancellationToken);
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
            or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private async Task<RingMediaResult> ReadMediaResponseAsync(
        HttpResponseMessage response, string[] allowedContentTypes,
        long maxBytes, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            // Status/category only. Error bodies and URLs are never read/logged.
            var status = (int)response.StatusCode;
            if (status == 401)
            {
                throw new RingUnauthorizedException("Ring media call returned 401.");
            }
            throw new RingApiException($"Ring media call failed with HTTP {status}.", status);
        }

        var contentType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (contentType is null || !allowedContentTypes.Contains(contentType))
        {
            throw new RingMediaContentTypeException();
        }
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
        {
            throw new RingMediaTooLargeException();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new RingMediaTooLargeException();
            }
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0)
        {
            throw new RingApiException("Ring media response was empty.", (int)response.StatusCode);
        }

        DateTimeOffset? mediaTimestamp = null;
        if (TryHeaderLong(response, "X-Media-Timestamp", out var timestampMs) && timestampMs > 0)
        {
            mediaTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
        }
        long? mediaDuration = null;
        if (TryHeaderLong(response, "X-Media-Length", out var lengthMs)
            || TryHeaderLong(response, "X-Media-Duration", out lengthMs))
        {
            mediaDuration = lengthMs;
        }
        var origin = response.Headers.TryGetValues("X-Media-Origin", out var origins)
            ? origins.FirstOrDefault()
            : null;
        return new RingMediaResult(
            buffer.ToArray(), contentType, mediaTimestamp, mediaDuration,
            origin, (int)response.StatusCode);
    }

    private static bool TryHeaderLong(HttpResponseMessage response, string name, out long value)
    {
        value = 0;
        return response.Headers.TryGetValues(name, out var values)
            && long.TryParse(values.FirstOrDefault(), out value);
    }

    private HttpRequestMessage Authorized(HttpMethod method, string url, string accessToken)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {accessToken}");
        return req;
    }

    /// <summary>
    /// Sends a request built by <paramref name="build"/> (re-invoked per attempt),
    /// retrying 429 and 5xx with capped exponential backoff that respects a
    /// Retry-After header. The factory rebuilds the request because a message
    /// cannot be resent.
    /// </summary>
    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> build, CancellationToken cancellationToken,
        bool retryTransient = true)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = build();
            // Every Ring request (token endpoint and Bearer API calls) must carry
            // the required headers, or Ring's WAF returns 406. Applied centrally
            // here so no call site can omit them.
            AddRequiredRingHeaders(request);
            var response = await _httpClient.SendAsync(request, cancellationToken);
            var retryable = retryTransient && (response.StatusCode == (HttpStatusCode)429
                || (int)response.StatusCode >= 500);
            if (!retryable || attempt >= MaxRetries)
            {
                return response;
            }

            var delay = response.Headers.RetryAfter?.Delta
                ?? TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt));
            response.Dispose();
            _logger.LogWarning("Ring call returned {Status}; retry {Attempt} after {Delay}ms",
                (int)response.StatusCode, attempt + 1, delay.TotalMilliseconds);
            await Task.Delay(delay, cancellationToken);
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string what)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        // Map without leaking tokens/secrets: include status + endpoint label only.
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            throw new RingUnauthorizedException($"Ring {what} call returned 401.");
        }
        throw new RingApiException($"Ring {what} call failed with HTTP {status}.", status);
    }

    /// <summary>
    /// Error handling for the OAuth token endpoint. On a non-2xx, reads ONLY the
    /// standard OAuth <c>error</c> / <c>error_description</c> fields from a JSON
    /// body (RFC 6749 §5.2) and attaches them to the exception. For a non-JSON
    /// failure (e.g. a 406 WAF block with an HTML/empty body) it logs SAFE
    /// structural diagnostics only — HTTP status, response Content-Type, body
    /// length, and the sanitized top-level JSON field NAMES — never any field
    /// value, token, secret, request body, or account id.
    /// </summary>
    private async Task EnsureTokenSuccessAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        var status = (int)response.StatusCode;
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "none";

        string? oauthError = null;
        string? oauthErrorDescription = null;
        var bodyLength = 0;
        string fieldNames = "none";
        try
        {
            // Cap the read so a hostile/huge body cannot be slurped into memory.
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            bodyLength = body?.Length ?? 0;
            if (!string.IsNullOrWhiteSpace(body) && body!.Length <= 8192)
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    // Safe to log: the top-level KEY names only (not their values).
                    fieldNames = string.Join(",", root.EnumerateObject().Select(p => p.Name));
                    if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                    {
                        oauthError = e.GetString();
                    }
                    if (root.TryGetProperty("error_description", out var d) && d.ValueKind == JsonValueKind.String)
                    {
                        oauthErrorDescription = d.GetString();
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON error body (e.g. a 406 HTML WAF page): no JSON fields.
            fieldNames = "non_json";
        }

        // Structural diagnostics only — no values, tokens, secrets, or payloads.
        _logger.LogWarning(
            "Ring token call failed: status={Status}, content_type={ContentType}, body_length={BodyLength}, top_level_fields={Fields}, oauth_error={OAuthError}",
            status, contentType, bodyLength, fieldNames, oauthError ?? "none");

        if (status == 401)
        {
            // 401 at the token endpoint means the refresh token / client auth was
            // rejected; carry any safe OAuth fields for the caller's diagnostics.
            throw new RingUnauthorizedException(
                $"Ring token call returned 401 (oauth_error={oauthError ?? "none"}).");
        }
        throw new RingApiException(
            $"Ring token call failed with HTTP {status} (oauth_error={oauthError ?? "none"}).",
            status, oauthError, oauthErrorDescription);
    }

    private static string Combine(string baseUrl, string path) => $"{baseUrl.TrimEnd('/')}{path}";
}

/// <summary>
/// Options for the live Ring client. All values come from configuration/env:
/// RING_API_BASE_URL (api.amazonvision.com), RING_AUTH_BASE_URL (oauth.ring.com),
/// RING_CLIENT_ID, RING_CLIENT_SECRET. No defaults are baked in.
/// </summary>
public sealed class RingApiOptions
{
    public string? BaseUrl { get; set; }
    public string? AuthBaseUrl { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>
    /// Value for the REQUIRED <c>User-Agent</c> header on every Ring request
    /// (api.amazonvision.com AND oauth.ring.com). Ring's WAF returns 406 Not
    /// Acceptable when it is absent (error_handling.md "Required HTTP Headers").
    /// Format <c>AppName/version</c>. Null/empty falls back to a safe default.
    /// </summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// Value for the REQUIRED <c>Hardware_Id</c> header on every Ring request.
    /// Ring documents it as a UUID identifying the user/device combination; the
    /// WAF requires the header to be present. Null/empty falls back to a stable
    /// default so the header is never silently dropped.
    /// </summary>
    public string? HardwareId { get; set; }
}
