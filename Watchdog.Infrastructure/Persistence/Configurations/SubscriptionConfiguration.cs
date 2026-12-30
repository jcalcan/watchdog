using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence.Configurations;

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    private readonly bool _isNpgsql;

    public SubscriptionConfiguration(bool isNpgsql) => _isNpgsql = isNpgsql;

    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscriptions");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id");
        builder.Property(s => s.HouseholdId).HasColumnName("household_id");
        builder.Property(s => s.Plan).HasColumnName("plan").IsRequired();
        builder.Property(s => s.Status).HasColumnName("status").IsRequired();
        builder.Property(s => s.PriceCents).HasColumnName("price_cents");
        builder.Property(s => s.CurrentPeriodEnd).HasColumnName("current_period_end").AsUtcTimestamp(_isNpgsql);
        builder.Property(s => s.FoundingOffer).HasColumnName("founding_offer");
        builder.Property(s => s.SourceId).HasColumnName("source_id");
        builder.Property(s => s.SubType).HasColumnName("sub_type");
        builder.Property(s => s.PlanId).HasColumnName("plan_id");
        builder.Property(s => s.ExpiresAt).HasColumnName("expires_at").AsUtcTimestamp(_isNpgsql);

        builder.HasOne(s => s.Household)
            .WithMany()
            .HasForeignKey(s => s.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(s => s.HouseholdId).HasDatabaseName("ix_subscriptions_household_id");
    }
}
