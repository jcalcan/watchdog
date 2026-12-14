using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Discovery;
using Watchdog.Core.Health;
using Watchdog.Core.Linking;
using Watchdog.Core.Ring;
using Watchdog.Core.Security;
using Watchdog.Core.Webhooks;
using Watchdog.Infrastructure.Accounts;
using Watchdog.Infrastructure.Health;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Infrastructure.Ring;
using Watchdog.Infrastructure.Security;
using Watchdog.Infrastructure.Webhooks;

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

    /// <summary>
    /// Registers the token protector keyed from TOKEN_ENCRYPTION_KEY. Fails fast
    /// (throws) when the key is missing or the wrong size, so the app never runs
    /// with a weak or implicit key. There is no hardcoded fallback.
    /// </summary>
    public static IServiceCollection AddTokenProtection(this IServiceCollection services, string? tokenEncryptionKey)
    {
        // Validate up front so startup fails clearly if the key is absent.
        var protector = AesTokenProtector.FromConfiguredKey(tokenEncryptionKey);
        services.AddSingleton<ITokenProtector>(protector);
        return services;
    }

    /// <summary>
    /// Registers the Ring adapter. The MOCK is used by default; set
    /// <paramref name="useLiveRing"/> true (e.g. from a Ring:UseLive config flag)
    /// to wire the real <see cref="RingApiClient"/> once official Ring docs exist.
    /// </summary>
    public static IServiceCollection AddRingClient(
        this IServiceCollection services, bool useLiveRing, RingApiOptions ringApiOptions)
    {
        if (useLiveRing)
        {
            services.AddSingleton(ringApiOptions);
            services.AddHttpClient<IRingApiClient, RingApiClient>();
        }
        else
        {
            services.AddSingleton<IRingApiClient, MockRingApiClient>();
        }
        return services;
    }

    /// <summary>
    /// Registers the account-linking and device-discovery services plus their EF
    /// Core stores. Scoped because they use the scoped DbContext.
    /// </summary>
    public static IServiceCollection AddLinkingAndDiscovery(this IServiceCollection services)
    {
        services.AddScoped<IAccountLinkStore, EfAccountLinkStore>();
        services.AddScoped<IDeviceStore, EfDeviceStore>();
        services.AddScoped<AccountLinkingService>();
        services.AddScoped<DeviceDiscoveryService>();
        return services;
    }

    /// <summary>
    /// Registers webhook verification + processing. The signature verifier and
    /// processing service are stateless over a scoped store (EF Core DbContext).
    /// </summary>
    public static IServiceCollection AddWebhookProcessing(this IServiceCollection services, bool runOutboxProcessor = true)
    {
        services.AddSingleton<WebhookSignatureVerifier>();
        services.AddScoped<IWebhookStore, EfWebhookStore>();
        services.AddScoped<WebhookProcessingService>();
        services.AddScoped<WebhookOutboxProcessor>();
        if (runOutboxProcessor)
        {
            services.AddHostedService<WebhookOutboxHostedService>();
        }
        return services;
    }

    /// <summary>
    /// Registers the Health Guardian poller: the Core poll logic (scoped, uses the
    /// DbContext) and the BackgroundService that drives it on an interval.
    /// </summary>
    public static IServiceCollection AddHealthPolling(this IServiceCollection services)
    {
        services.AddScoped<IHealthPollingStore, EfHealthPollingStore>();
        services.AddScoped<HealthPollingService>();
        services.AddHostedService<HealthPollingHostedService>();
        return services;
    }

    /// <summary>Registers the dashboard read model (household-scoped queries).</summary>
    public static IServiceCollection AddDashboardQueries(this IServiceCollection services)
    {
        services.AddScoped<IDashboardQueries, EfDashboardQueries>();
        return services;
    }

    /// <summary>
    /// Registers the magic-link identity system: the store, the service, and an
    /// email sender. When <paramref name="isDevelopment"/> is true (and no real
    /// sender was already registered) the log-only dev sender is used. In a
    /// non-development environment the caller MUST register a real
    /// <see cref="IEmailSender"/> before calling this; otherwise startup fails
    /// here so a misconfigured deploy never silently drops sign-in emails.
    /// </summary>
    public static IServiceCollection AddIdentity(this IServiceCollection services, bool isDevelopment)
    {
        services.AddScoped<IIdentityStore, EfIdentityStore>();
        services.AddScoped<IdentityService>();

        var emailAlreadyRegistered = services.Any(d => d.ServiceType == typeof(IEmailSender));
        if (!emailAlreadyRegistered)
        {
            if (isDevelopment)
            {
                services.AddSingleton<IEmailSender, LogEmailSender>();
            }
            else
            {
                throw new InvalidOperationException(
                    "No IEmailSender is configured. A real email provider must be registered " +
                    "outside Development so magic-link sign-in emails are actually delivered. " +
                    "The log-only dev sender is never used in production.");
            }
        }
        return services;
    }
}
