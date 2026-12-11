using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class RingLinkStateConfiguration : IEntityTypeConfiguration<RingLinkState>
{
    private readonly bool _isNpgsql;

    public RingLinkStateConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<RingLinkState> builder)
    {
        builder.ToTable("ring_link_states");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id");
        builder.Property(s => s.HouseholdId).HasColumnName("household_id");
        builder.Property(s => s.State).HasColumnName("state").IsRequired();
        builder.Property(s => s.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.ConsumedAt).HasColumnName("consumed_at").AsUtcTimestamp(_isNpgsql);

        // State values must be unique so a callback maps to exactly one issued request.
        builder.HasIndex(s => s.State).IsUnique().HasDatabaseName("ux_ring_link_states_state");
    }
}
