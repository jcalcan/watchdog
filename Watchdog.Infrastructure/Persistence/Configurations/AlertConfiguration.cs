using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class AlertConfiguration : IEntityTypeConfiguration<Alert>
{
    private readonly bool _isNpgsql;

    public AlertConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<Alert> builder)
    {
        builder.ToTable("alerts");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.HouseholdId).HasColumnName("household_id");
        builder.Property(a => a.DeviceId).HasColumnName("device_id");
        builder.Property(a => a.WebhookEventId).HasColumnName("webhook_event_id");
        builder.Property(a => a.Score).HasColumnName("score");
        builder.Property(a => a.ReasonCodes).HasColumnName("reason_codes");
        builder.Property(a => a.GroupId).HasColumnName("group_id");
        builder.Property(a => a.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(a => a.AcknowledgedAt).HasColumnName("acknowledged_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(a => a.Household)
            .WithMany()
            .HasForeignKey(a => a.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(a => a.Device)
            .WithMany()
            .HasForeignKey(a => a.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(a => a.WebhookEvent)
            .WithMany()
            .HasForeignKey(a => a.WebhookEventId)
            .OnDelete(DeleteBehavior.Cascade);

        // One alert per webhook event supports idempotent side-effect processing.
        builder.HasIndex(a => a.WebhookEventId)
            .IsUnique()
            .HasDatabaseName("ux_alerts_webhook_event_id");

        // Feed query orders newest-first within a household; the grouping lookup
        // scans a household's recent alerts by time.
        builder.HasIndex(a => new { a.HouseholdId, a.CreatedAt })
            .HasDatabaseName("ix_alerts_household_created_at");
    }
}
