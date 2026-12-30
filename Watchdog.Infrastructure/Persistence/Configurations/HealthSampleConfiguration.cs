using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class HealthSampleConfiguration : IEntityTypeConfiguration<HealthSample>
{
    private readonly bool _isNpgsql;

    public HealthSampleConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<HealthSample> builder)
    {
        builder.ToTable("health_samples");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id");
        builder.Property(s => s.DeviceId).HasColumnName("device_id");
        builder.Property(s => s.SampledAt).HasColumnName("sampled_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.OnlineState).HasColumnName("online_state");
        builder.Property(s => s.BatteryPercent).HasColumnName("battery_percent");
        builder.Property(s => s.SignalStrength).HasColumnName("signal_strength");
        builder.Property(s => s.EventTimeUtc).HasColumnName("event_time_utc").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.Source).HasColumnName("source").HasConversion<string>();

        builder.HasOne(s => s.Device)
            .WithMany(d => d.HealthSamples)
            .HasForeignKey(s => s.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);

        // Charting health history per device over time.
        builder.HasIndex(s => new { s.DeviceId, s.SampledAt })
            .HasDatabaseName("ix_health_samples_device_id_sampled_at");
    }
}
