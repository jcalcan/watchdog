using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Ring;

namespace Watchdog.Tests.Support;

/// <summary>
/// A test double for <see cref="IRingApiClient"/> with switches to exercise
/// specific paths (e.g. forcing a refresh failure to check needs_relink).
/// </summary>
public sealed class FakeRingApiClient : IRingApiClient
{
    private readonly IClock _clock;

    public FakeRingApiClient(IClock clock) => _clock = clock;

    /// <summary>When true, RefreshTokenAsync throws to simulate a refresh failure.</summary>
    public bool FailRefresh { get; set; }

    /// <summary>
    /// How RefreshTokenAsync fails when <see cref="FailRefresh"/> is true.
    ///   - Definitive (400/401): the refresh token is invalid/revoked.
    ///   - Transient 5xx / network / timeout: Ring blip; must NOT mark needs_relink.
    /// Defaults to a transient 5xx so a bare FailRefresh no longer looks definitive.
    /// </summary>
    public RefreshFailureMode RefreshFailure { get; set; } = RefreshFailureMode.TransientServerError;

    public enum RefreshFailureMode
    {
        /// <summary>OAuth 400 invalid_grant — definitive rejection.</summary>
        DefinitiveInvalidGrant,

        /// <summary>OAuth 401 — definitive rejection.</summary>
        DefinitiveUnauthorized,

        /// <summary>Ring 5xx — transient.</summary>
        TransientServerError,

        /// <summary>Network error (HttpRequestException) — transient.</summary>
        TransientNetwork,

        /// <summary>Request timeout (TaskCanceledException) — transient.</summary>
        TransientTimeout,

        /// <summary>HTTP 406 Not Acceptable — configuration/request error.</summary>
        ConfigurationNotAcceptable,
    }

    /// <summary>When true, DiscoverDevicesAsync throws to simulate a failed discovery.</summary>
    public bool FailDiscovery { get; set; }

    /// <summary>Devices returned by discovery; mutable so tests can model rename/removal/return.</summary>
    public List<RingDeviceDto> Devices { get; set; } = new()
    {
        new("fake-device-1", "Front Door", "doorbell", PowerType.Battery),
        new("fake-device-2", "Backyard", "camera", PowerType.LinePowered),
    };

    /// <summary>Account id returned by GetAccountIdAsync (nonce matching keys off this).</summary>
    public string AccountId { get; set; } = "ring-account-fake";

    /// <summary>Counts claim POST/PATCH calls so tests can assert "no second Ring POST".</summary>
    public int ConfirmCalls { get; private set; }
    public int CompleteCalls { get; private set; }

    public Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RingTokenResult($"access-{code}", $"refresh-{code}", _clock.UtcNow.AddHours(1), "scope-a"));

    public Task<string> GetAccountIdAsync(string accessToken, CancellationToken cancellationToken = default) =>
        Task.FromResult(AccountId);

    public Task ConfirmAccountLinkAsync(
        string accessToken, string accountIdentifier, string nonce, CancellationToken cancellationToken = default)
    {
        ConfirmCalls++;
        return Task.CompletedTask;
    }

    public Task CompleteAppIntegrationAsync(
        string accessToken, string accountIdentifier, CancellationToken cancellationToken = default)
    {
        CompleteCalls++;
        return Task.CompletedTask;
    }

    /// <summary>Counts refresh attempts so tests can assert concurrent callers refresh once.</summary>
    public int RefreshCalls { get; private set; }

    public Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken, CancellationToken cancellationToken = default)
    {
        RefreshCalls++;
        if (FailRefresh)
        {
            throw RefreshFailure switch
            {
                RefreshFailureMode.DefinitiveInvalidGrant =>
                    new Watchdog.Core.Ring.RingApiException("Simulated invalid_grant.", 400),
                RefreshFailureMode.DefinitiveUnauthorized =>
                    new Watchdog.Core.Ring.RingUnauthorizedException("Simulated 401."),
                RefreshFailureMode.TransientServerError =>
                    new Watchdog.Core.Ring.RingApiException("Simulated Ring 5xx.", 503),
                RefreshFailureMode.TransientNetwork =>
                    new HttpRequestException("Simulated network failure."),
                RefreshFailureMode.TransientTimeout =>
                    new TaskCanceledException("Simulated timeout."),
                RefreshFailureMode.ConfigurationNotAcceptable =>
                    new Watchdog.Core.Ring.RingApiException(
                        "Simulated 406.", 406, "not_acceptable", "Accept header not supported"),
                _ => new Exception("Simulated unexpected failure."),
            };
        }
        // Rotate: issue a NEW refresh token so tests can prove rotation persists.
        return Task.FromResult(new RingTokenResult(
            "access-refreshed", refreshToken + "-rotated", _clock.UtcNow.AddHours(1), "scope-a"));
    }

    public Task<IReadOnlyList<RingDeviceDto>> DiscoverDevicesAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        if (FailDiscovery)
        {
            throw new Watchdog.Core.Ring.RingApiException("Simulated discovery failure.", 500);
        }
        return Task.FromResult<IReadOnlyList<RingDeviceDto>>(Devices.ToArray());
    }

    /// <summary>Per-device health override keyed by ring device id; falls back to a default.</summary>
    public Dictionary<string, RingDeviceHealthDto> HealthByDevice { get; } = new();

    /// <summary>Default health returned when a device has no explicit override.</summary>
    public RingDeviceHealthDto DefaultHealth { get; set; } = new(true, 90, "good", null);

    /// <summary>Media failure status to throw, e.g. 416/425; null succeeds.</summary>
    public int? MediaFailureStatus { get; set; }
    public int SnapshotCalls { get; private set; }
    public int ClipCalls { get; private set; }
    public byte[] SnapshotBytes { get; set; } = { 0xff, 0xd8, 0xff, 0xd9 };
    public byte[] ClipBytes { get; set; } = System.Text.Encoding.ASCII.GetBytes("fake-mp4");

    public Task<RingMediaResult> DownloadSnapshotAsync(
        string accessToken, string ringDeviceId, DateTimeOffset eventAt,
        long maxBytes, CancellationToken cancellationToken = default)
    {
        SnapshotCalls++;
        if (MediaFailureStatus is { } status)
        {
            throw new RingApiException($"Simulated media {status}.", status);
        }
        return Task.FromResult(new RingMediaResult(
            SnapshotBytes, "image/jpeg", eventAt, null, "recording", 200));
    }

    public Task<RingMediaResult> DownloadClipAsync(
        string accessToken, string ringDeviceId, DateTimeOffset startAt,
        TimeSpan duration, long maxBytes, CancellationToken cancellationToken = default)
    {
        ClipCalls++;
        if (MediaFailureStatus is { } status)
        {
            throw new RingApiException($"Simulated media {status}.", status);
        }
        return Task.FromResult(new RingMediaResult(
            ClipBytes, "video/mp4", startAt, (long)duration.TotalMilliseconds, null, 200));
    }

    public Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthByDevice.TryGetValue(ringDeviceId, out var h) ? h : DefaultHealth);
}
