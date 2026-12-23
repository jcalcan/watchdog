using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class BetaInviteConfiguration : IEntityTypeConfiguration<BetaInvite>
{
    private readonly bool _isNpgsql;
    public BetaInviteConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<BetaInvite> builder)
    {
        builder.ToTable("beta_invites");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasColumnName("id");
        builder.Property(i => i.Email).HasColumnName("email").IsRequired().HasMaxLength(320);
        builder.Property(i => i.CodeHash).HasColumnName("code_hash").IsRequired().HasMaxLength(64);
        builder.Property(i => i.CreatedByEmail).HasColumnName("created_by_email").IsRequired().HasMaxLength(320);
        builder.Property(i => i.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(i => i.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(i => i.RedeemedAt).HasColumnName("redeemed_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(i => i.RedeemedUserId).HasColumnName("redeemed_user_id");
        builder.Property(i => i.RedeemedHouseholdId).HasColumnName("redeemed_household_id");
        builder.Property(i => i.RevokedAt).HasColumnName("revoked_at").AsUtcTimestamp(_isNpgsql);
        builder.HasIndex(i => i.CodeHash).IsUnique()
            .HasDatabaseName("ux_beta_invites_code_hash");
        builder.HasIndex(i => i.Email).HasDatabaseName("ix_beta_invites_email");
    }
}

internal sealed class BetaFeedbackConfiguration : IEntityTypeConfiguration<BetaFeedback>
{
    private readonly bool _isNpgsql;
    public BetaFeedbackConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<BetaFeedback> builder)
    {
        builder.ToTable("beta_feedback");
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).HasColumnName("id");
        builder.Property(f => f.HouseholdId).HasColumnName("household_id").IsRequired();
        builder.Property(f => f.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(f => f.Rating).HasColumnName("rating").IsRequired();
        builder.Property(f => f.Category).HasColumnName("category").IsRequired().HasMaxLength(32);
        builder.Property(f => f.Message).HasColumnName("message").IsRequired().HasMaxLength(2000);
        builder.Property(f => f.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.HasIndex(f => f.HouseholdId).HasDatabaseName("ix_beta_feedback_household");
    }
}
