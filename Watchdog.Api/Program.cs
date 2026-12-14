using Watchdog.Api.Configuration;
using Watchdog.Core.Linking;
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

    // Token encryption key (TOKEN_ENCRYPTION_KEY). Fail fast at startup if absent;
    // there is no hardcoded fallback.
    builder.Services.AddTokenProtection(Config("TOKEN_ENCRYPTION_KEY"));

    // Ring adapter: MOCK by default. Set Ring:UseLive=true (and provide the base
    // URL + credentials) to wire the real client once official Ring docs exist.
    var useLiveRing = string.Equals(Config("Ring:UseLive"), "true", StringComparison.OrdinalIgnoreCase);
    builder.Services.AddRingClient(useLiveRing, new RingApiOptions
    {
        BaseUrl = Config("RING_API_BASE_URL"),
        ClientId = Config("RING_CLIENT_ID"),
        ClientSecret = Config("RING_CLIENT_SECRET"),
    });

    // OAuth linking options from env/config (base URL + client id + app base URL).
    builder.Services.Configure<RingOAuthOptions>(o =>
    {
        o.AuthorizationBaseUrl = Config("RING_AUTH_BASE_URL");
        o.ClientId = Config("RING_CLIENT_ID");
        o.AppBaseUrl = Config("APP_BASE_URL");
    });

    // Identity (email magic link). Email sender: log-only in Development; a real
    // provider must be registered outside Development or startup fails.
    builder.Services.AddIdentity(builder.Environment.IsDevelopment());
    builder.Services.AddScoped<Watchdog.Api.Auth.CurrentSession>();

    // DEMO HOUSEHOLD: retired from normal request paths (Devices/RingAuth now use
    // the session). Still used by the webhook controller until W3 wires account
    // resolution. It is LOCAL-ONLY: startup fails if it is relied on in production.
    if (!builder.Environment.IsDevelopment()
        && string.Equals(Config("AllowDemoHousehold"), "true", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "AllowDemoHousehold must not be enabled outside Development.");
    }
    builder.Services.Configure<DemoHouseholdOptions>(builder.Configuration.GetSection("DemoHousehold"));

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

    // Dashboard read model consumed by the React client.
    builder.Services.AddDashboardQueries();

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

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();

// Resolve the session cookie into CurrentSession before controllers run.
// Only active when persistence (and thus identity) is wired.
if (!string.IsNullOrWhiteSpace(databaseUrl))
{
    app.UseMiddleware<Watchdog.Api.Auth.SessionMiddleware>();
}

app.MapControllers();

app.Run();

// Exposed so WebApplicationFactory-based integration tests can reference the entry point.
public partial class Program { }
