using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Abstractions;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Infrastructure;

/// <summary>DI wiring for Watchdog infrastructure services.</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the clock and the <see cref="WatchdogDbContext"/> using Npgsql,
    /// parsing <paramref name="databaseUrl"/> (a DATABASE_URL value) into an Npgsql
    /// connection string. Provider selection stays injectable: tests call
    /// <see cref="AddWatchdogCore"/> and configure a different provider.
    /// </summary>
    public static IServiceCollection AddWatchdogInfrastructure(this IServiceCollection services, string databaseUrl)
    {
        var connectionString = DatabaseUrl.ToNpgsqlConnectionString(databaseUrl);
        services.AddWatchdogCore();
        services.AddDbContext<WatchdogDbContext>(options => options.UseNpgsql(connectionString));
        return services;
    }

    /// <summary>
    /// Registers provider-agnostic services (the clock). The caller registers the
    /// DbContext with whichever provider it needs (Npgsql in production, SQLite in tests).
    /// </summary>
    public static IServiceCollection AddWatchdogCore(this IServiceCollection services)
    {
        services.AddSingleton<IClock, SystemClock>();
        return services;
    }
}
