using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Accounts;
using Watchdog.Infrastructure;
using Watchdog.Infrastructure.Accounts;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// AddIdentity email-provider wiring: dev falls back to the log sender; SES wires
/// the SES sender; production fails closed on missing/partial/unknown config.
/// No network — the SES client is constructed but never called.
/// </summary>
public class AddIdentityEmailWiringTests
{
    private static IServiceCollection BaseServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WatchdogDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        return services;
    }

    [Fact]
    public void Development_without_provider_uses_log_sender()
    {
        var services = BaseServices();
        services.AddIdentity(isDevelopment: true, email: new EmailProviderConfig());
        using var sp = services.BuildServiceProvider();
        Assert.IsType<LogEmailSender>(sp.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public void Production_without_provider_fails_closed()
    {
        var services = BaseServices();
        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddIdentity(isDevelopment: false, email: new EmailProviderConfig()));
        Assert.Contains("email provider", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ses_without_region_fails_closed()
    {
        var services = BaseServices();
        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddIdentity(isDevelopment: false, email: new EmailProviderConfig
            {
                Provider = "ses",
                FromAddress = "noreply@watchdog.example",
                // AwsRegion missing
            }));
        Assert.Contains("AWS_REGION", ex.Message);
    }

    [Fact]
    public void Ses_without_from_address_fails_closed()
    {
        var services = BaseServices();
        Assert.Throws<InvalidOperationException>(
            () => services.AddIdentity(isDevelopment: false, email: new EmailProviderConfig
            {
                Provider = "ses",
                AwsRegion = "us-east-1",
                // FromAddress missing
            }));
    }

    [Fact]
    public void Ses_without_aws_credentials_fails_closed()
    {
        var services = BaseServices();
        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddIdentity(isDevelopment: false, email: new EmailProviderConfig
            {
                Provider = "ses",
                AwsRegion = "us-east-1",
                FromAddress = "noreply@watchdog.example",
            }));
        Assert.Contains("AWS_ACCESS_KEY_ID", ex.Message);
    }

    [Fact]
    public void Unknown_provider_fails_closed()
    {
        var services = BaseServices();
        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddIdentity(isDevelopment: false, email: new EmailProviderConfig
            {
                Provider = "carrier-pigeon",
            }));
        Assert.Contains("not supported", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ses_with_full_config_registers_ses_sender()
    {
        var services = BaseServices();
        services.AddIdentity(isDevelopment: false, email: new EmailProviderConfig
        {
            Provider = "ses",
            AwsRegion = "us-east-1",
            FromAddress = "noreply@watchdog.example",
            FromName = "Watchdog",
        });
        using var sp = services.BuildServiceProvider();
        Assert.IsType<SesEmailSender>(sp.GetRequiredService<IEmailSender>());
    }
}
