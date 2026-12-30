using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Api.Auth;
using Watchdog.Core.Domain;

namespace Watchdog.Tests.Discovery;

/// <summary>
/// End-to-end tests for GET /api/alerts through the REAL API host. They prove
/// household isolation and that only SAFE fields are returned (device name, event
/// type, sub_type, times, group id) — never Ring account/device ids, payloads,
/// tokens, or secrets. Reuses DeviceApiTestFactory for the magic-link sign-in.
/// </summary>
public class AlertsApiEndpointTests
{
    private static async Task<(HttpClient Client, Guid HouseholdId)> SignInAsync(
        DeviceApiTestFactory f, string email)
    {
        var client = f.NewClient();
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/auth/request-link", new { email })).StatusCode);
        var token = f.Email.LastTokenFor(email)!;
        var verify = await client.GetAsync($"/auth/verify?token={Uri.EscapeDataString(token)}&format=json");
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var me = await (await client.GetAsync("/auth/me")).Content.ReadFromJsonAsync<MeResponse>();
        return (client, me!.HouseholdId);
    }

    private static async Task SeedAlertAsync(
        DeviceApiTestFactory f, Guid householdId, string ringDeviceId, string deviceName,
        string eventType, string? subType, DateTimeOffset at)
    {
        await f.WithDbAsync<object?>(async db =>
        {
            var device = await db.Devices.FirstOrDefaultAsync(
                d => d.HouseholdId == householdId && d.RingDeviceId == ringDeviceId);
            if (device is null)
            {
                device = new Device
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    RingDeviceId = ringDeviceId,
                    Name = deviceName,
                    PowerType = PowerType.LinePowered,
                };
                db.Devices.Add(device);
            }
            var evt = new WebhookEvent
            {
                Id = Guid.NewGuid(),
                ProviderEventId = "evt-" + Guid.NewGuid().ToString("N"),
                EventType = eventType,
                DeviceId = device.Id,
                HouseholdId = householdId,
                ReceivedAt = at,
                EventTimeUtc = at,
                SubType = subType,
            };
            db.WebhookEvents.Add(evt);
            db.Alerts.Add(new Alert
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                DeviceId = device.Id,
                WebhookEventId = evt.Id,
                Score = 0.5,
                ReasonCodes = eventType,
                GroupId = Guid.NewGuid(),
                CreatedAt = at,
            });
            await db.SaveChangesAsync();
            return null;
        });
    }

    [Fact]
    public async Task Alerts_endpoint_returns_only_the_signed_in_households_alerts()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, householdId) = await SignInAsync(factory, "owner@example.com");

        var t0 = DateTimeOffset.Parse("2026-12-20T00:00:00Z");
        await SeedAlertAsync(factory, householdId, "ring-mine", "Backdoor", "motion_detected", "human", t0);

        // A foreign household's alert must never appear.
        var otherHousehold = Guid.NewGuid();
        await factory.WithDbAsync<object?>(async db =>
        {
            db.Households.Add(new Household { Id = otherHousehold, CreatedAt = t0 });
            await db.SaveChangesAsync();
            return null;
        });
        await SeedAlertAsync(factory, otherHousehold, "ring-theirs", "Someone else cam", "motion_detected", null, t0);

        var page = await (await client.GetAsync("/api/alerts")).Content.ReadFromJsonAsync<AlertPageDto>();

        var alert = Assert.Single(page!.Alerts);
        Assert.Equal("Backdoor", alert.DeviceName);
        Assert.Equal("motion_detected", alert.EventType);
        Assert.Equal("human", alert.SubType);
        Assert.NotEqual(Guid.Empty, alert.GroupId);
    }

    [Fact]
    public async Task Alerts_endpoint_payload_leaks_no_ring_ids_or_secrets()
    {
        using var factory = new DeviceApiTestFactory();
        var (client, householdId) = await SignInAsync(factory, "privacy@example.com");
        var t0 = DateTimeOffset.Parse("2026-12-20T00:00:00Z");
        await SeedAlertAsync(factory, householdId, "ring-secret-device-id", "Backdoor", "motion_detected", null, t0);

        var body = await (await client.GetAsync("/api/alerts")).Content.ReadAsStringAsync();

        // The raw Ring device id and the Ring account id never appear in the JSON.
        Assert.DoesNotContain("ring-secret-device-id", body);
        Assert.DoesNotContain("ringAccountId", body);
        Assert.DoesNotContain("accessToken", body);
        // The safe device name is present.
        Assert.Contains("Backdoor", body);
    }

    [Fact]
    public async Task Alerts_endpoint_requires_a_session()
    {
        using var factory = new DeviceApiTestFactory();
        var client = factory.NewClient();
        var response = await client.GetAsync("/api/alerts");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private sealed record MeResponse(Guid UserId, Guid HouseholdId);
    private sealed record AlertDto(
        Guid Id, string DeviceName, string EventType, string? SubType,
        DateTimeOffset? EventTimeUtc, DateTimeOffset CreatedAt, Guid GroupId);
    private sealed record AlertPageDto(List<AlertDto> Alerts, string? NextCursor);
}
