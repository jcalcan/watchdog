using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// Spins up the REAL API host for the identity flow on a shared in-memory SQLite
/// database, with a deterministic clock and a capturing email sender so a test
/// can extract the magic-link token. The host runs in Development so the dev
/// email sender path exists, but we override it with the capturing sender.
/// </summary>
public sealed class IdentityTestFactory : WebApplicationFactory<Program>
{
    private const string TestTokenKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    private readonly SqliteConnection _connection;
    // Start at real now, not a fixed past date: session/CSRF cookies carry
    // Expires = clock + 14 days, and HttpClient's cookie container drops
    // cookies already expired in real time, which made every authenticated
    // request 401 once real time passed the fixed date + session lifetime.
    public FakeClock Clock { get; } = new(DateTimeOffset.UtcNow);
    public CapturingEmailSender Email { get; } = new();

    private readonly bool _betaInviteOnly;
    private readonly string? _betaAdminEmails;
    private readonly int _betaMaxInvites;

    public IdentityTestFactory(
        bool betaInviteOnly = false, string? betaAdminEmails = null, int betaMaxInvites = 9)
    {
        _betaInviteOnly = betaInviteOnly;
        _betaAdminEmails = betaAdminEmails;
        _betaMaxInvites = betaMaxInvites;
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // Resolve the API content root explicitly so the factory also works
        // when the test assembly runs outside the solution tree (in-process
        // harness), where WebApplicationFactory cannot find the solution.
        var contentRoot = FindApiContentRoot();
        if (contentRoot is not null)
        {
            builder.UseContentRoot(contentRoot);
        }
        builder.UseSetting("DATABASE_URL", "postgres://unused/replaced-by-sqlite");
        builder.UseSetting("TOKEN_ENCRYPTION_KEY", TestTokenKey);
        builder.UseSetting("RING_HMAC_SIGNATURE_KEY", "test-webhook-secret-value");
        builder.UseSetting("HealthPolling:Enabled", "false");
        builder.UseSetting("Webhook:RunOutboxProcessor", "false");
        builder.UseSetting("Notifications:RunDispatcher", "false");
        builder.UseSetting("Vault:RunMediaFetcher", "false");
        builder.UseSetting("BETA_INVITE_ONLY", _betaInviteOnly ? "true" : "false");
        if (_betaAdminEmails is not null)
        {
            builder.UseSetting("BETA_ADMIN_EMAILS", _betaAdminEmails);
        }
        builder.UseSetting("BETA_MAX_INVITES", _betaMaxInvites.ToString());

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll(typeof(DbContextOptions<WatchdogDbContext>));
            services.RemoveAll<WatchdogDbContext>();
            services.AddDbContext<WatchdogDbContext>(options => options.UseSqlite(_connection));

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            // Replace the dev log sender with a capturing one.
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Email);

            using var scope = services.BuildServiceProvider().CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WatchdogDbContext>();
            db.Database.EnsureCreated();
        });
    }

    private static string? FindApiContentRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var direct = Path.Combine(dir.FullName, "Watchdog.Api");
            if (Directory.Exists(direct)) return direct;
            var nested = Path.Combine(dir.FullName, "watchdog", "Watchdog.Api");
            if (Directory.Exists(nested)) return nested;
            dir = dir.Parent;
        }
        return null;
    }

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
