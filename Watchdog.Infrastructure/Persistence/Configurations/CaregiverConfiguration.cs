using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class CaregiverInviteConfiguration : IEntityTypeConfiguration<CaregiverInvite>
{
    private readonly bool _isNpgsql;
    public CaregiverInviteConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<CaregiverInvite> builder)
    {
        builder.ToTable("caregiver_invites");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasColumnName("id");
        builder.Property(i => i.HouseholdId).HasColumnName("household_id").IsRequired();
        builder.Property(i => i.Email).HasColumnName("email").IsRequired().HasMaxLength(320);
        builder.Property(i => i.CodeHash).HasColumnName("code_hash").IsRequired().HasMaxLength(64);
        builder.Property(i => i.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(i => i.CreatedByEmail).HasColumnName("created_by_email").IsRequired().HasMaxLength(320);
        builder.Property(i => i.CanViewAlerts).HasColumnName("can_view_alerts").IsRequired();
        builder.Property(i => i.CanViewHealth).HasColumnName("can_view_health").IsRequired();
        builder.Property(i => i.CanViewVault).HasColumnName("can_view_vault").IsRequired();
        builder.Property(i => i.CanReceiveAlerts).HasColumnName("can_receive_alerts").IsRequired();
        builder.Property(i => i.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(i => i.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(i => i.AcceptedAt).HasColumnName("accepted_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(i => i.AcceptedUserId).HasColumnName("accepted_user_id");
        builder.Property(i => i.RevokedAt).HasColumnName("revoked_at").AsUtcTimestamp(_isNpgsql);
        builder.Ignore(i => i.Permissions);
        builder.HasIndex(i => i.CodeHash).IsUnique().HasDatabaseName("ux_caregiver_invites_code_hash");
        builder.HasIndex(i => i.HouseholdId).HasDatabaseName("ix_caregiver_invites_household");
    }
}

internal sealed class CaregiverAuditConfiguration : IEntityTypeConfiguration<CaregiverAudit>
{
    private readonly bool _isNpgsql;
    public CaregiverAuditConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<CaregiverAudit> builder)
    {
        builder.ToTable("caregiver_audits");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.HouseholdId).HasColumnName("household_id").IsRequired();
        builder.Property(a => a.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(a => a.ActorEmail).HasColumnName("actor_email").IsRequired().HasMaxLength(320);
        builder.Property(a => a.Action).HasColumnName("action").IsRequired().HasMaxLength(64);
        builder.Property(a => a.TargetEmail).HasColumnName("target_email").IsRequired().HasMaxLength(320);
        builder.Property(a => a.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.HasIndex(a => a.HouseholdId).HasDatabaseName("ix_caregiver_audits_household");
    }
}
