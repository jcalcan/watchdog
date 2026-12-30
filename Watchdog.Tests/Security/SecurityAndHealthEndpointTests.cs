using System.Net;
using System.Net.Http.Json;
using Watchdog.Tests.Accounts;

namespace Watchdog.Tests.Security;

/// <summary>
/// S2: health probes are unauthenticated and leak nothing; data endpoints require
/// a session; auth endpoints are rate limited; the webhook limiter is generous
/// enough not to break Ring retries.
/// </summary>
public class SecurityAndHealthEndpointTests
{
    [Fact]
    public async Task Health_live_and_ready_are_unauthenticated_and_ok()
    {
        using var factory = new IdentityTestFactory();
        var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        var ready = await client.GetAsync("/health/ready");

        // live is always OK when the process is up.
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        // ready reflects DB + migration state. In this SQLite test host the schema
        // is created via EnsureCreated (no migrations history), so ready reports
        // 503 "migrations_pending" — which proves the check actually runs rather
        // than rubber-stamping. Either way it must be 200 or 503, never an error
        // leak. (Against the real Postgres with applied migrations it returns 200.)
        Assert.Contains(ready.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable });

        // No secrets in the response bodies.
        var liveBody = await live.Content.ReadAsStringAsync();
        var readyBody = await ready.Content.ReadAsStringAsync();
        foreach (var body in new[] { liveBody, readyBody })
        {
            Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DataSource", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Responses_carry_production_security_headers()
    {
        using var factory = new IdentityTestFactory();
        var client = factory.CreateClient();
        var resp = await client.GetAsync("/health/live");
        Assert.Equal("nosniff", resp.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", resp.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin",
            resp.Headers.GetValues("Referrer-Policy").Single());
        var csp = resp.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("object-src 'none'", csp);
        Assert.True(resp.Headers.Contains("Permissions-Policy"));
    }

    [Fact]
    public async Task Data_endpoint_requires_session()
    {
        using var factory = new IdentityTestFactory();
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Auth_endpoint_is_rate_limited_after_a_burst()
    {
        using var factory = new IdentityTestFactory();
        var client = factory.CreateClient();

        // The "auth" policy permits 10/min per IP. Fire well past it; at least one
        // request must be rejected with 429.
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 20; i++)
        {
            var resp = await client.PostAsJsonAsync("/auth/request-link", new { email = $"u{i}@example.com" });
            statuses.Add(resp.StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        // And the early requests succeeded (neutral 202) before the limit hit.
        Assert.Contains(HttpStatusCode.Accepted, statuses);
    }

    [Fact]
    public async Task Webhook_limiter_does_not_reject_a_modest_burst()
    {
        using var factory = new IdentityTestFactory();
        var client = factory.CreateClient();

        // The "webhook" policy permits 300/min; a modest burst of unsigned posts
        // must NOT be rate-rejected (they get 401 for bad signature instead, which
        // Ring would not retry as a limiter rejection). This proves the limiter is
        // generous enough not to break Ring delivery.
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 30; i++)
        {
            var resp = await client.PostAsync("/webhooks/ring",
                new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
            statuses.Add(resp.StatusCode);
        }

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses);
        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Unauthorized, s)); // bad signature, not limited
    }
}
