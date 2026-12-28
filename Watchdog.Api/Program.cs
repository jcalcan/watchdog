using Watchdog.Core.Linking;
using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Webhooks;
using Watchdog.Infrastructure;
using Watchdog.Infrastructure.Health;
using Watchdog.Infrastructure.Ring;

var builder = WebApplication.CreateBuilder(args);

// Controllers (thin) + problem-details errors without stack traces.
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Rate limiting (S2). Two named policies, both keyed by client IP:
//   - "auth":    strict, protects sign-in / magic-link / linking from abuse.
//   - "webhook": generous. On exceed it returns 429, which Ring treats as a
//                retryable failure, so legitimate Ring retries are NOT broken;
//                it only caps a flood. Rejected requests get 429 (not 503).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("auth", httpContext =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

    options.AddPolicy("webhook", httpContext =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                // Generous: Ring can burst webhooks + retries. Cap only a flood.
                PermitLimit = 300,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

    static string ClientIp(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
});

// Configuration/env helper: prefer an explicit config key, fall back to env var.
string? Config(string key) =>
    builder.Configuration[key] ?? Environment.GetEnvironmentVariable(key);

// EF Core (Npgsql). The connection comes from DATABASE_URL (a connection URI,
// parsed into an Npgsql connection string). Provider selection lives in
// AddWatchdogInfrastructure so tests can swap in SQLite.
var databaseUrl = Config("DATABASE_URL");
if (!string.IsNullOrWhiteSpace(databaseUrl))
{
    builder.Services.AddWatchdogInfrastructure(databaseUrl);

    // Token encryption keys, versioned for rotation. The active key encrypts new
    // tokens; prior keys (TOKEN_ENCRYPTION_KEY_<id>) are retained to DECRYPT
    // ciphertext written under their id. Fail fast (no value printed) if absent
    // or malformed.
    //   TOKEN_ENCRYPTION_KEY           -> the active key
    //   TOKEN_ENCRYPTION_KEY_ACTIVE_ID -> active key id (default 1)
    //   TOKEN_ENCRYPTION_KEY_<id>      -> a prior key kept for decrypt (id != active)
    var activeKeyId = 1;
    if (int.TryParse(Config("TOKEN_ENCRYPTION_KEY_ACTIVE_ID"), out var parsedActiveId))
    {
        activeKeyId = parsedActiveId;
    }
    var tokenKeys = new Dictionary<int, string>();
    var activeKey = Config("TOKEN_ENCRYPTION_KEY");
    if (string.IsNullOrWhiteSpace(activeKey))
    {
        throw new InvalidOperationException(
            "TOKEN_ENCRYPTION_KEY is not set. A 32-byte Base64 (or 64-hex) key is required.");
    }
    tokenKeys[activeKeyId] = activeKey;
    // Prior keys: scan TOKEN_ENCRYPTION_KEY_<n> for any integer n (skip the
    // ACTIVE_ID marker and the active id itself).
    foreach (var kv in builder.Configuration.AsEnumerable())
    {
        const string prefix = "TOKEN_ENCRYPTION_KEY_";
        if (kv.Key.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(kv.Key[prefix.Length..], out var priorId)
            && priorId != activeKeyId
            && !string.IsNullOrWhiteSpace(kv.Value))
        {
            tokenKeys[priorId] = kv.Value!;
        }
    }
    builder.Services.AddTokenProtection(tokenKeys, activeKeyId);

    // Ring adapter: MOCK by default (local/dev). Set Ring:UseLive=true (and provide
    // the base URLs + credentials) to wire the real client. Production MUST NOT run
    // the mock: startup fails if the mock would be used outside Development.
    var useLiveRing = string.Equals(Config("Ring:UseLive"), "true", StringComparison.OrdinalIgnoreCase);
    if (!useLiveRing && !builder.Environment.IsDevelopment())
    {
        throw new InvalidOperationException(
            "The mock Ring client must not be used outside Development. Set Ring:UseLive=true " +
            "and configure RING_API_BASE_URL / RING_AUTH_BASE_URL / RING_CLIENT_ID / RING_CLIENT_SECRET.");
    }

    // Fail closed at STARTUP (not lazily on first call) when live Ring is on
    // outside Development and any required Ring var is missing. The message names
    // the missing variables only — never their values.
    if (useLiveRing && !builder.Environment.IsDevelopment())
    {
        var requiredRingVars = new[]
        {
            "RING_API_BASE_URL", "RING_AUTH_BASE_URL", "RING_CLIENT_ID",
            "RING_CLIENT_SECRET", "RING_HMAC_SIGNATURE_KEY",
        };
        var missing = requiredRingVars.Where(v => string.IsNullOrWhiteSpace(Config(v))).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                "Ring live mode is on but required configuration is missing: " +
                string.Join(", ", missing) + ". Set these (values via the host secret store).");
        }
    }

    builder.Services.AddRingClient(useLiveRing, new RingApiOptions
    {
        BaseUrl = Config("RING_API_BASE_URL"),
        AuthBaseUrl = Config("RING_AUTH_BASE_URL"),
        ClientId = Config("RING_CLIENT_ID"),
        ClientSecret = Config("RING_CLIENT_SECRET"),
        // Required by Ring's WAF on every request (error_handling.md). Optional in
        // config: the client falls back to safe defaults if unset.
        UserAgent = Config("RING_USER_AGENT"),
        HardwareId = Config("RING_HARDWARE_ID"),
    });

    // OAuth linking options from env/config (base URL + client id + app base URL).
    builder.Services.Configure<RingOAuthOptions>(o =>
    {
        o.AuthorizationBaseUrl = Config("RING_AUTH_BASE_URL");
        o.ClientId = Config("RING_CLIENT_ID");
        o.AppBaseUrl = Config("APP_BASE_URL");
        // Same HMAC key as webhook verification; nonce uses URL-safe Base64.
        o.HmacSigningKey = Config("RING_HMAC_SIGNATURE_KEY");
    });

    // Identity (email magic link). Email sender: log-only in Development; a real
    // provider must be registered outside Development or startup fails.
    // Beta invites: invite-only gate, admin allowlist, and invite cap all
    // come from env (BETA_*), never committed values. Default off, cap 9
    // (Ring staging allows 10 test users and the owner uses one slot).
    builder.Services.AddBeta(new Watchdog.Core.Beta.BetaOptions
    {
        InviteOnly = string.Equals(Config("BETA_INVITE_ONLY"), "true", StringComparison.OrdinalIgnoreCase),
        AdminEmails = Config("BETA_ADMIN_EMAILS"),
        MaxInvites = int.TryParse(Config("BETA_MAX_INVITES"), out var betaMax) ? betaMax : 9,
        InviteLifetimeDays = int.TryParse(Config("BETA_INVITE_LIFETIME_DAYS"), out var betaDays) ? betaDays : 14,
    });
    builder.Services.AddCaregivers();
    builder.Services.AddIdentity(
        builder.Environment.IsDevelopment(),
        new Watchdog.Infrastructure.Accounts.EmailProviderConfig
        {
            Provider = Config("EMAIL_PROVIDER"),
            AwsRegion = Config("AWS_REGION"),
            FromAddress = Config("EMAIL_FROM_ADDRESS"),
            FromName = Config("EMAIL_FROM_NAME"),
            AwsAccessKeyId = Config("AWS_ACCESS_KEY_ID"),
            AwsSecretAccessKey = Config("AWS_SECRET_ACCESS_KEY"),
        });
    builder.Services.AddScoped<Watchdog.Api.Auth.CurrentSession>();

    builder.Services.AddLinkingAndDiscovery();

    // Webhook verification + processing. The HMAC secret comes from
    // RING_HMAC_SIGNATURE_KEY (env). The signature header (X-Signature), algorithm
    // (HMAC-SHA256), and encoding (hex) are confirmed against Ring docs and bound
    // from the Webhook config section (see WebhookOptions); config lets them be
    // overridden without a code change.
    builder.Services.Configure<WebhookOptions>(o =>
    {
        builder.Configuration.GetSection(WebhookOptions.SectionName).Bind(o);
        o.Secret = Config("RING_HMAC_SIGNATURE_KEY");
    });
    // The outbox background processor runs by default; tests disable the timer
    // (Webhook:RunOutboxProcessor=false) and drain the outbox deterministically.
    var runOutbox = !string.Equals(Config("Webhook:RunOutboxProcessor"), "false", StringComparison.OrdinalIgnoreCase);
    builder.Services.AddWebhookProcessing(runOutbox);

    // Incident Vault media: snapshot/clip capture in the background, stored
    // in PostgreSQL bytea by default, or private S3-compatible object
    // storage (AWS S3 / Cloudflare R2) when VAULT_STORAGE_PROVIDER=s3.
    // Config names are documented in .env.example and
    // docs/production/vault-object-storage.md.
    bool ConfigBool(string key, bool fallback) =>
        bool.TryParse(Config(key), out var value) ? value : fallback;
    long ConfigLong(string key, long fallback) =>
        long.TryParse(Config(key), out var value) ? value : fallback;
    int ConfigInt(string key, int fallback) =>
        int.TryParse(Config(key), out var value) ? value : fallback;
    var runMediaFetcher = !string.Equals(
        Config("Vault:RunMediaFetcher"), "false", StringComparison.OrdinalIgnoreCase);
    builder.Services.AddIncidentMedia(new Watchdog.Core.Vault.IncidentMediaOptions
    {
        Enabled = ConfigBool("VAULT_MEDIA_ENABLED", true),
        ClipDurationSeconds = ConfigInt("VAULT_CLIP_DURATION_SECONDS", 30),
        MaxSnapshotBytes = ConfigLong("VAULT_MAX_SNAPSHOT_BYTES", 5 * 1024 * 1024),
        MaxClipBytes = ConfigLong("VAULT_MAX_CLIP_BYTES", 50 * 1024 * 1024),
        RetentionDays = ConfigInt("VAULT_MEDIA_RETENTION_DAYS", 90),
    }, runMediaFetcher, new Watchdog.Core.Vault.VaultObjectStorageOptions
    {
        Provider = Config("VAULT_STORAGE_PROVIDER"),
        Bucket = Config("VAULT_S3_BUCKET"),
        Endpoint = Config("VAULT_S3_ENDPOINT"),
        Region = Config("VAULT_S3_REGION"),
        AccessKeyId = Config("VAULT_S3_ACCESS_KEY_ID"),
        SecretAccessKey = Config("VAULT_S3_SECRET_ACCESS_KEY"),
        Prefix = Config("VAULT_S3_PREFIX"),
        ForcePathStyle = ConfigBool("VAULT_S3_FORCE_PATH_STYLE", false),
    });

    // Dashboard read model consumed by the React client.
    builder.Services.AddDashboardQueries();

    // Account data export + self-service deletion (Settings danger zone).
    builder.Services.AddAccountData();

    // Verified Alerts notifications: one summary email per incident group after a
    // 60s collection window. The background dispatcher can be disabled in tests
    // (Notifications:RunDispatcher=false) and driven deterministically.
    var runDispatcher = !string.Equals(
        Config("Notifications:RunDispatcher"), "false", StringComparison.OrdinalIgnoreCase);
    builder.Services.AddNotifications(Config("APP_BASE_URL"), runDispatcher,
        new Watchdog.Infrastructure.Notifications.VapidOptions
        {
            PublicKey = Config("VAPID_PUBLIC_KEY"),
            PrivateKey = Config("VAPID_PRIVATE_KEY"),
            Subject = Config("VAPID_SUBJECT"),
        });

    // Health Guardian poller: configurable interval (HealthPolling:IntervalHours,
    // default 6h). Because there is no battery webhook, battery/status is polled.
    builder.Services.Configure<HealthPollingOptions>(
        builder.Configuration.GetSection(HealthPollingOptions.SectionName));
    builder.Services.AddHealthPolling();
}
else
{
    // No database configured (e.g. design time or minimal local run): register the
    // provider-agnostic services so the app still composes. The Ring linking stack
    // depends on the DbContext, so it is wired only when persistence exists.
    builder.Services.AddWatchdogCore();
}

