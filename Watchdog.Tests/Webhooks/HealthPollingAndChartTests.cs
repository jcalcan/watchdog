using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Discovery;
using Watchdog.Core.Domain;
using Watchdog.Core.Health;
using Watchdog.Core.Linking;

namespace Watchdog.Tests.Webhooks;

/// <summary>
/// Proves the Health Guardian exit behavior: a poll cycle writes health_samples
/// and GET /api/devices/{id}/health returns them in sampled_at order so the
/// dashboard can chart stored data. Runs ONE deterministic poll cycle directly
/// (no 6-hour wait) via <see cref="HealthPollingService.RunPollCycleAsync"/>.
///
/// The data endpoints require a session, so each test signs in a user/household
/// and links + discovers + polls against THAT household.
/// </summary>
public class HealthPollingAndChartTests
{
    [Fact]
    public async Task Poll_cycle_writes_samples_and_health_endpoint_returns_them_in_order()
    {
        using var factory = new WebhookTestFactory();
        var (client, householdId) = await factory.SignInNewHouseholdAsync("health1@example.com");

        await LinkAndDiscoverAsync(factory, householdId);

        var firstCount = await RunPollCycleAsync(factory);
        factory.Clock.Advance(TimeSpan.FromHours(6));
        var secondCount = await RunPollCycleAsync(factory);

        Assert.True(firstCount > 0, "first poll cycle should write samples");
        Assert.Equal(firstCount, secondCount);

        var deviceId = await factory.WithDbAsync(db =>
            db.Devices.Where(d => d.HouseholdId == householdId)
                .OrderBy(d => d.Name)
                .Select(d => d.Id)
                .FirstAsync());

        var samples = await client.GetFromJsonAsync<List<HealthSampleView>>($"/api/devices/{deviceId}/health");
        Assert.NotNull(samples);
        Assert.True(samples!.Count >= 2, "device should have at least two samples from two poll cycles");

        for (var i = 1; i < samples.Count; i++)
        {
            Assert.True(samples[i].SampledAt >= samples[i - 1].SampledAt, "samples must be sorted by sampled_at");
        }

        Assert.All(samples, s => Assert.Equal("Poll", s.Source));
    }

    [Fact]
    public async Task Device_list_endpoint_returns_household_devices()
    {
        using var factory = new WebhookTestFactory();
        var (client, householdId) = await factory.SignInNewHouseholdAsync("health2@example.com");
        await LinkAndDiscoverAsync(factory, householdId);
        await RunPollCycleAsync(factory);

        var devices = await client.GetFromJsonAsync<List<DeviceView>>("/api/devices");

        Assert.NotNull(devices);
        Assert.NotEmpty(devices!);
    }

    [Fact]
    public async Task Health_endpoint_for_unknown_device_returns_404()
    {
        using var factory = new WebhookTestFactory();
        var (client, _) = await factory.SignInNewHouseholdAsync("health3@example.com");

        var response = await client.GetAsync($"/api/devices/{Guid.NewGuid()}/health");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task LinkAndDiscoverAsync(WebhookTestFactory factory, Guid householdId)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var linking = sp.GetRequiredService<AccountLinkingService>();
        var discovery = sp.GetRequiredService<DeviceDiscoveryService>();
        var begin = await linking.BeginLinkAsync(householdId);
        await linking.CompleteLinkAsync("auth-code", begin.State);
        await discovery.DiscoverAsync(householdId);
    }

    private static async Task<int> RunPollCycleAsync(WebhookTestFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var poller = scope.ServiceProvider.GetRequiredService<HealthPollingService>();
        return await poller.RunPollCycleAsync();
    }
}
