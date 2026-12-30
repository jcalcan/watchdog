using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Api.Auth;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Tests.Discovery;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// Browser-facing magic-link behavior: a verified link opened in a browser must
/// REDIRECT (302) rather than hand back a downloadable JSON body, a pending Ring
/// Account Link resumes after the magic-link round-trip (even across tabs), an
/// expired pending claim fails safely, and a spent nonce cannot be replayed.
///
/// Uses the DeviceApiTestFactory so a valid Account Link nonce can be computed
/// for the fake Ring account and claim flow runs end to end.
/// </summary>
public class MagicLinkBrowserFlowTests
{
    private static HttpRequestMessage BrowserVerify(string token, string? returnPathIgnored = null)
    {
        // A real browser navigation: Accept: text/html, no explicit JSON request.
        var request = new HttpRequestMessage(HttpMethod.Get, $"/auth/verify?token={Uri.EscapeDataString(token)}");
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        return request;
    }

    /// <summary>Requests a magic link for an email, optionally binding a return path.</summary>
    private static async Task<string> RequestLinkAsync(
        DeviceApiTestFactory f, HttpClient client, string email, string? returnPath = null)
    {
        object body = returnPath is null ? new { email } : new { email, returnPath };
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/auth/request-link", body)).StatusCode);
        return f.Email.LastTokenFor(email)!;
    }

    [Fact]
    public async Task Browser_verify_redirects_and_does_not_return_json()
    {
        using var factory = new DeviceApiTestFactory();
        var client = factory.NewClient();

        var token = await RequestLinkAsync(factory, client, "browser@example.com");
        var response = await client.SendAsync(BrowserVerify(token));

        // 302 to the dashboard, NOT a 200 JSON body a browser would download.
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.ToString());

        var contentType = response.Content.Headers.ContentType?.MediaType;
        Assert.NotEqual("application/json", contentType);

