using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class WebhookOutboxConfiguration : IEntityTypeConfiguration<WebhookOutbox>
{
    private readonly bool _isNpgsql;
    public WebhookOutboxConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<WebhookOutbox> builder)
    {
        builder.ToTable("webhook_outbox");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.WebhookEventId).HasColumnName("webhook_event_id").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(e => e.ProcessedAt).HasColumnName("processed_at").AsUtcTimestamp(_isNpgsql);
        builder.Property(e => e.Attempts).HasColumnName("attempts").IsRequired();

        builder.Ignore(e => e.Pending);

        builder.HasOne(e => e.WebhookEvent)
            .WithMany()
            .HasForeignKey(e => e.WebhookEventId)
            .OnDelete(DeleteBehavior.Cascade);

        // One outbox row per event: a duplicate delivery never enqueues twice.
        builder.HasIndex(e => e.WebhookEventId)
            .IsUnique()
            .HasDatabaseName("ux_webhook_outbox_webhook_event_id");

        // Fast lookup of pending work (processed_at IS NULL) for the processor.
        builder.HasIndex(e => e.ProcessedAt)
            .HasDatabaseName("ix_webhook_outbox_processed_at");
    }
}
