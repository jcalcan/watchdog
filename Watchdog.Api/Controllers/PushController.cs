using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Web Push subscription management. Authenticated + CSRF on mutations via
/// <see cref="RequireSessionAttribute"/>; household/user scoped from the
/// session. Returns only the VAPID public key + configured flag; the private
/// key never leaves server config.
/// </summary>
[ApiController]
[Route("api/push")]
[RequireSession]
public sealed class PushController : ControllerBase
{
    private readonly INotificationStore _store;
    private readonly IPushSender _push;
    private readonly PushDeliveryDispatcher _dispatcher;
    private readonly CurrentSession _current;
    private readonly IClock _clock;

    public PushController(
        INotificationStore store, IPushSender push, PushDeliveryDispatcher dispatcher,
        CurrentSession current, IClock clock)
    {
        _store = store;
        _push = push;
        _dispatcher = dispatcher;
        _current = current;
        _clock = clock;
    }

    public sealed record PushConfigView(bool Configured, string? PublicKey, int SubscriptionCount);

    public sealed record SubscribeBody(string? Endpoint, KeysBody? Keys);
    public sealed record KeysBody(string? P256dh, string? Auth);
    public sealed record UnsubscribeBody(string? Endpoint);

    [HttpGet("config")]
    public async Task<IActionResult> Config(CancellationToken cancellationToken)
    {
        var subs = await _store.GetPushSubscriptionsAsync(_current.HouseholdId, cancellationToken);
        return Ok(new PushConfigView(_push.IsConfigured, _push.PublicKey, subs.Count));
    }

    [HttpPost("subscriptions")]
    public async Task<IActionResult> Subscribe(
        [FromBody] SubscribeBody body, CancellationToken cancellationToken)
    {
        if (_current.IsCaregiver && !(_current.Membership?.Permissions.CanReceiveAlerts ?? false))
        {
            return Problem(title: "Alerts not shared",
                detail: "The household owner has not enabled alert delivery for your caregiver account.",
                statusCode: StatusCodes.Status403Forbidden);
        }
        if (!_push.IsConfigured)
        {
            return Problem(title: "Web push is not configured on the server",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (body is null
            || !IsValidEndpoint(body.Endpoint)
            || string.IsNullOrWhiteSpace(body.Keys?.P256dh)
            || string.IsNullOrWhiteSpace(body.Keys?.Auth))
        {
            return Problem(title: "Invalid push subscription",
                statusCode: StatusCodes.Status400BadRequest);
        }
        var now = _clock.UtcNow;
        await _store.UpsertPushSubscriptionAsync(new PushSubscription
        {
            Id = Guid.NewGuid(),
            HouseholdId = _current.HouseholdId,
            UserId = _current.UserId,
            Endpoint = body.Endpoint!,
            P256dh = body.Keys!.P256dh!,
            Auth = body.Keys.Auth!,
            CreatedAt = now,
            UpdatedAt = now,
        }, cancellationToken);
        return Ok(new { subscribed = true });
    }

    [HttpDelete("subscriptions")]
    public async Task<IActionResult> Unsubscribe(
        [FromBody] UnsubscribeBody body, CancellationToken cancellationToken)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Endpoint))
        {
            return Problem(title: "Missing endpoint", statusCode: StatusCodes.Status400BadRequest);
        }
        var removed = await _store.DeletePushSubscriptionAsync(
            _current.HouseholdId, body.Endpoint, cancellationToken);
        return Ok(new { unsubscribed = removed });
    }

    /// <summary>
    /// POST /api/push/test — onboarding test alert to this household's devices.
    /// Authenticated + CSRF via RequireSession; rate limited server-side.
    /// </summary>
    [HttpPost("test")]
    public async Task<IActionResult> Test(CancellationToken cancellationToken)
    {
        var result = await _dispatcher.SendTestAsync(_current.HouseholdId, cancellationToken);
        if (!result.Configured)
        {
            return Problem(title: "Web push is not configured on the server",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (result.RateLimited)
        {
            return Problem(title: "A test alert was just sent. Wait a minute before sending another.",
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        if (result.Subscriptions == 0)
        {
            return Problem(title: "Enable phone alerts on a device first.",
                statusCode: StatusCodes.Status409Conflict);
        }
        return Ok(result);
    }

    private static bool IsValidEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps;
}
