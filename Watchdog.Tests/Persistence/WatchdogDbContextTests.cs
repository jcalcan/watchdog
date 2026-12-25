using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Tests.Persistence;

namespace Watchdog.Tests;

public class WatchdogDbContextTests
{
    [Fact]
    public void Model_round_trips_household_device_and_health_sample()
    {
        var (connection, context) = SqliteDbContextFactory.Create();
        using var _ = connection;
        using var db = context;

        var household = new Household
        {
            Id = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            HouseholdId = household.Id,
            RingDeviceId = "ring-device-1",
            Name = "Front Door",
            Kind = "doorbell",
            PowerType = PowerType.Battery,
            LastOnlineState = true,
            LastSeenAt = DateTimeOffset.UtcNow,
        };
        var sample = new HealthSample
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            SampledAt = DateTimeOffset.UtcNow,
            OnlineState = true,
            BatteryPercent = 87,
            Source = HealthSampleSource.Poll,
        };

        db.Households.Add(household);
        db.Devices.Add(device);
        db.HealthSamples.Add(sample);
        db.SaveChanges();

        // New context on the same connection to prove it persisted, not cached.
        using var readDb = NewContext(connection);
        var loaded = readDb.Devices
            .Include(d => d.HealthSamples)
            .Single(d => d.Id == device.Id);

        Assert.Equal("Front Door", loaded.Name);
        Assert.Equal(PowerType.Battery, loaded.PowerType);
        Assert.Equal(household.Id, loaded.HouseholdId);
        var persistedSample = Assert.Single(loaded.HealthSamples);
        Assert.Equal(87, persistedSample.BatteryPercent);
        Assert.Equal(HealthSampleSource.Poll, persistedSample.Source);
    }

    [Fact]
    public void WebhookEvent_unique_provider_event_id_is_enforced()
    {
        var (connection, context) = SqliteDbContextFactory.Create();
        using var _ = connection;
        using var db = context;

        const string sharedId = "provider-event-42";

        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = sharedId,
            EventType = "motion_detected",
            ReceivedAt = DateTimeOffset.UtcNow,
        });
        db.SaveChanges();

        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = sharedId,
            EventType = "motion_detected",
            ReceivedAt = DateTimeOffset.UtcNow,
        });

        // SQLite enforces the UNIQUE index, so the duplicate insert must throw.
        // This is the substrate the FEAT-004 idempotency test relies on.
        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    private static Watchdog.Infrastructure.Persistence.WatchdogDbContext NewContext(
        Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<Watchdog.Infrastructure.Persistence.WatchdogDbContext>()
            .UseSqlite(connection)
            .Options;
        return new Watchdog.Infrastructure.Persistence.WatchdogDbContext(options);
    }
}
