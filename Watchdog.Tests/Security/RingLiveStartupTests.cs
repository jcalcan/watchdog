using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace Watchdog.Tests.Security;

/// <summary>
/// Production startup must fail closed when Ring live mode is on and a required
/// Ring variable is missing. The exception message names the missing variables
/// only — never their values.
/// </summary>
public class RingLiveStartupTests
{
    private sealed class ProductionLiveRingFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            // A DATABASE_URL is needed to reach the Ring wiring branch; its value
            // is only parsed lazily, so a placeholder is fine for a startup check.
            builder.UseSetting("DATABASE_URL", "postgres://unused/startup-check");
            builder.UseSetting("TOKEN_ENCRYPTION_KEY", "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=");
            builder.UseSetting("Ring:UseLive", "true");
            // Deliberately provide NONE of the RING_* vars -> startup must throw.
        }
    }

    [Fact]
    public void Live_ring_without_required_vars_fails_closed_naming_vars_only()
    {
        using var factory = new ProductionLiveRingFactory();

        // Building the host (first client access) triggers composition and the guard.
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        // Find the InvalidOperationException in the chain.
        var message = Flatten(ex);
        Assert.Contains("Ring live mode is on", message);
        // Names the missing variables...
        Assert.Contains("RING_API_BASE_URL", message);
        Assert.Contains("RING_AUTH_BASE_URL", message);
        Assert.Contains("RING_CLIENT_ID", message);
        Assert.Contains("RING_CLIENT_SECRET", message);
        Assert.Contains("RING_HMAC_SIGNATURE_KEY", message);
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            parts.Add(e.Message);
        }
        return string.Join(" | ", parts);
    }
}
