using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>Safe push payload: concise title/body + dashboard URL only.</summary>
public sealed record PushMessage(string Title, string Body, string Url, string Tag);

public enum PushSendOutcome
{
    Sent,
    /// <summary>404/410 from the push service: prune the subscription.</summary>
    Expired,
    /// <summary>Network/429/5xx: retry with backoff.</summary>
    TransientFailure,
    /// <summary>Other 4xx / unconfigured: do not retry.</summary>
    PermanentFailure,
}

/// <summary>
/// Sends Web Push via VAPID. IsConfigured is false when VAPID env vars are
/// absent; callers then skip push gracefully and email still works.
/// </summary>
public interface IPushSender
{
    bool IsConfigured { get; }
    string? PublicKey { get; }
    Task<PushSendOutcome> SendAsync(
        PushSubscription subscription, PushMessage message, CancellationToken cancellationToken = default);
}

/// <summary>Push disabled/unconfigured sender (graceful degradation).</summary>
public sealed class DisabledPushSender : IPushSender
{
    public bool IsConfigured => false;
    public string? PublicKey => null;
    public Task<PushSendOutcome> SendAsync(
        PushSubscription subscription, PushMessage message, CancellationToken cancellationToken = default) =>
        Task.FromResult(PushSendOutcome.PermanentFailure);
}
