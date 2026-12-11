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

    /// <summary>Devices returned by discovery; stable across calls for idempotency tests.</summary>
    public List<RingDeviceDto> Devices { get; } = new()
    {
        new("fake-device-1", "Front Door", "doorbell", PowerType.Battery),
        new("fake-device-2", "Backyard", "camera", PowerType.LinePowered),
    };

    public Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code, string redirectUri, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RingTokenResult($"access-{code}", $"refresh-{code}", _clock.UtcNow.AddHours(1), "scope-a"));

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
        string accessToken, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RingDeviceDto>>(Devices.ToArray());

    public Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RingDeviceHealthDto(true, 90));
}
