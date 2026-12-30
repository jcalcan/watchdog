namespace Watchdog.Core.Domain;

/// <summary>How a device is powered. Drives polling/streaming caps elsewhere.</summary>
public enum PowerType
{
    Unknown = 0,
    Battery = 1,
    LinePowered = 2,
}

/// <summary>Where a <see cref="HealthSample"/> originated.</summary>
public enum HealthSampleSource
{
    /// <summary>Written from a device_online/device_offline webhook.</summary>
    Webhook = 0,

    /// <summary>Written by the scheduled health-polling job.</summary>
    Poll = 1,
}

/// <summary>Kind of media referenced by an <see cref="IncidentItem"/>.</summary>
public enum MediaKind
{
    Clip = 0,
    Snapshot = 1,
}
