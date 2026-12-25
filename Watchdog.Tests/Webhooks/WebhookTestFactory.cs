using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Ring;
using Watchdog.Infrastructure.Health;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Infrastructure.Ring;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Webhooks;

/// <summary>
/// Spins up the REAL API host (so HMAC verification and the unique-constraint
/// catch run for real) but swaps the production Npgsql DbContext for a shared
/// in-memory SQLite connection. SQLite enforces UNIQUE indexes and throws on
/// violation, so the idempotency test is not vacuous.
///
/// A deterministic <see cref="FakeClock"/> replaces the system clock so time is
/// controllable from the test.
/// </summary>
public sealed class WebhookTestFactory : WebApplicationFactory<Program>
{
    // 32-byte key (Base64) used only in tests; production reads TOKEN_ENCRYPTION_KEY.
    private const string TestTokenKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    public const string WebhookSecret = "test-webhook-secret-value";
    // Ring's documented header (notifications.md). Matches the WebhookOptions default.
    public const string SignatureHeader = "X-Signature";

    private readonly SqliteConnection _connection;
    public FakeClock Clock { get; } = new(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));

    /// <summary>Captures all log lines so tests can assert safe diagnostic categories.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    public WebhookTestFactory()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Provide the config the production wiring requires so services register.
        // DATABASE_URL just has to be non-empty; the DbContext is replaced below.
        builder.UseSetting("DATABASE_URL", "postgres://unused/replaced-by-sqlite");
        builder.UseSetting("TOKEN_ENCRYPTION_KEY", TestTokenKey);
        builder.UseSetting("RING_HMAC_SIGNATURE_KEY", WebhookSecret);
        builder.UseSetting("Webhook:SignatureHeader", SignatureHeader);
        // Do not run the background poller timer during tests.
        builder.UseSetting("HealthPolling:Enabled", "false");
        // Do not run the background outbox timer; tests drain it deterministically
        // via DrainOutboxAsync so side-effect timing is controlled.
        builder.UseSetting("Webhook:RunOutboxProcessor", "false");
        builder.UseSetting("Notifications:RunDispatcher", "false");
        builder.UseSetting("Vault:RunMediaFetcher", "false");

        builder.ConfigureTestServices(services =>
        {
            // Replace the Npgsql-registered DbContext with SQLite on a shared
            // connection so every request sees the same in-memory database.
            services.RemoveAll(typeof(DbContextOptions<WatchdogDbContext>));
            services.RemoveAll<WatchdogDbContext>();
            services.AddDbContext<WatchdogDbContext>(options => options.UseSqlite(_connection));

            // Deterministic clock.
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            // Mock Ring client keyed to the deterministic clock (health is stable).
            services.RemoveAll<IRingApiClient>();
            services.AddSingleton<IRingApiClient>(new MockRingApiClient(Clock));

            // Capture logs so tests can assert safe webhook diagnostic categories.
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(Logs);

            // Create the schema once.
            using var scope = services.BuildServiceProvider().CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WatchdogDbContext>();
            db.Database.EnsureCreated();
        });
    }

    /// <summary>Runs an action inside a DI scope with the shared DbContext.</summary>
    public async Task<T> WithDbAsync<T>(Func<WatchdogDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WatchdogDbContext>();
        return await action(db);
    }

    /// <summary>Adds a second device to an EXISTING household (for cross-device tests).</summary>
    public async Task<Guid> SeedDeviceAsync(Guid householdId, string ringDeviceId, string name)
    {
        return await WithDbAsync(async db =>
        {
            var id = Guid.NewGuid();
            db.Devices.Add(new Watchdog.Core.Domain.Device
            {
                Id = id,
                HouseholdId = householdId,
                RingDeviceId = ringDeviceId,
                Name = name,
                PowerType = Watchdog.Core.Domain.PowerType.LinePowered,
            });
            await db.SaveChangesAsync();
            return id;
        });
    }

    /// <summary>
    /// Deterministically drains the webhook outbox (the background timer is off in
    /// tests), applying pending side effects exactly as the hosted service would.
    /// Returns the number of outbox rows processed.
    /// </summary>
    public async Task<int> DrainOutboxAsync()
    {
        using var scope = Services.CreateScope();
        var processor = scope.ServiceProvider
            .GetRequiredService<Watchdog.Core.Webhooks.WebhookOutboxProcessor>();
        return await processor.RunOnceAsync();
    }

    /// <summary>
    /// Creates a signed-in session directly (bypassing the email round-trip) for a
    /// fresh user+household, returns an authenticated client and the household id.
    /// Lets endpoint tests exercise [RequireSession]-protected routes.
    /// </summary>
    /// <summary>
    /// Seeds a household with an active Ring account link (so webhook
    /// <c>account_id</c> resolves to it) and optionally a device. Returns the ids
    /// so a test can build payloads that attribute correctly.
    /// </summary>
    public async Task<(Guid HouseholdId, Guid? DeviceId)> SeedLinkedHouseholdAsync(
        string ringAccountId, string? ringDeviceId = null, string deviceName = "Front Door")
    {
        using var scope0 = Services.CreateScope();
        var protector = scope0.ServiceProvider.GetRequiredService<Watchdog.Core.Security.ITokenProtector>();
        var encAccess = protector.Protect("seed-access-token");
        var encRefresh = protector.Protect("seed-refresh-token");

        return await WithDbAsync(async db =>
        {
            var householdId = Guid.NewGuid();
            db.Households.Add(new Watchdog.Core.Domain.Household
            {
                Id = householdId,
                CreatedAt = Clock.UtcNow,
            });
            db.RingAccountLinks.Add(new Watchdog.Core.Domain.RingAccountLink
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                RingAccountId = ringAccountId,
                ClaimStatus = Watchdog.Core.Domain.ClaimStatus.Claimed,
                EncryptedAccessToken = encAccess,
                EncryptedRefreshToken = encRefresh,
                TokenExpiresAt = Clock.UtcNow.AddHours(1),
                LinkedAt = Clock.UtcNow,
            });

            Guid? deviceId = null;
            if (ringDeviceId is not null)
            {
                deviceId = Guid.NewGuid();
                db.Devices.Add(new Watchdog.Core.Domain.Device
                {
                    Id = deviceId.Value,
                    HouseholdId = householdId,
                    RingDeviceId = ringDeviceId,
                    Name = deviceName,
                    PowerType = Watchdog.Core.Domain.PowerType.Battery,
                });
            }

            await db.SaveChangesAsync();
            return (householdId, deviceId);
        });
    }

    public async Task<(HttpClient Client, Guid HouseholdId)> SignInNewHouseholdAsync(string email)
    {
        Guid householdId;
        string rawSession;
        using (var scope = Services.CreateScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<Watchdog.Core.Accounts.IdentityService>();
            var store = scope.ServiceProvider.GetRequiredService<Watchdog.Core.Accounts.IIdentityStore>();
            var (user, household) = await store.CreateUserWithHouseholdAsync(
                Watchdog.Core.Accounts.IdentityService.Normalize(email), Clock.UtcNow);
            householdId = household.Id;
            (rawSession, _) = await identity.CreateSessionAsync(user.Id, household.Id, Clock.UtcNow);
        }

        var client = CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"wd_session={rawSession}");
        return (client, householdId);
    }

    /// <summary>
    /// Adds an active (claimed) Ring link with encrypted tokens to an EXISTING
    /// household, so discovery/polling can run for it.
    /// </summary>
    public async Task LinkExistingHouseholdAsync(Guid householdId, string ringAccountId)
    {
        using var scope = Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<Watchdog.Core.Security.ITokenProtector>();
        var encAccess = protector.Protect("seed-access-token");
        var encRefresh = protector.Protect("seed-refresh-token");
        await WithDbAsync<object?>(async db =>
        {
            db.RingAccountLinks.Add(new Watchdog.Core.Domain.RingAccountLink
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                RingAccountId = ringAccountId,
                ClaimStatus = Watchdog.Core.Domain.ClaimStatus.Claimed,
                EncryptedAccessToken = encAccess,
                EncryptedRefreshToken = encRefresh,
                TokenExpiresAt = Clock.UtcNow.AddHours(1),
                LinkedAt = Clock.UtcNow,
            });
            await db.SaveChangesAsync();
            return null;
        });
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