        // The session cookie was still set on the redirect, so the browser lands signed in.
        Assert.Contains(response.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith($"{SessionCookie.Name}=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Api_client_still_gets_json_when_it_asks_for_it()
    {
        using var factory = new DeviceApiTestFactory();
        var client = factory.NewClient();

        var token = await RequestLinkAsync(factory, client, "api@example.com");
        var request = new HttpRequestMessage(HttpMethod.Get, $"/auth/verify?token={Uri.EscapeDataString(token)}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Pending_ring_claim_resumes_after_sign_in_in_another_tab()
    {
        using var factory = new DeviceApiTestFactory();

        // A pending Ring link exists (token exchanged, unclaimed), and the user is
        // signed out. They request a magic link from /ring/link, so the pending
        // path is bound to the token.
        await TokenExchangeAsync(factory);
        var (nonce, timeMs) = ComputeNonce(factory);
        var pending = $"/ring/link?nonce={Uri.EscapeDataString(nonce)}&time={timeMs}";

        var requestClient = factory.NewClient();
        var token = await RequestLinkAsync(factory, requestClient, "resume@example.com", returnPath: pending);

        // The email is opened in ANOTHER tab/client with no prior URL state.
        var otherTab = factory.NewClient();
        var verify = await otherTab.SendAsync(BrowserVerify(token));

        // The verified link redirects straight back to the pending /ring/link with
        // the SAME nonce+time, so the claim resumes with no lost context.
        Assert.Equal(HttpStatusCode.Redirect, verify.StatusCode);
        Assert.Equal(pending, verify.Headers.Location!.ToString());

        // And completing with that nonce now succeeds and claims the link.
        var csrf = ExtractCookie(verify, SessionCookie.CsrfCookieName)!;
        var complete = new HttpRequestMessage(HttpMethod.Post, "/auth/ring/complete")
        {
            Content = JsonContent.Create(new { nonce, timeMs }),
        };
        complete.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
        Assert.Equal(HttpStatusCode.OK, (await otherTab.SendAsync(complete)).StatusCode);

        var link = await factory.WithDbAsync(db =>
            db.RingAccountLinks.SingleAsync(l => l.RingAccountId == factory.Ring.AccountId));
        Assert.Equal(ClaimStatus.Claimed, link.ClaimStatus);
    }

    [Fact]
    public async Task Expired_pending_claim_fails_safely()
    {
        using var factory = new DeviceApiTestFactory();

        await TokenExchangeAsync(factory);
        var (nonce, timeMs) = ComputeNonce(factory);
        var pending = $"/ring/link?nonce={Uri.EscapeDataString(nonce)}&time={timeMs}";

        var (client, csrf, _) = await SignInWithReturnPathAsync(factory, "expired@example.com", pending);

        // Let the 10-minute nonce window lapse before completing.
        factory.Clock.Advance(AccountLinkingService.NonceWindow + TimeSpan.FromMinutes(1));

        var complete = new HttpRequestMessage(HttpMethod.Post, "/auth/ring/complete")
        {
            Content = JsonContent.Create(new { nonce, timeMs }),
        };
        complete.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
        var response = await client.SendAsync(complete);

        // Fails safely: 400, and the link is NOT claimed.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var link = await factory.WithDbAsync(db =>
            db.RingAccountLinks.SingleAsync(l => l.RingAccountId == factory.Ring.AccountId));
        Assert.Equal(ClaimStatus.Unclaimed, link.ClaimStatus);
    }

    [Fact]
    public async Task Replay_of_a_spent_nonce_cannot_claim_twice()
    {
        using var factory = new DeviceApiTestFactory();

        await TokenExchangeAsync(factory);
        var (nonce, timeMs) = ComputeNonce(factory);
        var pending = $"/ring/link?nonce={Uri.EscapeDataString(nonce)}&time={timeMs}";

        var (client, csrf, householdId) = await SignInWithReturnPathAsync(factory, "replay@example.com", pending);

        HttpRequestMessage Complete()
        {
            var r = new HttpRequestMessage(HttpMethod.Post, "/auth/ring/complete")
            {
                Content = JsonContent.Create(new { nonce, timeMs }),
            };
            r.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
            return r;
        }

        // First completion claims the link for this household.
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Complete())).StatusCode);

        // Replaying the SAME nonce does not re-claim or re-assign: the link stays
        // claimed by the same household, and there is still exactly one link row.
        await client.SendAsync(Complete());

        var (count, owner, status) = await factory.WithDbAsync(async db =>
        {
            var links = await db.RingAccountLinks.Where(l => l.RingAccountId == factory.Ring.AccountId).ToListAsync();
            return (links.Count, links[0].HouseholdId, links[0].ClaimStatus);
        });
        Assert.Equal(1, count);
        Assert.Equal(householdId, owner);
        Assert.Equal(ClaimStatus.Claimed, status);
    }

    // --- helpers --------------------------------------------------------------

    private static async Task TokenExchangeAsync(DeviceApiTestFactory f)
    {
        using var client = f.NewClient();
        var form = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("code", "auth-code") });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/auth/ring/token-exchange", form)).StatusCode);
    }

    private static (string Nonce, long TimeMs) ComputeNonce(DeviceApiTestFactory f)
    {
        var timeMs = f.Clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(DeviceApiTestFactory.HmacKey, timeMs, f.Ring.AccountId);
        return (nonce, timeMs);
    }

    private static async Task<(HttpClient Client, string Csrf, Guid HouseholdId)> SignInWithReturnPathAsync(
        DeviceApiTestFactory f, string email, string returnPath)
    {
        var client = f.NewClient();
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/auth/request-link", new { email, returnPath })).StatusCode);
        var token = f.Email.LastTokenFor(email)!;
        var verify = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/auth/verify?token={Uri.EscapeDataString(token)}&format=json"));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var csrf = ExtractCookie(verify, SessionCookie.CsrfCookieName)!;
        var me = await (await client.GetAsync("/auth/me")).Content.ReadFromJsonAsync<MeResponse>();
        return (client, csrf, me!.HouseholdId);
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
}
