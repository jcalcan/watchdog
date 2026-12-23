using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Ring;

namespace Watchdog.Infrastructure.Ring;

/// <summary>
/// MOCK <see cref="IRingApiClient"/> standing in for the undocumented live Ring
/// Partner API so Watchdog runs and tests pass without live Ring credentials.
/// It returns deterministic fake data: discovery always yields the SAME device
/// ids on repeated calls, which is what makes idempotent-discovery testable.
/// None of these values are real Ring data or a real Ring wire format.
/// Registered by default; swap in <see cref="RingApiClient"/> once the official
/// Ring docs are available (see IRingApiClient TODOs).
/// </summary>
public sealed class MockRingApiClient : IRingApiClient
{
    private readonly IClock _clock;

    // A stable, seeded device set. The ring_device_id values are fixed so that
    // re-running discovery upserts the same rows (idempotency), not new ones.
    private static readonly RingDeviceDto[] SeededDevices =
    {
        new("mock-ring-device-0001", "Front Door", "doorbell", PowerType.Battery),
        new("mock-ring-device-0002", "Backyard Camera", "camera", PowerType.LinePowered),
        new("mock-ring-device-0003", "Garage Camera", "camera", PowerType.Battery),
    };

    public MockRingApiClient(IClock clock) => _clock = clock;

    public Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code, CancellationToken cancellationToken = default)
    {
        // Fake tokens; expiry one hour out from the injected clock.
        var result = new RingTokenResult(
            AccessToken: $"mock-access-{code}",
            RefreshToken: $"mock-refresh-{code}",
            ExpiresAt: _clock.UtcNow.AddHours(1),
            Scopes: "mock-scope");
        return Task.FromResult(result);
    }

    public Task<string> GetAccountIdAsync(string accessToken, CancellationToken cancellationToken = default) =>
        // Deterministic fake account id derived from the token so it is stable.
        Task.FromResult($"mock-account-{accessToken.GetHashCode():x8}");

    public Task ConfirmAccountLinkAsync(
        string accessToken, string accountIdentifier, string nonce, CancellationToken cancellationToken = default) =>
        Task.CompletedTask; // mock POST confirm (status -> awaiting)

    public Task CompleteAppIntegrationAsync(
        string accessToken, string accountIdentifier, CancellationToken cancellationToken = default) =>
        Task.CompletedTask; // mock PATCH completed

    public Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken, CancellationToken cancellationToken = default)
    {
        var result = new RingTokenResult(
            AccessToken: "mock-access-refreshed",
            RefreshToken: refreshToken,
            ExpiresAt: _clock.UtcNow.AddHours(1),
            Scopes: "mock-scope");
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<RingDeviceDto>> DiscoverDevicesAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        // Deterministic and stable across calls -> discovery is idempotent.
        return Task.FromResult<IReadOnlyList<RingDeviceDto>>(SeededDevices.ToArray());
    }

    public Task<RingMediaResult> DownloadSnapshotAsync(
        string accessToken, string ringDeviceId, DateTimeOffset eventAt,
        long maxBytes, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RingMediaResult(
            new byte[] { 0xff, 0xd8, 0xff, 0xd9 }, "image/jpeg", eventAt, null, "snapshot", 200));

    public Task<RingMediaResult> DownloadClipAsync(
        string accessToken, string ringDeviceId, DateTimeOffset startAt,
        TimeSpan duration, long maxBytes, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RingMediaResult(
            System.Text.Encoding.ASCII.GetBytes("mock-mp4"), "video/mp4", startAt,
            (long)duration.TotalMilliseconds, null, 200));

    public Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default)
    {
        // Deterministic fake health derived from the id so it is stable per device.
        var isBattery = ringDeviceId.EndsWith("1", StringComparison.Ordinal)
            || ringDeviceId.EndsWith("3", StringComparison.Ordinal);
        int? battery = isBattery ? 80 + (ringDeviceId.Length % 20) : null;
        return Task.FromResult(new RingDeviceHealthDto(OnlineState: true, BatteryPercent: battery, PowerType: isBattery ? PowerType.Battery : PowerType.LinePowered));
    }
}
