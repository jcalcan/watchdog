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

    public Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken, CancellationToken cancellationToken = default)
    {
        if (FailRefresh)
        {
            throw new InvalidOperationException("Simulated refresh failure.");
        }
        return Task.FromResult(new RingTokenResult("access-refreshed", refreshToken, _clock.UtcNow.AddHours(1), "scope-a"));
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

    public Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthByDevice.TryGetValue(ringDeviceId, out var h) ? h : DefaultHealth);
}
