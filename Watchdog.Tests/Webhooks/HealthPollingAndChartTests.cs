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
/// </summary>
public class HealthPollingAndChartTests
{
    private static readonly Guid DemoHouseholdId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task Poll_cycle_writes_samples_and_health_endpoint_returns_them_in_order()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();

        // 1. Link the demo household and discover devices (mock Ring client).
        await LinkAndDiscoverAsync(factory);

        // 2. Run two poll cycles at different times so there is an ordering to verify.
        var firstCount = await RunPollCycleAsync(factory);
        factory.Clock.Advance(TimeSpan.FromHours(6));
        var secondCount = await RunPollCycleAsync(factory);

        Assert.True(firstCount > 0, "first poll cycle should write samples");
        Assert.Equal(firstCount, secondCount);

        // 3. Pick a device and read its health through the real API endpoint.
        var deviceId = await factory.WithDbAsync(db =>
            db.Devices.Where(d => d.HouseholdId == DemoHouseholdId)
                .OrderBy(d => d.Name)
                .Select(d => d.Id)
                .FirstAsync());

        var samples = await client.GetFromJsonAsync<List<HealthSampleView>>($"/api/devices/{deviceId}/health");
        Assert.NotNull(samples);
        Assert.True(samples!.Count >= 2, "device should have at least two samples from two poll cycles");

        // Samples are ordered by sampled_at ascending (charting requirement).
        for (var i = 1; i < samples.Count; i++)
        {
            Assert.True(samples[i].SampledAt >= samples[i - 1].SampledAt, "samples must be sorted by sampled_at");
        }

        // Every sample came from polling.
        Assert.All(samples, s => Assert.Equal("Poll", s.Source));
    }

    [Fact]
    public async Task Device_list_endpoint_returns_household_devices()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();
        await LinkAndDiscoverAsync(factory);
        await RunPollCycleAsync(factory);

        var devices = await client.GetFromJsonAsync<List<DeviceView>>("/api/devices");

        Assert.NotNull(devices);
        Assert.NotEmpty(devices!);
    }

    [Fact]
    public async Task Health_endpoint_for_unknown_device_returns_404()
    {
        using var factory = new WebhookTestFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/devices/{Guid.NewGuid()}/health");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task LinkAndDiscoverAsync(WebhookTestFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<Watchdog.Infrastructure.Persistence.WatchdogDbContext>();
        if (!await db.Households.AnyAsync(h => h.Id == DemoHouseholdId))
        {
            db.Households.Add(new Household { Id = DemoHouseholdId, CreatedAt = factory.Clock.UtcNow });
            await db.SaveChangesAsync();
        }

        var linking = sp.GetRequiredService<AccountLinkingService>();
        var discovery = sp.GetRequiredService<DeviceDiscoveryService>();
        var begin = await linking.BeginLinkAsync(DemoHouseholdId);
        await linking.CompleteLinkAsync("auth-code", begin.State);
        await discovery.DiscoverAsync(DemoHouseholdId);
    }

    private static async Task<int> RunPollCycleAsync(WebhookTestFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var poller = scope.ServiceProvider.GetRequiredService<HealthPollingService>();
        return await poller.RunPollCycleAsync();
    }
}