// Forwarded headers: Render terminates TLS at its proxy, so honor
// X-Forwarded-Proto/For to see the real scheme/IP (needed for Secure cookies and
// per-IP rate limiting). Configured before anything that reads scheme/IP.
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders =
        Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto
        | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor;
    // Render's proxy is not in a fixed known-network list; clear the restrictions
    // so the single forwarded hop is honored behind the platform proxy.
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

// Apply EF migrations on startup ONLY when explicitly enabled, with a clear log
// line and a hard failure exit if it fails (so a bad deploy does not serve on a
// stale schema). Off by default: staging runs it once, verified, before enabling.
if (!string.IsNullOrWhiteSpace(databaseUrl)
    && string.Equals(Config("WATCHDOG_APPLY_MIGRATIONS"), "true", StringComparison.OrdinalIgnoreCase))
{
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var db = scope.ServiceProvider
            .GetRequiredService<Watchdog.Infrastructure.Persistence.WatchdogDbContext>();
        logger.LogInformation("WATCHDOG_APPLY_MIGRATIONS=true: applying EF migrations…");
        db.Database.Migrate();
        logger.LogInformation("EF migrations applied successfully.");
    }
    catch (Exception ex)
    {
        logger.LogCritical(ex, "EF migration on startup FAILED; exiting.");
        Environment.Exit(1);
    }
}

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();
Watchdog.Api.SecurityHeaders.UseWatchdogSecurityHeaders(app, app.Environment.IsDevelopment());

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();
app.UseRateLimiter();

