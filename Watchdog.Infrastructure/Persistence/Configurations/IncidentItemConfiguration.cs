using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class IncidentItemConfiguration : IEntityTypeConfiguration<IncidentItem>
{
    private readonly bool _isNpgsql;

    public IncidentItemConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<IncidentItem> builder)
    {
        builder.ToTable("incident_items");

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasColumnName("id");
        builder.Property(i => i.PacketId).HasColumnName("packet_id");
        builder.Property(i => i.DeviceId).HasColumnName("device_id");
        builder.Property(i => i.MediaKind).HasColumnName("media_kind").HasConversion<string>();
        builder.Property(i => i.RingMediaRef).HasColumnName("ring_media_ref").IsRequired();
        builder.Property(i => i.CapturedAt).HasColumnName("captured_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(i => i.Packet)
            .WithMany(p => p.Items)
            .HasForeignKey(i => i.PacketId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(i => i.Device)
            .WithMany()
            .HasForeignKey(i => i.DeviceId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(i => i.PacketId).HasDatabaseName("ix_incident_items_packet_id");
    }
}
