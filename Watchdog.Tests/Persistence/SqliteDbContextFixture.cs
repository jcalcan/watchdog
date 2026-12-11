using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Tests.Persistence;

/// <summary>
/// Builds a <see cref="WatchdogDbContext"/> on EF Core SQLite using a shared
/// in-memory connection. SQLite (unlike EF Core InMemory) enforces UNIQUE
/// indexes, so it genuinely exercises the webhook dedupe guarantee.
/// </summary>
internal static class SqliteDbContextFactory
{
    /// <summary>
    /// Opens a new in-memory SQLite connection and creates the schema. The caller
    /// owns the returned connection and context and must dispose both; the
    /// database lives only while the connection is open.
    /// </summary>
    public static (SqliteConnection Connection, WatchdogDbContext Context) Create()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<WatchdogDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new WatchdogDbContext(options);
        context.Database.EnsureCreated();
        return (connection, context);
    }
}
