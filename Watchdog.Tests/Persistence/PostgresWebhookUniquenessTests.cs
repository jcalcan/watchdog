using Microsoft.EntityFrameworkCore;
using Npgsql;
using Watchdog.Core.Domain;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Tests.Persistence;

/// <summary>
/// PostgreSQL-backed coverage for the <c>provider_event_id</c> uniqueness that
/// underpins webhook idempotency. The existing SQLite test proves the UNIQUE
/// index is enforced in general; this one proves it on the REAL provider
/// (Npgsql), where a duplicate insert surfaces as a <see cref="PostgresException"/>
/// with SQLState <c>23505</c>. W2's "duplicate delivery returns 200" logic must
/// catch that specific provider error, so it is worth exercising against Postgres.
///
/// Runs only when <c>WATCHDOG_TEST_DATABASE_URL</c> points at a reachable
/// Postgres (local dev: the Homebrew <c>watchdog</c> database). When the variable
/// is unset the test returns early (a no-op pass), so the suite stays green on
/// machines without a database and in CI until a Postgres service is wired. No
/// schema changes are required — it uses the schema already created by the
/// applied migrations.
/// </summary>
public sealed class PostgresWebhookUniquenessTests
{
    private static string? TestDatabaseUrl =>
        Environment.GetEnvironmentVariable("WATCHDOG_TEST_DATABASE_URL");

    [Fact]
    public void Duplicate_provider_event_id_raises_postgres_unique_violation()
    {
        var url = TestDatabaseUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            // No Postgres configured for the test run: nothing to exercise here.
            // Set WATCHDOG_TEST_DATABASE_URL to the local watchdog DB to run it.
            return;
        }

        var connectionString = DatabaseUrl.ToNpgsqlConnectionString(url);
        var options = new DbContextOptionsBuilder<WatchdogDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        using var db = new WatchdogDbContext(options);

        // Unique per run so repeated local runs never collide with each other.
        var sharedId = "pg-uniqueness-" + Guid.NewGuid().ToString("N");

        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = sharedId,
            EventType = "motion_detected",
            ReceivedAt = DateTimeOffset.UtcNow,
        });
        db.SaveChanges();

        try
        {
            db.WebhookEvents.Add(new WebhookEvent
            {
                Id = Guid.NewGuid(),
                ProviderEventId = sharedId,
                EventType = "motion_detected",
                ReceivedAt = DateTimeOffset.UtcNow,
            });

            var ex = Assert.Throws<DbUpdateException>(() => db.SaveChanges());
            var pg = Assert.IsType<PostgresException>(ex.InnerException);
            // 23505 = unique_violation. This is the error W2 must treat as "duplicate -> 200".
            Assert.Equal("23505", pg.SqlState);
        }
        finally
        {
            // Clean up only the row this test created; never touch other data.
            db.ChangeTracker.Clear();
            var planted = db.WebhookEvents.SingleOrDefault(e => e.ProviderEventId == sharedId);
            if (planted is not null)
            {
                db.WebhookEvents.Remove(planted);
                db.SaveChanges();
            }
        }
    }
}
