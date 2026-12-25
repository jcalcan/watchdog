using System.Net;
using System.Net.Http.Json;
using Watchdog.Api.Auth;

namespace Watchdog.Tests.Discovery;

/// <summary>
/// End-to-end tests for the notification settings API through the REAL host.
/// Covers round-trip of preferences, validation, and household isolation.
/// </summary>
public class NotificationsApiEndpointTests
{
    private static async Task<(HttpClient Client, string Csrf, Guid HouseholdId)> SignInAsync(
        DeviceApiTestFactory f, string email)
    {
        var client = f.NewClient();
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/auth/request-link", new { email })).StatusCode);
        var token = f.Email.LastTokenFor(email)!;
        var verify = await client.GetAsync($"/auth/verify?token={Uri.EscapeDataString(token)}&format=json");
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var csrf = ExtractCookie(verify, SessionCookie.CsrfCookieName)!;
        var me = await (await client.GetAsync("/auth/me")).Content.ReadFromJsonAsync<MeResponse>();
        return (client, csrf, me!.HouseholdId);
    }

    private static HttpRequestMessage Put(string csrf, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/notifications")
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
        return req;
    }

    [Fact]
    public async Task Defaults_are_returned_before_any_save()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, _, _) = await SignInAsync(factory, "pref@example.com");

        var prefs = await (await client.GetAsync("/api/notifications")).Content.ReadFromJsonAsync<PrefView>();
        Assert.True(prefs!.EmailAlertsEnabled);        // default on
        Assert.Null(prefs.QuietHoursStart);
        Assert.Empty(prefs.MutedDeviceIds);
    }

    [Fact]
    public async Task Preferences_round_trip_and_persist()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, csrf, _) = await SignInAsync(factory, "rt@example.com");

        var save = await client.SendAsync(Put(csrf, new
        {
            emailAlertsEnabled = true,
            quietHoursStart = "22:00",
            quietHoursEnd = "07:00",
            quietHoursTimeZone = "America/Chicago",
            minEventTypes = new[] { "motion_detected" },
            mutedDeviceIds = Array.Empty<string>(),
        }));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var prefs = await (await client.GetAsync("/api/notifications")).Content.ReadFromJsonAsync<PrefView>();
        Assert.True(prefs!.EmailAlertsEnabled);
        Assert.Equal("22:00", prefs.QuietHoursStart);
        Assert.Equal("07:00", prefs.QuietHoursEnd);
        Assert.Equal("America/Chicago", prefs.QuietHoursTimeZone);
        Assert.Contains("motion_detected", prefs.MinEventTypes);
    }

    [Fact]
    public async Task Invalid_time_and_timezone_are_rejected()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, csrf, _) = await SignInAsync(factory, "bad@example.com");

        var badTime = await client.SendAsync(Put(csrf, new
        {
            emailAlertsEnabled = true, quietHoursStart = "25:99", quietHoursEnd = (string?)null,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, badTime.StatusCode);

        var badTz = await client.SendAsync(Put(csrf, new
        {
            emailAlertsEnabled = true, quietHoursTimeZone = "Not/AZone",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, badTz.StatusCode);
    }

    [Fact]
    public async Task Preferences_are_household_scoped()
    {
        using var factory = new DeviceApiTestFactory();
        var (clientA, csrfA, _) = await SignInAsync(factory, "a@example.com");
        await clientA.SendAsync(Put(csrfA, new { emailAlertsEnabled = false }));

        // A different user/household has its own (default) preferences.
        var (clientB, _, _) = await SignInAsync(factory, "b@example.com");
        var prefsB = await (await clientB.GetAsync("/api/notifications")).Content.ReadFromJsonAsync<PrefView>();
        Assert.True(prefsB!.EmailAlertsEnabled); // B unaffected by A turning email off
    }

    [Fact]
    public async Task Settings_endpoint_requires_a_session()
    {
        using var factory = new DeviceApiTestFactory();
        var client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/notifications")).StatusCode);
    }

    private static string? ExtractCookie(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return null;
        foreach (var c in cookies)
        {
            var kv = c.Split(';', 2)[0].Split('=', 2);
            if (kv.Length == 2 && kv[0] == name) return kv[1];
        }
        return null;
    }

    [Fact]
    public async Task Health_preferences_round_trip()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, csrf, _) = await SignInAsync(factory, "health@example.com");

        var save = await client.SendAsync(Put(csrf, new
        {
            emailAlertsEnabled = true,
            deviceOfflineAlertsEnabled = true,
            lowBatteryThreshold = 15,
            poorSignalAlertsEnabled = true,
            reminderIntervalMinutes = 120,
        }));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var prefs = await (await client.GetAsync("/api/notifications")).Content.ReadFromJsonAsync<PrefView>();
        Assert.True(prefs!.DeviceOfflineAlertsEnabled);
        Assert.Equal(15, prefs.LowBatteryThreshold);
        Assert.True(prefs.PoorSignalAlertsEnabled);
        Assert.Equal(120, prefs.ReminderIntervalMinutes);
    }

    [Fact]
    public async Task Invalid_battery_threshold_is_rejected()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, csrf, _) = await SignInAsync(factory, "badbat@example.com");

        var response = await client.SendAsync(Put(csrf, new
        {
            emailAlertsEnabled = true, lowBatteryThreshold = 150,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Health_summary_is_empty_and_scoped_by_session()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, _, _) = await SignInAsync(factory, "sum@example.com");

        var summary = await (await client.GetAsync("/api/notifications/health-summary"))
            .Content.ReadFromJsonAsync<List<AttentionView>>();
        Assert.Empty(summary!); // no active conditions for a fresh household

        // Unauthenticated is rejected.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await factory.NewClient().GetAsync("/api/notifications/health-summary")).StatusCode);
    }

    private sealed record MeResponse(Guid UserId, Guid HouseholdId);
    private sealed record PrefView(
        bool EmailAlertsEnabled, bool PushAlertsEnabled, string? QuietHoursStart, string? QuietHoursEnd,
        string? QuietHoursTimeZone, string[] MinEventTypes, string[] MutedDeviceIds,
        bool DeviceOfflineAlertsEnabled, int? LowBatteryThreshold,
        bool PoorSignalAlertsEnabled, int? ReminderIntervalMinutes);
    [Fact]
    public async Task Push_config_unconfigured_and_subscribe_requires_config()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, csrf, _) = await SignInAsync(factory, "push@example.com");

        var config = await (await client.GetAsync("/api/push/config"))
            .Content.ReadFromJsonAsync<PushConfigView>();
        Assert.False(config!.Configured); // no VAPID env in tests: graceful
        Assert.Null(config.PublicKey);
        Assert.Equal(0, config.SubscriptionCount);

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/push/subscriptions")
        {
            Content = JsonContent.Create(new
            {
                endpoint = "https://push.example/sub1",
                keys = new { p256dh = "p256", auth = "auth" },
            }),
        };
        req.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(req)).StatusCode);

        // Unauthenticated + missing CSRF are rejected.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await factory.NewClient().GetAsync("/api/push/config")).StatusCode);
        var noCsrf = new HttpRequestMessage(HttpMethod.Post, "/api/push/subscriptions")
        {
            Content = JsonContent.Create(new { endpoint = "https://push.example/x" }),
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(noCsrf)).StatusCode);
    }

    private sealed record PushConfigView(bool Configured, string? PublicKey, int SubscriptionCount);
    private sealed record AttentionView(
        Guid DeviceId, string DeviceName, string Reason, DateTimeOffset Since, DateTimeOffset LastSampleAt);
}
