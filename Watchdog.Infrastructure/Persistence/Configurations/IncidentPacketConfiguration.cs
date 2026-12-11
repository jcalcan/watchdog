using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class IncidentPacketConfiguration : IEntityTypeConfiguration<IncidentPacket>
{
    private readonly bool _isNpgsql;

    public IncidentPacketConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<IncidentPacket> builder)
    {
        builder.ToTable("incident_packets");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id");
        builder.Property(p => p.HouseholdId).HasColumnName("household_id");
        builder.Property(p => p.Title).HasColumnName("title").IsRequired();
        builder.Property(p => p.CreatedBy).HasColumnName("created_by").IsRequired();
        builder.Property(p => p.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(p => p.ExportedAt).HasColumnName("exported_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(p => p.Household)
            .WithMany()
            .HasForeignKey(p => p.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(p => p.HouseholdId).HasDatabaseName("ix_incident_packets_household_id");
    }
}
