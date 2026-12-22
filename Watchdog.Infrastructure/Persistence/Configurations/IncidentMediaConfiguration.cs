using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class IncidentMediaConfiguration : IEntityTypeConfiguration<IncidentMedia>
{
    private readonly bool _isNpgsql;
    public IncidentMediaConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<IncidentMedia> builder)
    {
        builder.ToTable("incident_media");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id");
        builder.Property(m => m.HouseholdId).HasColumnName("household_id");
        builder.Property(m => m.GroupId).HasColumnName("group_id");
        builder.Property(m => m.AlertId).HasColumnName("alert_id");
        builder.Property(m => m.DeviceId).HasColumnName("device_id");
        builder.Property(m => m.Kind).HasColumnName("kind").HasConversion<int>();
        builder.Property(m => m.Status).HasColumnName("status").HasConversion<int>();
        builder.Property(m => m.UnavailableReason).HasColumnName("unavailable_reason").HasMaxLength(64);
        builder.Property(m => m.EventType).HasColumnName("event_type").HasMaxLength(64).IsRequired();
        builder.Property(m => m.SubType).HasColumnName("sub_type").HasMaxLength(64);
        builder.Property(m => m.EventAt).HasColumnName("event_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.RequestedStartAt).HasColumnName("requested_start_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.RequestedDurationMs).HasColumnName("requested_duration_ms");
        builder.Property(m => m.ContentType).HasColumnName("content_type").HasMaxLength(128);
        builder.Property(m => m.FileName).HasColumnName("file_name").HasMaxLength(256);
        builder.Property(m => m.SizeBytes).HasColumnName("size_bytes");
        builder.Property(m => m.Sha256).HasColumnName("sha256").HasMaxLength(64);
        // Default storage: PostgreSQL bytea (SQLite blob in tests). When
        // S3-compatible object storage is configured, Data stays null and
        // ObjectKey points at the private object instead.
        builder.Property(m => m.Data).HasColumnName("data");
        builder.Property(m => m.StorageBackend).HasColumnName("storage_backend")
            .HasMaxLength(32).IsRequired().HasDefaultValue("database");
        builder.Property(m => m.ObjectKey).HasColumnName("object_key").HasMaxLength(512);
        builder.Property(m => m.MediaTimestampAt).HasColumnName("media_timestamp_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.MediaDurationMs).HasColumnName("media_duration_ms");
        builder.Property(m => m.MediaOrigin).HasColumnName("media_origin").HasMaxLength(64);
        builder.Property(m => m.AttemptCount).HasColumnName("attempt_count");
        builder.Property(m => m.NextAttemptAt).HasColumnName("next_attempt_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.DeadlineAt).HasColumnName("deadline_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.UpdatedAt).HasColumnName("updated_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.FetchedAt).HasColumnName("fetched_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(m => m.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);

        builder.HasIndex(m => new { m.GroupId, m.DeviceId, m.Kind })
            .IsUnique().HasDatabaseName("ux_incident_media_group_device_kind");
        builder.HasIndex(m => new { m.HouseholdId, m.GroupId })
            .HasDatabaseName("ix_incident_media_household_group");
        builder.HasIndex(m => new { m.Status, m.NextAttemptAt })
            .HasDatabaseName("ix_incident_media_status_next_attempt");

        builder.HasOne(m => m.Household).WithMany().HasForeignKey(m => m.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(m => m.Alert).WithMany().HasForeignKey(m => m.AlertId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(m => m.Device).WithMany().HasForeignKey(m => m.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
