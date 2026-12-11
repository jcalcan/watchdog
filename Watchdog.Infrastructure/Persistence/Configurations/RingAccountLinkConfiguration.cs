using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class RingAccountLinkConfiguration : IEntityTypeConfiguration<RingAccountLink>
{
    private readonly bool _isNpgsql;

    public RingAccountLinkConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<RingAccountLink> builder)
    {
        builder.ToTable("ring_account_links");

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).HasColumnName("id");
        builder.Property(l => l.HouseholdId).HasColumnName("household_id");
        builder.Property(l => l.RingAccountId).HasColumnName("ring_account_id").IsRequired();
        builder.Property(l => l.EncryptedAccessToken).HasColumnName("encrypted_access_token").IsRequired();
        builder.Property(l => l.EncryptedRefreshToken).HasColumnName("encrypted_refresh_token").IsRequired();
        builder.Property(l => l.TokenExpiresAt).HasColumnName("token_expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(l => l.Scopes).HasColumnName("scopes");
        builder.Property(l => l.LinkedAt).HasColumnName("linked_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(l => l.UnlinkedAt).HasColumnName("unlinked_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(l => l.NeedsRelink).HasColumnName("needs_relink");

        builder.HasOne(l => l.Household)
            .WithMany(h => h.RingAccountLinks)
            .HasForeignKey(l => l.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(l => l.HouseholdId).HasDatabaseName("ix_ring_account_links_household_id");
    }
}
