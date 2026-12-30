using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEvent>
{
    private readonly bool _isNpgsql;

    public WebhookEventConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<WebhookEvent> builder)
    {
        builder.ToTable("webhook_events");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.ProviderEventId).HasColumnName("provider_event_id").IsRequired();
        builder.Property(e => e.EventType).HasColumnName("event_type").IsRequired();
        builder.Property(e => e.DeviceId).HasColumnName("device_id");
        builder.Property(e => e.HouseholdId).HasColumnName("household_id");
        builder.Property(e => e.ReceivedAt).HasColumnName("received_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(e => e.EventTimeUtc).HasColumnName("event_time_utc").AsUtcTimestamp(_isNpgsql);
        builder.Property(e => e.SubType).HasColumnName("sub_type");
        builder.Property(e => e.RawPayloadHash).HasColumnName("raw_payload_hash");
        builder.Property(e => e.ProcessedAt).HasColumnName("processed_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(e => e.Device)
            .WithMany()
            .HasForeignKey(e => e.DeviceId)
            .OnDelete(DeleteBehavior.SetNull);

        // The idempotency guarantee: one stored event per provider event id.
        builder.HasIndex(e => e.ProviderEventId)
            .IsUnique()
            .HasDatabaseName("ux_webhook_events_provider_event_id");
    }
}
