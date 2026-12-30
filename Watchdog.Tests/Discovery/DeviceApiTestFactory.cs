using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Ring;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Discovery;

/// <summary>
/// Spins up the REAL API host for the device/discovery endpoints on an in-memory
/// SQLite database, with a deterministic clock, a capturing email sender (for the
/// magic-link sign-in), and a controllable <see cref="FakeRingApiClient"/> so a
/// test decides exactly which Ring devices discovery returns.
///
/// The HMAC signing key is fixed so a test can compute a valid Account Link nonce
/// that matches an unclaimed link seeded for <see cref="FakeRingApiClient.AccountId"/>.
/// </summary>
public sealed class DeviceApiTestFactory : WebApplicationFactory<Program>
{
    private const string TestTokenKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    /// <summary>The HMAC key wired as RING_HMAC_SIGNATURE_KEY; nonces are computed with it.</summary>
    public const string HmacKey = "test-webhook-secret-value";

    private readonly SqliteConnection _connection;
    // Start at real now, not a fixed past date: session/CSRF cookies carry
    // Expires = clock + 14 days, and HttpClient's cookie container drops
    // cookies already expired in real time, which made every authenticated
    // request 401 once real time passed the fixed date + session lifetime.
    public FakeClock Clock { get; } = new(DateTimeOffset.UtcNow);
    public CapturingEmailSender Email { get; } = new();
    public FakeRingApiClient Ring { get; }

    public DeviceApiTestFactory()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        Ring = new FakeRingApiClient(Clock);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("DATABASE_URL", "postgres://unused/replaced-by-sqlite");
        builder.UseSetting("TOKEN_ENCRYPTION_KEY", TestTokenKey);
        builder.UseSetting("RING_HMAC_SIGNATURE_KEY", HmacKey);
        builder.UseSetting("HealthPolling:Enabled", "false");
        builder.UseSetting("Webhook:RunOutboxProcessor", "false");
        builder.UseSetting("Notifications:RunDispatcher", "false");
        builder.UseSetting("Vault:RunMediaFetcher", "false");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll(typeof(DbContextOptions<WatchdogDbContext>));
            services.RemoveAll<WatchdogDbContext>();
            services.AddDbContext<WatchdogDbContext>(options => options.UseSqlite(_connection));

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Email);

            // Controllable Ring client so tests own the discovered device set.
            services.RemoveAll<IRingApiClient>();
            services.AddSingleton<IRingApiClient>(Ring);

            using var scope = services.BuildServiceProvider().CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WatchdogDbContext>();
            db.Database.EnsureCreated();
        });
    }

    public HttpClient NewClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    public async Task<T> WithDbAsync<T>(Func<WatchdogDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WatchdogDbContext>();
        return await action(db);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
        }
    }
}
