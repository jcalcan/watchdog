using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Accounts;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// End-to-end identity tests through the REAL API host: magic-link request,
/// verify, session, sign-out, and household creation/reuse. Cookies flow through
/// the HttpClient's handler so session binding is exercised for real.
/// </summary>
public class IdentitySessionTests
{
    private static HttpClient NewClient(IdentityTestFactory f) =>
        f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    private static async Task<HttpResponseMessage> RequestLinkAsync(HttpClient client, string email) =>
        await client.PostAsJsonAsync("/auth/request-link", new { email });

    // These tests exercise the API/JSON contract of verify, so they ask for JSON
    // explicitly (?format=json). A real browser navigation omits this and is
    // redirected instead — covered by MagicLinkBrowserFlowTests.
    private static async Task<HttpResponseMessage> VerifyAsync(HttpClient client, string token) =>
        await client.GetAsync($"/auth/verify?token={Uri.EscapeDataString(token)}&format=json");

    [Fact]
    public async Task First_sign_in_creates_user_household_and_owner_membership()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        Assert.Equal(HttpStatusCode.Accepted, (await RequestLinkAsync(client, "owner@example.com")).StatusCode);
        var token = factory.Email.LastTokenFor("owner@example.com");
        Assert.False(string.IsNullOrEmpty(token));

        var verify = await VerifyAsync(client, token!);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        var (users, households, owners) = await factory.WithDbAsync(async db => (
            await db.Users.CountAsync(u => u.Email == "owner@example.com"),
            await db.Households.CountAsync(),
            await db.HouseholdMembers.CountAsync(m => m.Role == Watchdog.Core.Domain.HouseholdRole.Owner)));

        Assert.Equal(1, users);
        Assert.Equal(1, households);
        Assert.Equal(1, owners);

        // The session now authorizes /auth/me.
        var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task Returning_sign_in_reuses_household_no_duplicate()
    {
        using var factory = new IdentityTestFactory();

        async Task<Guid> SignInAsync()
        {
            var client = NewClient(factory);
            await RequestLinkAsync(client, "repeat@example.com");
            var token = factory.Email.LastTokenFor("repeat@example.com")!;
            var verify = await VerifyAsync(client, token);
            Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
            var body = await verify.Content.ReadFromJsonAsync<VerifyResponse>();
            return body!.HouseholdId;
        }

        var first = await SignInAsync();
        var second = await SignInAsync();

        Assert.Equal(first, second); // same household reused

        var (users, households) = await factory.WithDbAsync(async db => (
            await db.Users.CountAsync(u => u.Email == "repeat@example.com"),
            await db.Households.CountAsync()));
        Assert.Equal(1, users);       // one user
        Assert.Equal(1, households);  // NO duplicate household
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestLinkAsync(client, "expired@example.com");
        var token = factory.Email.LastTokenFor("expired@example.com")!;

        // Advance past the 15-minute lifetime.
        factory.Clock.Advance(IdentityService.MagicLinkLifetime + TimeSpan.FromMinutes(1));

        var verify = await VerifyAsync(client, token);
        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);

        var sessions = await factory.WithDbAsync(db => db.UserSessions.CountAsync());
        Assert.Equal(0, sessions); // no session minted
    }

    [Fact]
    public async Task Reused_token_is_rejected_on_second_use()
    {
        using var factory = new IdentityTestFactory();

        await RequestLinkAsync(NewClient(factory), "reuse@example.com");
        var token = factory.Email.LastTokenFor("reuse@example.com")!;

        var firstUse = await VerifyAsync(NewClient(factory), token);
        Assert.Equal(HttpStatusCode.OK, firstUse.StatusCode);

        var secondUse = await VerifyAsync(NewClient(factory), token);
        Assert.Equal(HttpStatusCode.BadRequest, secondUse.StatusCode); // single use spent
    }

    [Fact]
    public async Task Unknown_email_response_is_neutral_and_identical()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        // Known account first.
        await RequestLinkAsync(client, "known@example.com");
        var known = await RequestLinkAsync(NewClient(factory), "known@example.com");

        // Unknown account.
        var unknown = await RequestLinkAsync(NewClient(factory), "nobody@example.com");

        // Same status and same body shape — reveals nothing about existence.
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(
            await known.Content.ReadAsStringAsync(),
            await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Sign_out_revokes_session()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestLinkAsync(client, "logout@example.com");
        var token = factory.Email.LastTokenFor("logout@example.com")!;
        var verify = await VerifyAsync(client, token);

        // Capture the CSRF token the server set so we can echo it (double-submit).
        var csrf = ExtractCookie(verify, Watchdog.Api.Auth.SessionCookie.CsrfCookieName);
        Assert.False(string.IsNullOrEmpty(csrf));

        // Authenticated before sign-out.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/auth/me")).StatusCode);

        var signout = new HttpRequestMessage(HttpMethod.Post, "/auth/signout");
        signout.Headers.Add(Watchdog.Api.Auth.SessionCookie.CsrfHeaderName, csrf);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(signout)).StatusCode);

        // Session revoked: /auth/me now 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/auth/me")).StatusCode);

        var revoked = await factory.WithDbAsync(db => db.UserSessions.CountAsync(s => s.RevokedAt != null));
        Assert.Equal(1, revoked);
    }

    [Fact]
    public async Task State_changing_request_without_csrf_is_rejected()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestLinkAsync(client, "csrf@example.com");
        await VerifyAsync(client, factory.Email.LastTokenFor("csrf@example.com")!);

        // POST without the CSRF header -> 403 even though authenticated.
        var signout = new HttpRequestMessage(HttpMethod.Post, "/auth/signout");
        var response = await client.SendAsync(signout);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_data_endpoint_is_rejected()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        var response = await client.GetAsync("/api/devices");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Cross_household_device_access_is_rejected()
    {
        using var factory = new IdentityTestFactory();

        // User A signs in and gets household A.
        var clientA = NewClient(factory);
        await RequestLinkAsync(clientA, "a@example.com");
        await VerifyAsync(clientA, factory.Email.LastTokenFor("a@example.com")!);
        var householdA = (await (await clientA.GetAsync("/auth/me")).Content.ReadFromJsonAsync<MeResponse>())!.HouseholdId;

        // Seed a device owned by a DIFFERENT household B.
        var deviceB = Guid.NewGuid();
        var householdB = Guid.NewGuid();
        await factory.WithDbAsync<object?>(async db =>
        {
            db.Households.Add(new Watchdog.Core.Domain.Household { Id = householdB, CreatedAt = factory.Clock.UtcNow });
            db.Devices.Add(new Watchdog.Core.Domain.Device
            {
                Id = deviceB,
                HouseholdId = householdB,
                RingDeviceId = "ring-b-1",
                Name = "Someone else's door",
                PowerType = Watchdog.Core.Domain.PowerType.Battery,
            });
            await db.SaveChangesAsync();
            return null;
        });

        Assert.NotEqual(householdA, householdB);

        // User A asks for household B's device health -> 404 (scoped out), never the data.
        var response = await clientA.GetAsync($"/api/devices/{deviceB}/health");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Reads a Set-Cookie value by name from a response, or null.</summary>
    private static string? ExtractCookie(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            return null;
        }
        foreach (var c in cookies)
        {
            var first = c.Split(';', 2)[0];
            var kv = first.Split('=', 2);
            if (kv.Length == 2 && kv[0] == name)
            {
                return kv[1];
            }
        }
        return null;
    }

    private sealed record VerifyResponse(bool SignedIn, Guid HouseholdId);
    private sealed record MeResponse(Guid UserId, Guid HouseholdId);
}
