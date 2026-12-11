namespace Watchdog.Core.Domain;

/// <summary>
/// A user-assembled evidence packet (Incident Vault pillar). Media bytes are
/// fetched only on user-initiated export, never warehoused by default.
/// </summary>
public class IncidentPacket
{
    public Guid Id { get; set; }

    public Guid HouseholdId { get; set; }

    public string Title { get; set; } = string.Empty;

    /// <summary>Identifier of the user who created the packet.</summary>
    public string CreatedBy { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the user last exported this packet (export is user-initiated only).</summary>
    public DateTimeOffset? ExportedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public ICollection<IncidentItem> Items { get; set; } = new List<IncidentItem>();
}
