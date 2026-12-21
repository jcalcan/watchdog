namespace Watchdog.Core.Vault;

/// <summary>
/// Vault media capture/storage limits. Defaults are staging-appropriate for
/// database bytea storage; production object storage should keep the same caps
/// at the API boundary and move bytes out of PostgreSQL.
/// </summary>
public sealed class IncidentMediaOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Clip length requested from the webhook event time.</summary>
    public int ClipDurationSeconds { get; set; } = 30;

    public long MaxSnapshotBytes { get; set; } = 5 * 1024 * 1024;
    public long MaxClipBytes { get; set; } = 50 * 1024 * 1024;

    /// <summary>Days to retain stored bytes before expiry cleanup.</summary>
    public int RetentionDays { get; set; } = 90;

    public IncidentMediaOptions Normalized() => new()
    {
        Enabled = Enabled,
        ClipDurationSeconds = Math.Clamp(ClipDurationSeconds, 5, 120),
        MaxSnapshotBytes = Math.Clamp(MaxSnapshotBytes, 64 * 1024, 25 * 1024 * 1024),
        MaxClipBytes = Math.Clamp(MaxClipBytes, 1024 * 1024, 200 * 1024 * 1024),
        RetentionDays = Math.Clamp(RetentionDays, 1, 3650),
    };
}

/// <summary>Which webhook events can have Ring camera media.</summary>
public static class IncidentMediaPolicy
{
    /// <summary>
    /// Ring documents motion_detected and button_press as the recording events.
    /// Glass-break motion comes from a sensor with no video, so it is excluded.
    /// Contact sensors and lifecycle/health events are timeline-only.
    /// </summary>
    public static bool IsCameraEvent(string? eventType, string? subType) =>
        (string.Equals(eventType, "motion_detected", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(subType, "glass_break", StringComparison.OrdinalIgnoreCase))
        || string.Equals(eventType, "button_press", StringComparison.OrdinalIgnoreCase);
}
