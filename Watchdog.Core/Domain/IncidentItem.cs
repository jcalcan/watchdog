namespace Watchdog.Core.Domain;

/// <summary>
/// A single piece of media referenced by an <see cref="IncidentPacket"/>. Only a
/// reference is stored; the bytes are fetched transiently on export and deleted.
/// </summary>
public class IncidentItem
{
    public Guid Id { get; set; }

    public Guid PacketId { get; set; }

    public Guid DeviceId { get; set; }

    public MediaKind MediaKind { get; set; }

    /// <summary>
    /// Opaque reference to the media on Ring (clip/snapshot). Neutral placeholder:
    /// the exact field name comes from the official Ring Partner API docs.
    /// </summary>
    public string RingMediaRef { get; set; } = string.Empty;

    public DateTimeOffset CapturedAt { get; set; }

    // Navigation
    public IncidentPacket? Packet { get; set; }
    public Device? Device { get; set; }
}
