using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Accounts;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// End-to-end tests for the 6-digit email sign-in code (the installed-PWA path:
/// magic links open the system browser, so the code is typed into the app).
/// The code shares the token row, 15-minute expiry, and single use with its
/// link; failures are neutral and attempt-limited.
/// </summary>
public class SignInCodeTests
{
    private static HttpClient NewClient(IdentityTestFactory f) =>
        f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    private static async Task RequestAsync(HttpClient client, string email, string? returnPath = null) =>
        Assert.Equal(
            HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/auth/request-link", new { email, returnPath })).StatusCode);

    private static Task<HttpResponseMessage> VerifyCodeAsync(HttpClient client, string email, string code) =>
        client.PostAsJsonAsync("/auth/verify-code", new { email, code });

    private static string WrongCode(string actual) =>
        ((int.Parse(actual) + 1) % 1_000_000).ToString("D6");

    [Fact]
    public async Task Code_signs_in_creates_household_and_session_works()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "pwa@example.com");
        var code = factory.Email.LastCodeFor("pwa@example.com");
        Assert.NotNull(code);
        Assert.Matches("^[0-9]{6}$", code!);

        var verify = await VerifyCodeAsync(client, "pwa@example.com", code!);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var body = await verify.Content.ReadFromJsonAsync<VerifyCodeResponse>();
        Assert.True(body!.SignedIn);
        Assert.NotEqual(Guid.Empty, body.HouseholdId);
        Assert.Null(body.ReturnPath);

        // Session + CSRF cookies were set in THIS client (the PWA), so /auth/me works.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/auth/me")).StatusCode);
        Assert.Contains(
            verify.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("wd_session=", StringComparison.Ordinal));
        Assert.Contains(
            verify.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("wd_csrf=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Code_is_single_use_and_consumes_its_link_too()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "once@example.com");
        var code = factory.Email.LastCodeFor("once@example.com")!;
        var token = factory.Email.LastTokenFor("once@example.com")!;

        Assert.Equal(HttpStatusCode.OK, (await VerifyCodeAsync(client, "once@example.com", code)).StatusCode);
        // Second use of the code fails...
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await VerifyCodeAsync(NewClient(factory), "once@example.com", code)).StatusCode);
        // ...and the paired magic link is spent with it.
        var link = await NewClient(factory).GetAsync($"/auth/verify?token={token}&format=json");
        Assert.Equal(HttpStatusCode.BadRequest, link.StatusCode);
    }

    [Fact]
    public async Task Link_use_consumes_its_code_too()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "linkfirst@example.com");
        var code = factory.Email.LastCodeFor("linkfirst@example.com")!;
        var token = factory.Email.LastTokenFor("linkfirst@example.com")!;

        var link = await client.GetAsync($"/auth/verify?token={token}&format=json");
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await VerifyCodeAsync(NewClient(factory), "linkfirst@example.com", code)).StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_lock_the_code_after_max_attempts_but_link_still_works()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "lockout@example.com");
        var code = factory.Email.LastCodeFor("lockout@example.com")!;
        var token = factory.Email.LastTokenFor("lockout@example.com")!;
        var wrong = WrongCode(code);

        for (var i = 0; i < IdentityService.MaxCodeAttempts; i++)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await VerifyCodeAsync(client, "lockout@example.com", wrong)).StatusCode);
        }

        // Even the correct code is now dead...
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await VerifyCodeAsync(client, "lockout@example.com", code)).StatusCode);
        // ...attempts were recorded...
        var attempts = await factory.WithDbAsync(db =>
            db.MagicLinkTokens.Select(t => t.CodeAttempts).SingleAsync());
        Assert.Equal(IdentityService.MaxCodeAttempts, attempts);
        // ...but the high-entropy link from the same email still signs in.
        var link = await NewClient(factory).GetAsync($"/auth/verify?token={token}&format=json");
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
    }

    [Fact]
    public async Task Expired_code_is_rejected()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "expired-code@example.com");
        var code = factory.Email.LastCodeFor("expired-code@example.com")!;
        factory.Clock.Advance(IdentityService.MagicLinkLifetime + TimeSpan.FromMinutes(1));

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await VerifyCodeAsync(client, "expired-code@example.com", code)).StatusCode);
        var sessions = await factory.WithDbAsync(db => db.UserSessions.CountAsync());
        Assert.Equal(0, sessions);
    }

    [Fact]
    public async Task Unknown_email_wrong_code_and_malformed_code_are_neutral()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "known@example.com");
        var code = factory.Email.LastCodeFor("known@example.com")!;

        // A real code presented for a different email must not sign anyone in.
        var otherEmail = await VerifyCodeAsync(client, "other@example.com", code);
        var wrong = await VerifyCodeAsync(client, "known@example.com", WrongCode(code));
        var malformed = await VerifyCodeAsync(client, "known@example.com", "12ab");
        var empty = await VerifyCodeAsync(client, "", "");

        foreach (var response in new[] { otherEmail, wrong, malformed, empty })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Invalid or expired code", await response.Content.ReadAsStringAsync());
        }
        var sessions = await factory.WithDbAsync(db => db.UserSessions.CountAsync());
        Assert.Equal(0, sessions);
    }

    [Fact]
    public async Task Code_is_hashed_at_rest()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "hashed@example.com");
        var code = factory.Email.LastCodeFor("hashed@example.com")!;

        var stored = await factory.WithDbAsync(db =>
            db.MagicLinkTokens.Select(t => t.CodeHash).SingleAsync());
        Assert.NotNull(stored);
        Assert.NotEqual(code, stored);
        Assert.Matches("^[0-9a-f]{64}$", stored!);
    }

    [Fact]
    public async Task Return_path_is_preserved_through_code_sign_in()
    {
        using var factory = new IdentityTestFactory();
        var client = NewClient(factory);

        await RequestAsync(client, "ring@example.com", "/ring/link?nonce=abc&time=1700000000000");
        var code = factory.Email.LastCodeFor("ring@example.com")!;

        var verify = await VerifyCodeAsync(client, "ring@example.com", code);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var body = await verify.Content.ReadFromJsonAsync<VerifyCodeResponse>();
        Assert.Equal("/ring/link?nonce=abc&time=1700000000000", body!.ReturnPath);
    }

    private sealed record VerifyCodeResponse(bool SignedIn, Guid HouseholdId, string? ReturnPath);
}