// Serve the built React client (wwwroot) and fall back to index.html for SPA
// routes, so the API and client ship as one Render web service. The cache
// policy keeps the app shell (index.html, sw.js, manifest) revalidating on
// every load so an installed PWA picks up deploys immediately, while hashed
// /assets output is immutable. Without it, iOS heuristically caches
// index.html and keeps loading the previous JS bundle after a deploy.
var staticFileOptions = Watchdog.Api.StaticFiles.StaticFileCachePolicy.CreateOptions();
app.UseDefaultFiles();
app.UseStaticFiles(staticFileOptions);

// Resolve the session cookie into CurrentSession before controllers run.
// Only active when persistence (and thus identity) is wired.
if (!string.IsNullOrWhiteSpace(databaseUrl))
{
    app.UseMiddleware<Watchdog.Api.Auth.SessionMiddleware>();
}

app.MapControllers();

// SPA fallback: any non-API, non-health route serves the React index.html so
// client-side routing works. API/health paths are handled above. Same cache
// policy as UseStaticFiles, so fallback routes serving the shell also get
// Cache-Control: no-cache.
// "{*path:nonfile}" is the default fallback pattern, spelled out because
// the StaticFileOptions overload requires an explicit pattern.
app.MapFallbackToFile("{*path:nonfile}", "index.html", staticFileOptions);

app.Run();

// Exposed so WebApplicationFactory-based integration tests can reference the entry point.
public partial class Program { }
