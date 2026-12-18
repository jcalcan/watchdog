using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Api.Auth;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;

namespace Watchdog.Tests.Discovery;

/// <summary>
/// End-to-end device/discovery tests through the REAL API host. They prove the
/// three staging gaps are closed:
///   - discovery runs automatically right after a successful claim;
///   - loading the dashboard for a linked household with zero devices triggers
///     discovery and populates the list (no relink);
///   - the Refresh devices endpoint re-runs discovery idempotently (no dup rows).
/// </summary>
public class DeviceApiEndpointTests
{
    /// <summary>
    /// Signs a user in via the real magic-link flow and returns an authenticated
    /// client, the CSRF token (for state-changing POSTs), and the household id.
    /// </summary>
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

    /// <summary>POSTs the Ring authorization code to the real Token Exchange URL (form-encoded).</summary>
    private static async Task TokenExchangeAsync(DeviceApiTestFactory f)
    {
        using var client = f.NewClient();
        var form = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("code", "auth-code") });
        var response = await client.PostAsync("/auth/ring/token-exchange", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Computes the Account Link nonce the server expects for the fake account.</summary>
    private static (string Nonce, long TimeMs) ComputeNonce(DeviceApiTestFactory f)
    {
        var timeMs = f.Clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(DeviceApiTestFactory.HmacKey, timeMs, f.Ring.AccountId);
        return (nonce, timeMs);
    }

    [Fact]
    public async Task Discovery_runs_automatically_after_a_successful_claim()
    {
        using var factory = new DeviceApiTestFactory();
        factory.Ring.Devices = new()
        {
            new("ring-backdoor", "Backdoor", "camera", PowerType.LinePowered),
            new("ring-indoor", "Indoor cam", "camera", PowerType.LinePowered),
        };

        var (client, csrf, householdId) = await SignInAsync(factory, "claim@example.com");
        await TokenExchangeAsync(factory); // Ring stored an unclaimed link for the fake account

        var (nonce, timeMs) = ComputeNonce(factory);
        var complete = new HttpRequestMessage(HttpMethod.Post, "/auth/ring/complete")
        {
            Content = JsonContent.Create(new { nonce, timeMs }),
        };
        complete.Headers.Add(SessionCookie.CsrfHeaderName, csrf);

        var response = await client.SendAsync(complete);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Claim completed AND devices were discovered as part of it, with no second
        // manual step: the household now owns both devices.
        var devices = await factory.WithDbAsync(db =>
            db.Devices.Where(d => d.HouseholdId == householdId && d.RemovedAt == null).ToListAsync());
        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => d.RingDeviceId == "ring-backdoor");
        Assert.Contains(devices, d => d.RingDeviceId == "ring-indoor");
    }

    [Fact]
    public async Task Linked_household_with_zero_devices_triggers_discovery_on_dashboard_load()
    {
        using var factory = new DeviceApiTestFactory();
        factory.Ring.Devices = new()
        {
            new("ring-backdoor", "Backdoor", "camera", PowerType.LinePowered),
            new("ring-indoor", "Indoor cam", "camera", PowerType.LinePowered),
        };

        var (client, _, householdId) = await SignInAsync(factory, "zero@example.com");

        // Seed the exact stuck state: a CLAIMED, linked account but NO device rows,
        // as if the earlier claim never ran discovery.
        await SeedClaimedLinkWithoutDevicesAsync(factory, householdId);
        var before = await factory.WithDbAsync(db => db.Devices.CountAsync(d => d.HouseholdId == householdId));
        Assert.Equal(0, before);

        // Loading the dashboard device list self-heals: discovery runs once and the
        // response already contains the devices.
        var devices = await (await client.GetAsync("/api/devices")).Content.ReadFromJsonAsync<List<DeviceDto>>();
        Assert.Equal(2, devices!.Count);
        Assert.Contains(devices, d => d.RingDeviceId == "ring-backdoor");
        Assert.Contains(devices, d => d.RingDeviceId == "ring-indoor");
    }

    [Fact]
    public async Task Refresh_devices_rediscovers_and_never_duplicates_rows()
    {
        using var factory = new DeviceApiTestFactory();
        factory.Ring.Devices = new()
        {
            new("ring-backdoor", "Backdoor", "camera", PowerType.LinePowered),
            new("ring-indoor", "Indoor cam", "camera", PowerType.LinePowered),
        };

        var (client, csrf, householdId) = await SignInAsync(factory, "refresh@example.com");
        await SeedClaimedLinkWithoutDevicesAsync(factory, householdId);

        async Task<List<DeviceDto>> RefreshAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/devices/refresh");
            request.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<List<DeviceDto>>())!;
        }

        var first = await RefreshAsync();
        Assert.Equal(2, first.Count);

        factory.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await RefreshAsync();
        Assert.Equal(2, second.Count); // same two, not four

        // The database holds exactly two rows, unique by (household, ring device id).
        var (rowCount, distinctCount) = await factory.WithDbAsync(async db =>
        {
            var rows = await db.Devices.Where(d => d.HouseholdId == householdId).ToListAsync();
            var distinct = rows.Select(d => d.RingDeviceId).Distinct().Count();
            return (rows.Count, distinct);
        });
        Assert.Equal(2, rowCount);
        Assert.Equal(2, distinctCount);
    }

    /// <summary>
    /// Runs the real token exchange, then flips the resulting unclaimed link to a
    /// CLAIMED link owned by the household, leaving ZERO device rows. This is the
    /// precise stuck state the staging household was in.
    /// </summary>
    private static async Task SeedClaimedLinkWithoutDevicesAsync(DeviceApiTestFactory factory, Guid householdId)
    {
        await TokenExchangeAsync(factory);
        await factory.WithDbAsync<object?>(async db =>
        {
            var link = await db.RingAccountLinks.SingleAsync(l => l.RingAccountId == factory.Ring.AccountId);
            link.HouseholdId = householdId;
            link.ClaimStatus = ClaimStatus.Claimed;
            link.LinkedAt = factory.Clock.UtcNow;
            link.UnclaimedCreatedAt = null;
            await db.SaveChangesAsync();
            return null;
        });
    }

    private static string? ExtractCookie(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            return null;
        }
        foreach (var c in cookies)
        {
            var kv = c.Split(';', 2)[0].Split('=', 2);
            if (kv.Length == 2 && kv[0] == name)
            {
                return kv[1];
            }
        }
        return null;
    }

    private sealed record MeResponse(Guid UserId, Guid HouseholdId);
    private sealed record DeviceDto(Guid Id, string RingDeviceId, string Name);
}
