using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreference>
{
    private readonly bool _isNpgsql;
    public NotificationPreferenceConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<NotificationPreference> builder)
    {
        builder.ToTable("notification_preferences");
        builder.HasKey(p => p.HouseholdId);
        builder.Property(p => p.HouseholdId).HasColumnName("household_id");
        builder.Property(p => p.EmailAlertsEnabled).HasColumnName("email_alerts_enabled");
        builder.Property(p => p.QuietHoursStart).HasColumnName("quiet_hours_start");
        builder.Property(p => p.QuietHoursEnd).HasColumnName("quiet_hours_end");
        builder.Property(p => p.QuietHoursTimeZone).HasColumnName("quiet_hours_tz").HasMaxLength(64);
        builder.Property(p => p.MinEventTypesCsv).HasColumnName("min_event_types").HasMaxLength(512);
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(p => p.Household)
            .WithMany()
            .HasForeignKey(p => p.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DeviceMuteConfiguration : IEntityTypeConfiguration<DeviceMute>
{
    private readonly bool _isNpgsql;
    public DeviceMuteConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<DeviceMute> builder)
    {
        builder.ToTable("device_mutes");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id");
        builder.Property(m => m.HouseholdId).HasColumnName("household_id");
        builder.Property(m => m.DeviceId).HasColumnName("device_id");
        builder.Property(m => m.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);

        // One mute per (household, device).
        builder.HasIndex(m => new { m.HouseholdId, m.DeviceId })
            .IsUnique()
            .HasDatabaseName("ux_device_mutes_household_device");

        builder.HasOne(m => m.Household)
            .WithMany()
            .HasForeignKey(m => m.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(m => m.Device)
            .WithMany()
            .HasForeignKey(m => m.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class IncidentNotificationConfiguration : IEntityTypeConfiguration<IncidentNotification>
{
    private readonly bool _isNpgsql;
    public IncidentNotificationConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<IncidentNotification> builder)
    {
        builder.ToTable("incident_notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id");
        builder.Property(n => n.GroupId).HasColumnName("group_id");
        builder.Property(n => n.HouseholdId).HasColumnName("household_id");
        builder.Property(n => n.FirstEventAt).HasColumnName("first_event_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.Status).HasColumnName("status").HasConversion<int>();
        builder.Property(n => n.SuppressedReason).HasColumnName("suppressed_reason").HasMaxLength(64);
        builder.Property(n => n.SentAt).HasColumnName("sent_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.AttemptCount).HasColumnName("attempt_count");
        builder.Property(n => n.NextAttemptAt).HasColumnName("next_attempt_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);

        // Exactly one notification per incident group -> idempotent creation.
        builder.HasIndex(n => n.GroupId)
            .IsUnique()
            .HasDatabaseName("ux_incident_notifications_group_id");

        builder.HasIndex(n => new { n.Status, n.FirstEventAt })
            .HasDatabaseName("ix_incident_notifications_status_first_event");

        builder.HasOne(n => n.Household)
            .WithMany()
            .HasForeignKey(n => n.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
