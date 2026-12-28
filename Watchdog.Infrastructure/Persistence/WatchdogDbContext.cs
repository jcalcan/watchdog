using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Infrastructure.Persistence.Configurations;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core context for Watchdog. Production provider is Npgsql (PostgreSQL);
/// tests swap in EF Core SQLite. Provider-specific choices (timestamptz) are
/// guarded in the entity configurations so the same model works on both.
/// </summary>
public class WatchdogDbContext : DbContext
{
    public WatchdogDbContext(DbContextOptions<WatchdogDbContext> options)
        : base(options)
    {
    }

    public DbSet<Household> Households => Set<Household>();
    public DbSet<User> Users => Set<User>();
    public DbSet<HouseholdMember> HouseholdMembers => Set<HouseholdMember>();
    public DbSet<MagicLinkToken> MagicLinkTokens => Set<MagicLinkToken>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<RingAccountLink> RingAccountLinks => Set<RingAccountLink>();
    public DbSet<RingLinkState> RingLinkStates => Set<RingLinkState>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<WebhookEvent> WebhookEvents => Set<WebhookEvent>();
    public DbSet<WebhookOutbox> WebhookOutbox => Set<WebhookOutbox>();
    public DbSet<HealthSample> HealthSamples => Set<HealthSample>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<IncidentPacket> IncidentPackets => Set<IncidentPacket>();
    public DbSet<IncidentItem> IncidentItems => Set<IncidentItem>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<DeviceMute> DeviceMutes => Set<DeviceMute>();
    public DbSet<IncidentNotification> IncidentNotifications => Set<IncidentNotification>();
    public DbSet<DeviceHealthCondition> DeviceHealthConditions => Set<DeviceHealthCondition>();
    public DbSet<HealthNotification> HealthNotifications => Set<HealthNotification>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<PushDelivery> PushDeliveries => Set<PushDelivery>();
    public DbSet<NotificationSnooze> NotificationSnoozes => Set<NotificationSnooze>();
    public DbSet<IncidentMedia> IncidentMedia => Set<IncidentMedia>();
    public DbSet<AccountDeletionCode> AccountDeletionCodes => Set<AccountDeletionCode>();
    public DbSet<AccountDeletionAudit> AccountDeletionAudits => Set<AccountDeletionAudit>();
    public DbSet<BetaInvite> BetaInvites => Set<BetaInvite>();
    public DbSet<BetaFeedback> BetaFeedback => Set<BetaFeedback>();
    public DbSet<CaregiverInvite> CaregiverInvites => Set<CaregiverInvite>();
    public DbSet<CaregiverAudit> CaregiverAudits => Set<CaregiverAudit>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // timestamptz is applied only under Npgsql (see TimestampConventions) so the
        // SQLite test provider keeps the default DateTimeOffset mapping.
        var isNpgsql = Database.IsNpgsql();

        modelBuilder.ApplyConfiguration(new HouseholdConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new UserConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new HouseholdMemberConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new MagicLinkTokenConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new UserSessionConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new RingAccountLinkConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new RingLinkStateConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new DeviceConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new WebhookEventConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new WebhookOutboxConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new HealthSampleConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new AlertConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new IncidentPacketConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new IncidentItemConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new SubscriptionConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new NotificationPreferenceConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new DeviceMuteConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new IncidentNotificationConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new DeviceHealthConditionConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new HealthNotificationConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new PushSubscriptionConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new PushDeliveryConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new NotificationSnoozeConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new IncidentMediaConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new AccountDeletionCodeConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new AccountDeletionAuditConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new BetaInviteConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new BetaFeedbackConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new CaregiverInviteConfiguration(isNpgsql));
        modelBuilder.ApplyConfiguration(new CaregiverAuditConfiguration(isNpgsql));
    }
}
