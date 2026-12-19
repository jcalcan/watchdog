using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> to create the context for
/// generating migrations against the Npgsql provider. No live database is
/// required: migration generation only needs the provider and model, so a
/// placeholder connection string is sufficient.
/// </summary>
public sealed class WatchdogDbContextFactory : IDesignTimeDbContextFactory<WatchdogDbContext>
{
    public WatchdogDbContext CreateDbContext(string[] args)
    {
        var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL");
        var connectionString = string.IsNullOrWhiteSpace(databaseUrl)
            ? "Host=localhost;Port=5432;Database=watchdog;Username=watchdog;Password=watchdog"
            : DatabaseUrl.ToNpgsqlConnectionString(databaseUrl);

        var options = new DbContextOptionsBuilder<WatchdogDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new WatchdogDbContext(options);
    }
}
