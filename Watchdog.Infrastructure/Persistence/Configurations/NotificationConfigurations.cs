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
        builder.Property(p => p.PushAlertsEnabled).HasColumnName("push_alerts_enabled").HasDefaultValue(true);
        builder.Property(p => p.QuietHoursStart).HasColumnName("quiet_hours_start");
        builder.Property(p => p.QuietHoursEnd).HasColumnName("quiet_hours_end");
        builder.Property(p => p.QuietHoursTimeZone).HasColumnName("quiet_hours_tz").HasMaxLength(64);
        builder.Property(p => p.MinEventTypesCsv).HasColumnName("min_event_types").HasMaxLength(512);
        builder.Property(p => p.DeviceOfflineAlertsEnabled).HasColumnName("device_offline_alerts_enabled");
        builder.Property(p => p.LowBatteryThreshold).HasColumnName("low_battery_threshold");
        builder.Property(p => p.PoorSignalAlertsEnabled).HasColumnName("poor_signal_alerts_enabled");
        builder.Property(p => p.ReminderIntervalMinutes).HasColumnName("reminder_interval_minutes");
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

internal sealed class DeviceHealthConditionConfiguration : IEntityTypeConfiguration<DeviceHealthCondition>
{
    private readonly bool _isNpgsql;
    public DeviceHealthConditionConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<DeviceHealthCondition> builder)
    {
        builder.ToTable("device_health_conditions");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id");
        builder.Property(c => c.HouseholdId).HasColumnName("household_id");
        builder.Property(c => c.DeviceId).HasColumnName("device_id");
        builder.Property(c => c.Kind).HasColumnName("kind").HasConversion<int>();
        builder.Property(c => c.Active).HasColumnName("active");
        builder.Property(c => c.Since).HasColumnName("since").AsUtcTimestamp(_isNpgsql);
        builder.Property(c => c.LastSampleAt).HasColumnName("last_sample_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(c => c.LastNotifiedAt).HasColumnName("last_notified_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(c => c.ResolvedAt).HasColumnName("resolved_at").AsUtcTimestamp(_isNpgsql);

        // One current-state row per (device, kind).
        builder.HasIndex(c => new { c.DeviceId, c.Kind })
            .IsUnique()
            .HasDatabaseName("ux_device_health_conditions_device_kind");
        builder.HasIndex(c => new { c.HouseholdId, c.Active })
            .HasDatabaseName("ix_device_health_conditions_household_active");

        builder.HasOne(c => c.Household).WithMany().HasForeignKey(c => c.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(c => c.Device).WithMany().HasForeignKey(c => c.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class HealthNotificationConfiguration : IEntityTypeConfiguration<HealthNotification>
{
    private readonly bool _isNpgsql;
    public HealthNotificationConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<HealthNotification> builder)
    {
        builder.ToTable("health_notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id");
        builder.Property(n => n.HouseholdId).HasColumnName("household_id");
        builder.Property(n => n.DeviceId).HasColumnName("device_id");
        builder.Property(n => n.Kind).HasColumnName("kind").HasConversion<int>();
        builder.Property(n => n.Transition).HasColumnName("transition").HasConversion<int>();
        builder.Property(n => n.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(128).IsRequired();
        builder.Property(n => n.OccurredAt).HasColumnName("occurred_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.ConditionSince).HasColumnName("condition_since").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.Status).HasColumnName("status").HasConversion<int>();
        builder.Property(n => n.SuppressedReason).HasColumnName("suppressed_reason").HasMaxLength(64);
        builder.Property(n => n.SentAt).HasColumnName("sent_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.AttemptCount).HasColumnName("attempt_count");
        builder.Property(n => n.NextAttemptAt).HasColumnName("next_attempt_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(n => n.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);

        // One notification per transition instant -> idempotent enqueue.
        builder.HasIndex(n => n.DedupeKey)
            .IsUnique()
            .HasDatabaseName("ux_health_notifications_dedupe_key");
        builder.HasIndex(n => new { n.Status, n.OccurredAt })
            .HasDatabaseName("ix_health_notifications_status_occurred");

        builder.HasOne(n => n.Household).WithMany().HasForeignKey(n => n.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(n => n.Device).WithMany().HasForeignKey(n => n.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}


internal sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    private readonly bool _isNpgsql;
    public PushSubscriptionConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        builder.ToTable("push_subscriptions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.HouseholdId).HasColumnName("household_id");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(2048).IsRequired();
        builder.Property(x => x.P256dh).HasColumnName("p256dh").HasMaxLength(512).IsRequired();
        builder.Property(x => x.Auth).HasColumnName("auth").HasMaxLength(512).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").AsUtcTimestamp(_isNpgsql);
        builder.HasIndex(x => x.Endpoint).IsUnique().HasDatabaseName("ux_push_subscriptions_endpoint");
        builder.HasIndex(x => x.HouseholdId).HasDatabaseName("ix_push_subscriptions_household");
        builder.HasOne(x => x.Household).WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PushDeliveryConfiguration : IEntityTypeConfiguration<PushDelivery>
{
    private readonly bool _isNpgsql;
    public PushDeliveryConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<PushDelivery> builder)
    {
        builder.ToTable("push_deliveries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.HouseholdId).HasColumnName("household_id");
        builder.Property(x => x.SubscriptionId).HasColumnName("subscription_id");
        builder.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(256).IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(256).IsRequired();
        builder.Property(x => x.Body).HasColumnName("body").HasMaxLength(1024).IsRequired();
        builder.Property(x => x.Url).HasColumnName("url").HasMaxLength(2048).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<int>();
        builder.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        builder.Property(x => x.NextAttemptAt).HasColumnName("next_attempt_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(x => x.SentAt).HasColumnName("sent_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.HasIndex(x => new { x.DedupeKey, x.SubscriptionId })
            .IsUnique().HasDatabaseName("ux_push_deliveries_dedupe_subscription");
        builder.HasIndex(x => new { x.Status, x.CreatedAt })
            .HasDatabaseName("ix_push_deliveries_status_created");
        builder.HasOne(x => x.Household).WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Subscription).WithMany().HasForeignKey(x => x.SubscriptionId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class NotificationSnoozeConfiguration : IEntityTypeConfiguration<NotificationSnooze>
{
    private readonly bool _isNpgsql;
    public NotificationSnoozeConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<NotificationSnooze> builder)
    {
        builder.ToTable("notification_snoozes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.HouseholdId).HasColumnName("household_id");
        builder.Property(x => x.DeviceId).HasColumnName("device_id");
        builder.Property(x => x.StartsAt).HasColumnName("starts_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(x => x.EndsAt).HasColumnName("ends_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(x => x.CancelledAt).HasColumnName("cancelled_at").AsUtcTimestamp(_isNpgsql);
        builder.HasIndex(x => new { x.HouseholdId, x.EndsAt })
            .HasDatabaseName("ix_notification_snoozes_household_ends");
        builder.HasOne(x => x.Household).WithMany().HasForeignKey(x => x.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
