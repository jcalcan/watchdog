using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class AccountDeletionCodeConfiguration
    : IEntityTypeConfiguration<AccountDeletionCode>
{
    private readonly bool _isNpgsql;
    public AccountDeletionCodeConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<AccountDeletionCode> builder)
    {
        builder.ToTable("account_deletion_codes");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id");
        builder.Property(c => c.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(c => c.HouseholdId).HasColumnName("household_id").IsRequired();
        builder.Property(c => c.CodeHash).HasColumnName("code_hash").IsRequired();
        builder.Property(c => c.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(c => c.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(c => c.Attempts).HasColumnName("attempts").IsRequired().HasDefaultValue(0);
        builder.Property(c => c.ConsumedAt).HasColumnName("consumed_at").AsUtcTimestamp(_isNpgsql);

        builder.HasIndex(c => new { c.UserId, c.CreatedAt })
            .HasDatabaseName("ix_account_deletion_codes_user_created");
    }
}

internal sealed class AccountDeletionAuditConfiguration
    : IEntityTypeConfiguration<AccountDeletionAudit>
{
    private readonly bool _isNpgsql;
    public AccountDeletionAuditConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<AccountDeletionAudit> builder)
    {
        builder.ToTable("account_deletion_audits");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.DeletedAt).HasColumnName("deleted_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(a => a.DeviceCount).HasColumnName("device_count").IsRequired();
        builder.Property(a => a.AlertCount).HasColumnName("alert_count").IsRequired();
        builder.Property(a => a.MediaCount).HasColumnName("media_count").IsRequired();
    }
}
