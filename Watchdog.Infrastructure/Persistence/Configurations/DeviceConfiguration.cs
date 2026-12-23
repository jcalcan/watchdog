using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    private readonly bool _isNpgsql;

    public DeviceConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<Device> builder)
    {
        builder.ToTable("devices");

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id");
        builder.Property(d => d.HouseholdId).HasColumnName("household_id");
        builder.Property(d => d.RingDeviceId).HasColumnName("ring_device_id").IsRequired();
        builder.Property(d => d.Name).HasColumnName("name").IsRequired();
        builder.Property(d => d.Kind).HasColumnName("kind");
        builder.Property(d => d.PowerType).HasColumnName("power_type").HasConversion<string>();
        builder.Property(d => d.ManualPowerType).HasColumnName("manual_power_type").HasConversion<string>();
        builder.Ignore(d => d.EffectivePowerType);
        builder.Property(d => d.LastSeenAt).HasColumnName("last_seen_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(d => d.LastOnlineState).HasColumnName("last_online_state");
        builder.Property(d => d.RemovedAt).HasColumnName("removed_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(d => d.Household)
            .WithMany(h => h.Devices)
            .HasForeignKey(d => d.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);

        // Idempotent discovery: a device is unique within a household by its Ring id.
        builder.HasIndex(d => new { d.HouseholdId, d.RingDeviceId })
            .IsUnique()
            .HasDatabaseName("ux_devices_household_id_ring_device_id");
    }
}
