using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using WebPush;

namespace Watchdog.Infrastructure.Notifications;

/// <summary>VAPID configuration from env vars. Private key never logged/committed.</summary>
public sealed class VapidOptions
{
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }
    /// <summary>mailto: or https: contact URI required by VAPID.</summary>
    public string? Subject { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(PublicKey)
        && !string.IsNullOrWhiteSpace(PrivateKey)
        && !string.IsNullOrWhiteSpace(Subject);
}

/// <summary>
/// Web Push sender (VAPID + aes128gcm payload encryption via the WebPush
/// library). Unconfigured = graceful no-op so email keeps working. Outcomes
/// are categorized for prune/retry; endpoints and keys are never logged.
/// </summary>
public sealed class WebPushSender : IPushSender
{
    private readonly VapidOptions _options;
    private readonly ILogger<WebPushSender> _logger;
    private readonly WebPushClient _client = new();

    public WebPushSender(VapidOptions options, ILogger<WebPushSender> logger)
    {
        _options = options;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsConfigured;
    public string? PublicKey => _options.IsConfigured ? _options.PublicKey : null;

    public async Task<PushSendOutcome> SendAsync(
        Core.Domain.PushSubscription subscription, PushMessage message,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            return PushSendOutcome.PermanentFailure;
        }
        var payload = JsonSerializer.Serialize(new
        {
            title = message.Title,
            body = message.Body,
            url = message.Url,
            tag = message.Tag,
        });
        try
        {
            await _client.SendNotificationAsync(
                new WebPush.PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth),
                payload,
                new VapidDetails(_options.Subject, _options.PublicKey, _options.PrivateKey),
                cancellationToken);
            return PushSendOutcome.Sent;
        }
        catch (WebPushException ex)
        {
            _logger.LogWarning("Web push service returned status {Status}.", (int)ex.StatusCode);
            return ex.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Gone => PushSendOutcome.Expired,
                HttpStatusCode.TooManyRequests => PushSendOutcome.TransientFailure,
                >= HttpStatusCode.InternalServerError => PushSendOutcome.TransientFailure,
                _ => PushSendOutcome.PermanentFailure,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("Web push network failure; will retry.");
            return PushSendOutcome.TransientFailure;
        }
    }
}
