using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Beta;
using Watchdog.Core.Caregivers;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Discovery;
using Watchdog.Core.Health;
using Watchdog.Core.Linking;
using Watchdog.Core.Notifications;
using Watchdog.Core.Ring;
using Watchdog.Core.Security;
using Watchdog.Core.Webhooks;
using Watchdog.Core.Vault;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Watchdog.Infrastructure.Accounts;
using Watchdog.Infrastructure.Health;
using Watchdog.Infrastructure.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Infrastructure.Ring;
using Watchdog.Infrastructure.Security;
using Watchdog.Infrastructure.Webhooks;
using Watchdog.Infrastructure.Vault;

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
    /// Registers the token protector with versioned keys for rotation. Encryption
    /// uses <paramref name="activeKeyId"/>; every key in <paramref name="keysById"/>
    /// is retained for DECRYPTING ciphertext written under its id. Throws (without
    /// printing any key value) if the map is empty, the active id is absent, or a
    /// key is malformed.
    /// </summary>
    public static IServiceCollection AddTokenProtection(
        this IServiceCollection services, IReadOnlyDictionary<int, string> keysById, int activeKeyId)
    {
        var protector = AesTokenProtector.FromConfiguredKeys(keysById, activeKeyId);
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
            // Redirects are handled manually in RingApiClient so Authorization
            // is never forwarded to a pre-signed media download host.
            services.AddHttpClient<IRingApiClient, RingApiClient>()
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                });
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

    /// <summary>
    /// Registers Vault media storage/fetching. The hosted fetcher can be
    /// disabled in tests and driven via IncidentMediaFetchService.RunOnceAsync.
    /// </summary>
    public static IServiceCollection AddIncidentMedia(
        this IServiceCollection services, IncidentMediaOptions options,
        bool runFetcher = true, VaultObjectStorageOptions? storage = null)
    {
        storage ??= new VaultObjectStorageOptions();
        storage.Validate();
        services.AddSingleton(options.Normalized());
        services.AddSingleton(storage);
        if (storage.IsS3)
        {
            services.AddSingleton<IVaultMediaObjectStore>(
                _ => new S3VaultMediaObjectStore(storage));
        }
        else
        {
            services.AddSingleton<IVaultMediaObjectStore, DisabledVaultMediaObjectStore>();
        }
        services.AddScoped<IIncidentMediaStore, EfIncidentMediaStore>();
        services.AddScoped<IncidentMediaFetchService>();
        if (runFetcher)
        {
            services.AddHostedService<IncidentMediaHostedService>();
        }
        return services;
    }

    /// <summary>Registers the dashboard read model (household-scoped queries).</summary>
    public static IServiceCollection AddDashboardQueries(this IServiceCollection services)
    {
        services.AddScoped<IDashboardQueries, EfDashboardQueries>();
        return services;
    }

    /// <summary>Registers the beta invite + feedback system.</summary>
    public static IServiceCollection AddBeta(
        this IServiceCollection services, BetaOptions options)
    {
        services.AddSingleton(options.Normalized());
        services.AddScoped<IBetaStore, EfBetaStore>();
        services.AddScoped<BetaService>();
        return services;
    }

    /// <summary>Registers caregiver sharing (owner invites, view-only access).</summary>
    public static IServiceCollection AddCaregivers(this IServiceCollection services)
    {
        services.AddScoped<ICaregiverStore, EfCaregiverStore>();
        services.AddScoped<CaregiverService>();
        return services;
    }

    /// <summary>Registers account data export + self-service deletion.</summary>
    public static IServiceCollection AddAccountData(this IServiceCollection services)
    {
        services.AddScoped<IAccountDataService, EfAccountDataService>();
        return services;
    }

    /// <summary>
    /// Registers notification preferences + the per-incident email dispatcher: the
    /// store (scoped), the Core dispatcher (scoped, uses the scoped store/email),
    /// and the BackgroundService that drives it. <paramref name="dashboardUrl"/>
    /// is embedded in the email (from APP_BASE_URL). Set
    /// <paramref name="runDispatcher"/> false in tests to drive RunOnceAsync directly.
    /// </summary>
    public static IServiceCollection AddNotifications(
        this IServiceCollection services, string? dashboardUrl, bool runDispatcher = true,
        VapidOptions? vapid = null)
    {
        services.AddScoped<INotificationStore, EfNotificationStore>();
        services.AddSingleton(new NotificationDispatcherOptions { DashboardUrl = dashboardUrl });
        // Web Push: unconfigured VAPID degrades gracefully (email still works).
        services.AddSingleton(vapid ?? new VapidOptions());
        services.AddSingleton<IPushSender, WebPushSender>();
        services.AddScoped<PushDeliveryDispatcher>();
        services.AddScoped<IncidentNotificationDispatcher>();
        services.AddScoped<HealthTransitionDetector>();
        services.AddScoped<HealthNotificationDispatcher>();
        if (runDispatcher)
        {
            services.AddHostedService<IncidentNotificationHostedService>();
            services.AddHostedService<HealthNotificationHostedService>();
            services.AddHostedService<PushDeliveryHostedService>();
        }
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
    public static IServiceCollection AddIdentity(
        this IServiceCollection services, bool isDevelopment, EmailProviderConfig? email = null)
    {
        services.AddScoped<IIdentityStore, EfIdentityStore>();
        services.AddScoped<IdentityService>();

        if (services.Any(d => d.ServiceType == typeof(IEmailSender)))
        {
            // A sender was already registered (e.g. a test fake). Leave it.
            return services;
        }

        var provider = email?.Provider?.Trim().ToLowerInvariant();

        if (string.Equals(provider, "ses", StringComparison.Ordinal))
        {
            // SES selected: config must be complete or we fail closed (no partial
            // setup silently dropping sign-in mail). No values are printed.
            var options = new SesEmailOptions
            {
                FromAddress = email!.FromAddress,
                FromName = email.FromName,
            };
            options.Validate();
            if (string.IsNullOrWhiteSpace(email.AwsRegion))
            {
                throw new InvalidOperationException(
                    "AWS_REGION is required when EMAIL_PROVIDER=ses.");
            }

            if (string.IsNullOrWhiteSpace(email.AwsAccessKeyId) ||
                string.IsNullOrWhiteSpace(email.AwsSecretAccessKey))
            {
                throw new InvalidOperationException(
                    "AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY are required when EMAIL_PROVIDER=ses.");
            }

            services.AddSingleton(options);
            // Explicit credentials: Render has no EC2 instance metadata service,
            // so relying on the SDK default chain can fall through to IMDS.
            services.AddSingleton<IAmazonSimpleEmailServiceV2>(
                _ => new AmazonSimpleEmailServiceV2Client(
                    new BasicAWSCredentials(email.AwsAccessKeyId, email.AwsSecretAccessKey),
                    Amazon.RegionEndpoint.GetBySystemName(email.AwsRegion)));
            services.AddSingleton<IEmailSender, SesEmailSender>();
            return services;
        }

        if (!string.IsNullOrWhiteSpace(provider))
        {
            // A provider name was given but it is not one we implement -> fail closed.
            throw new InvalidOperationException(
                $"EMAIL_PROVIDER '{provider}' is not supported. Supported: ses.");
        }

        // No provider configured.
        if (isDevelopment)
        {
            services.AddSingleton<IEmailSender, LogEmailSender>();
            return services;
        }

        throw new InvalidOperationException(
            "No email provider is configured (EMAIL_PROVIDER). A real provider must be set " +
            "outside Development so magic-link sign-in emails are delivered. The log-only dev " +
            "sender is never used in production.");
    }
}
