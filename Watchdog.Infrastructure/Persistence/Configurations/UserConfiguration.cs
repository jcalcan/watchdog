using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    private readonly bool _isNpgsql;
    public UserConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id).HasColumnName("id");
        builder.Property(u => u.Email).HasColumnName("email").IsRequired();
        builder.Property(u => u.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(u => u.LastSignInAt).HasColumnName("last_sign_in_at").AsUtcTimestamp(_isNpgsql);

        builder.HasIndex(u => u.Email).IsUnique().HasDatabaseName("ux_users_email");
    }
}

internal sealed class HouseholdMemberConfiguration : IEntityTypeConfiguration<HouseholdMember>
{
    private readonly bool _isNpgsql;
    public HouseholdMemberConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<HouseholdMember> builder)
    {
        builder.ToTable("household_members");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id");
        builder.Property(m => m.HouseholdId).HasColumnName("household_id").IsRequired();
        builder.Property(m => m.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(m => m.Role).HasColumnName("role").HasConversion<int>().IsRequired();
        builder.Property(m => m.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.CanViewAlerts).HasColumnName("can_view_alerts").IsRequired().HasDefaultValue(true);
        builder.Property(m => m.CanViewHealth).HasColumnName("can_view_health").IsRequired().HasDefaultValue(true);
        builder.Property(m => m.CanViewVault).HasColumnName("can_view_vault").IsRequired().HasDefaultValue(false);
        builder.Property(m => m.CanReceiveAlerts).HasColumnName("can_receive_alerts").IsRequired().HasDefaultValue(false);
        builder.Property(m => m.RevokedAt).HasColumnName("revoked_at").AsUtcTimestamp(_isNpgsql);
        builder.Ignore(m => m.IsActive);
        builder.Ignore(m => m.Permissions);

        builder.HasOne(m => m.Household).WithMany().HasForeignKey(m => m.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(m => m.User).WithMany(u => u.Memberships).HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);

        // A user has at most one membership per household.
        builder.HasIndex(m => new { m.HouseholdId, m.UserId }).IsUnique()
            .HasDatabaseName("ux_household_members_household_user");
    }
}

internal sealed class MagicLinkTokenConfiguration : IEntityTypeConfiguration<MagicLinkToken>
{
    private readonly bool _isNpgsql;
    public MagicLinkTokenConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<MagicLinkToken> builder)
    {
        builder.ToTable("magic_link_tokens");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("id");
        builder.Property(t => t.Email).HasColumnName("email").IsRequired();
        builder.Property(t => t.TokenHash).HasColumnName("token_hash").IsRequired();
        builder.Property(t => t.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(t => t.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(t => t.ConsumedAt).HasColumnName("consumed_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(t => t.ReturnPath).HasColumnName("return_path").HasMaxLength(512);
        builder.Property(t => t.CodeHash).HasColumnName("code_hash");
        builder.Property(t => t.CodeAttempts).HasColumnName("code_attempts").IsRequired().HasDefaultValue(0);
        builder.Property(t => t.BetaInviteId).HasColumnName("beta_invite_id");
        builder.Property(t => t.CaregiverInviteId).HasColumnName("caregiver_invite_id");

        builder.HasIndex(t => t.TokenHash).IsUnique().HasDatabaseName("ux_magic_link_tokens_token_hash");
        builder.HasIndex(t => t.Email).HasDatabaseName("ix_magic_link_tokens_email");
    }
}

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    private readonly bool _isNpgsql;
    public UserSessionConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("user_sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id");
        builder.Property(s => s.TokenHash).HasColumnName("token_hash").IsRequired();
        builder.Property(s => s.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(s => s.HouseholdId).HasColumnName("household_id").IsRequired();
        builder.Property(s => s.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.RevokedAt).HasColumnName("revoked_at").AsUtcTimestamp(_isNpgsql);
        builder.Ignore(s => s.User);

        builder.HasIndex(s => s.TokenHash).IsUnique().HasDatabaseName("ux_user_sessions_token_hash");
    }
}
