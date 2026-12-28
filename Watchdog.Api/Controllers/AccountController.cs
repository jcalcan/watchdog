using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Watchdog.Api.Auth;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Account data portability and self-service deletion (Settings danger zone).
/// All endpoints require the signed-in session; state-changing verbs also
/// require the CSRF double-submit header via <see cref="RequireSession"/>.
/// Export streams a ZIP (manifest + JSON sections + Vault media fetched one
/// item at a time) with safe fields only. Deletion requires the household
/// owner, a typed DELETE confirmation, and a fresh emailed code.
/// </summary>
[ApiController]
[Route("api/account")]
[RequireSession]
[EnableRateLimiting("auth")]
public sealed class AccountController : ControllerBase
{
    private readonly IAccountDataService _account;
    private readonly CurrentSession _current;
    private readonly IClock _clock;
    private readonly IWebHostEnvironment _env;

    public AccountController(
        IAccountDataService account, CurrentSession current,
        IClock clock, IWebHostEnvironment env)
    {
        _account = account;
        _current = current;
        _clock = clock;
        _env = env;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>
    /// POST /api/account/export — download the full account export ZIP.
    /// POST (not GET) so the CSRF check applies: an export is sensitive even
    /// though it changes nothing.
    /// </summary>
    [HttpPost("export")]
    [RequireOwner]
    public async Task<IActionResult> Export(CancellationToken cancellationToken)
    {
        var data = await _account.GetExportAsync(
            _current.UserId, _current.HouseholdId, cancellationToken);
        if (data is null)
        {
            return NotFound();
        }

        var stamp = _clock.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmm");
        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition =
            $"attachment; filename=\"watchdog-account-export-{stamp}.zip\"";
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";

        // Stream straight to the response; media bytes are fetched and
        // written one item at a time so peak memory is one clip, never all.
        // ZipArchive writes synchronously, so allow sync IO for this
        // user-initiated download request only.
        var bodyControl = HttpContext.Features
            .Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>();
        if (bodyControl is not null)
        {
            bodyControl.AllowSynchronousIO = true;
        }
        using var zip = new ZipArchive(
            Response.Body, ZipArchiveMode.Create, leaveOpen: true);
        AddJson(zip, "manifest.json", new
        {
            format = "watchdog-account-export",
            version = 1,
            generatedAt = _clock.UtcNow,
            accountEmail = data.Account.Email,
            counts = new
            {
                devices = data.Devices.Count,
                alerts = data.Alerts.Count,
                incidents = data.Incidents.Count,
                healthSamples = data.HealthSamples.Count,
                mediaItems = data.Media.Count,
                mediaFilesIncluded = data.Media.Count(m => m.ZipPath is not null),
            },
            excluded = new[]
            {
                "Ring account and device identifiers",
                "Ring access and refresh tokens",
                "Sign-in and session token hashes",
                "Web push endpoints and keys",
                "Webhook provider identifiers and payload hashes",
            },
            note = "Watchdog is an independent project and is not endorsed by Ring.",
        });
        AddJson(zip, "account.json", data.Account);
        AddJson(zip, "devices.json", data.Devices);
        AddJson(zip, "alerts.json", data.Alerts);
        AddJson(zip, "incidents.json", data.Incidents);
        AddJson(zip, "vault-media.json", data.Media);
        AddJson(zip, "health-samples.json", data.HealthSamples);
        AddJson(zip, "health-conditions.json", data.HealthConditions);
        AddJson(zip, "health-notifications.json", data.HealthNotifications);
        AddJson(zip, "notification-preferences.json", new
        {
            preferences = data.Preferences,
            mutedDeviceNames = data.MutedDeviceNames,
            snoozes = data.Snoozes,
        });
        AddJson(zip, "push.json", new
        {
            subscriptionCount = data.PushSubscriptionCount,
            subscriptionCreatedAt = data.PushSubscriptionCreatedAt,
            deliveries = data.PushDeliveries,
        });
        AddJson(zip, "webhook-events.json", data.WebhookEvents);
        AddJson(zip, "incident-packets.json", data.Packets);
        AddJson(zip, "beta-feedback.json", data.BetaFeedback ?? []);

        foreach (var item in data.Media.Where(m => m.ZipPath is not null))
        {
            await using var opened = await _account.OpenMediaStreamAsync(
                _current.HouseholdId, item.Id, cancellationToken);
            if (opened is null)
            {
                continue;
            }
            var entry = zip.CreateEntry(item.ZipPath!, CompressionLevel.NoCompression);
            await using var stream = entry.Open();
            await opened.Stream.CopyToAsync(stream, cancellationToken);
        }

        return new EmptyResult();
    }

    /// <summary>POST /api/account/delete/request-code — email a deletion code.</summary>
    [HttpPost("delete/request-code")]
    [RequireOwner]
    public async Task<IActionResult> RequestDeletionCode(CancellationToken cancellationToken)
    {
        var outcome = await _account.RequestDeletionCodeAsync(
            _current.UserId, _current.HouseholdId, cancellationToken);
        return outcome switch
        {
            DeletionCodeOutcome.Sent => Accepted(new
            {
                sent = true,
                message = "A deletion confirmation code was emailed to the account address.",
            }),
            DeletionCodeOutcome.NotOwner => Problem(
                title: "Owner only",
                detail: "Only the household owner can delete the account.",
                statusCode: StatusCodes.Status403Forbidden),
            DeletionCodeOutcome.RateLimited => Problem(
                title: "Too many codes requested",
                detail: "Wait a few minutes before requesting another deletion code.",
                statusCode: StatusCodes.Status429TooManyRequests),
            _ => Problem(
                title: "Email failed",
                detail: "The deletion code email could not be sent. Try again.",
                statusCode: StatusCodes.Status502BadGateway),
        };
    }

    public sealed record DeleteAccountBody(string? Confirmation, string? Code);

    /// <summary>
    /// POST /api/account/delete — irreversible. Requires the typed word
    /// DELETE plus the emailed code. On success the session is gone with the
    /// account and both cookies are cleared.
    /// </summary>
    [HttpPost("delete")]
    [RequireOwner]
    public async Task<IActionResult> Delete(
        [FromBody] DeleteAccountBody body, CancellationToken cancellationToken)
    {
        var outcome = await _account.DeleteAccountAsync(
            _current.UserId, _current.HouseholdId,
            body?.Confirmation, body?.Code, cancellationToken);
        switch (outcome)
        {
            case AccountDeletionOutcome.Deleted:
                var dev = _env.IsDevelopment();
                Response.Cookies.Append(SessionCookie.Name, "", SessionCookie.Expired(dev));
                Response.Cookies.Append(
                    SessionCookie.CsrfCookieName, "", SessionCookie.Expired(dev));
                return Ok(new
                {
                    deleted = true,
                    message = "Your Watchdog account and household data were deleted. " +
                        "Stored Ring tokens were deleted too; also remove the " +
                        "Watchdog integration in the Ring app or Appstore so Ring " +
                        "stops sharing device data.",
                });
            case AccountDeletionOutcome.NotOwner:
                return Problem(
                    title: "Owner only",
                    detail: "Only the household owner can delete the account.",
                    statusCode: StatusCodes.Status403Forbidden);
            case AccountDeletionOutcome.StorageFailed:
                return Problem(
                    title: "Media storage unavailable",
                    detail: "Stored Vault media could not be deleted from object " +
                        "storage, so the account was not deleted. Try again.",
                    statusCode: StatusCodes.Status502BadGateway);
            case AccountDeletionOutcome.InvalidConfirmation:
                return Problem(
                    title: "Confirmation required",
                    detail: "Type DELETE exactly to confirm account deletion.",
                    statusCode: StatusCodes.Status400BadRequest);
            default:
                return Problem(
                    title: "Invalid or expired code",
                    detail: "That deletion code is invalid, expired, or already used. " +
                        "Request a new one.",
                    statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static void AddJson(ZipArchive zip, string name, object value)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));
        stream.Write(bytes, 0, bytes.Length);
    }
}
