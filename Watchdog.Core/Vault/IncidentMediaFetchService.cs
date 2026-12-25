using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Core.Ring;

namespace Watchdog.Core.Vault;

/// <summary>
/// Background Vault media fetcher. Runs outside webhook/notification paths, so
/// media failure can never block alerts, push, or email. Ring guidance for a
/// webhook clip: wait until the requested range has ended plus processing
/// time, then retry the UNCHANGED request on 416/425 with capped backoff until
/// about two minutes after the range ends. Scheduling/deadlines are persisted
/// on each media row, so restarts resume without duplicate downloads.
/// </summary>
public sealed class IncidentMediaFetchService
{
    private static readonly TimeSpan[] RetryDelays =
    {
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30),
    };

    private readonly IIncidentMediaStore _store;
    private readonly IAccountLinkStore _links;
    private readonly AccountLinkingService _linking;
    private readonly IRingApiClient _ring;
    private readonly IClock _clock;
    private readonly IncidentMediaOptions _options;
    private readonly IVaultMediaObjectStore _objects;
    private readonly VaultObjectStorageOptions _storage;
    private readonly ILogger<IncidentMediaFetchService> _logger;

    public IncidentMediaFetchService(
        IIncidentMediaStore store,
        IAccountLinkStore links,
        AccountLinkingService linking,
        IRingApiClient ring,
        IClock clock,
        IncidentMediaOptions options,
        ILogger<IncidentMediaFetchService> logger,
        IVaultMediaObjectStore? objects = null,
        VaultObjectStorageOptions? storage = null)
    {
        _store = store;
        _links = links;
        _linking = linking;
        _ring = ring;
        _clock = clock;
        _options = options.Normalized();
        _objects = objects ?? new DisabledVaultMediaObjectStore();
        _storage = storage ?? new VaultObjectStorageOptions();
        _logger = logger;
    }

    public async Task<int> RunOnceAsync(int batchSize = 10, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return 0;
        }
        await _store.ExpireRetainedBytesAsync(_clock.UtcNow, cancellationToken);
        // Resumable bytea -> object-storage backfill, small batch per run so
        // enabling a bucket migrates existing Vault media gradually.
        try
        {
            var migrated = await _store.BackfillObjectStorageAsync(
                10, _clock.UtcNow, cancellationToken);
            if (migrated > 0)
            {
                _logger.LogInformation(
                    "Vault media backfilled to object storage (count={Count}).", migrated);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "Vault media object-storage backfill failed (category={Category}); will retry next run.",
                ex.GetType().Name);
        }
        var due = await _store.GetDueAsync(_clock.UtcNow, batchSize, cancellationToken);
        var handled = 0;
        foreach (var media in due)
        {
            try
            {
                await FetchOneAsync(media, cancellationToken);
                handled++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One bad row never stops the batch. Category only in logs:
                // no ids, tokens, URLs, payloads, or media bytes.
                _logger.LogWarning(
                    "Vault media fetch failed unexpectedly (kind={Kind}, category={Category}); will retry until deadline.",
                    media.Kind, ex.GetType().Name);
                await ScheduleRetryOrUnavailableAsync(media, "fetch_failed", cancellationToken);
                handled++;
            }
        }
        return handled;
    }

    private async Task FetchOneAsync(IncidentMedia media, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        if (now > media.DeadlineAt)
        {
            await MarkUnavailableAsync(media, media.UnavailableReason ?? "fetch_window_expired", cancellationToken);
            return;
        }
        if (media.Device is null || media.Device.RemovedAt is not null)
        {
            await MarkUnavailableAsync(media, "device_removed", cancellationToken);
            return;
        }

        var link = await _links.FindLinkByHouseholdAsync(media.HouseholdId, cancellationToken);
        if (link is null || link.UnlinkedAt is not null || link.ClaimStatus != ClaimStatus.Claimed)
        {
            await MarkUnavailableAsync(media, "link_unavailable", cancellationToken);
            return;
        }
        if (link.NeedsRelink)
        {
            await MarkUnavailableAsync(media, "needs_relink", cancellationToken);
            return;
        }

        string accessToken;
        try
        {
            accessToken = await _linking.EnsureValidAccessTokenAsync(link.Id, cancellationToken);
        }
        catch (NeedsRelinkException)
        {
            await MarkUnavailableAsync(media, "needs_relink", cancellationToken);
            return;
        }
        catch (ConfigurationLinkException)
        {
            await MarkUnavailableAsync(media, "ring_configuration", cancellationToken);
            return;
        }
        catch (TransientLinkException)
        {
            await ScheduleRetryOrUnavailableAsync(media, "ring_unavailable", cancellationToken);
            return;
        }

        media.AttemptCount++;
        media.UpdatedAt = now;
        try
        {
            var result = await DownloadAsync(media, accessToken, cancellationToken);
            await StoreReadyAsync(media, result, cancellationToken);
        }
        catch (RingUnauthorizedException)
        {
            // Access token may have been revoked early: force one refresh and
            // retry the same media request once in this run.
            try
            {
                var refreshed = await _linking.ForceRefreshAccessTokenAsync(link.Id, cancellationToken);
                var result = await DownloadAsync(media, refreshed, cancellationToken);
                await StoreReadyAsync(media, result, cancellationToken);
            }
            catch (NeedsRelinkException)
            {
                await MarkUnavailableAsync(media, "needs_relink", cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await HandleDownloadFailureAsync(media, ex, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await HandleDownloadFailureAsync(media, ex, cancellationToken);
        }
    }

    private Task<RingMediaResult> DownloadAsync(
        IncidentMedia media, string accessToken, CancellationToken cancellationToken) =>
        media.Kind == MediaKind.Snapshot
            ? _ring.DownloadSnapshotAsync(
                accessToken, media.Device!.RingDeviceId, media.RequestedStartAt,
                _options.MaxSnapshotBytes, cancellationToken)
            : _ring.DownloadClipAsync(
                accessToken, media.Device!.RingDeviceId, media.RequestedStartAt,
                TimeSpan.FromMilliseconds(media.RequestedDurationMs ?? _options.ClipDurationSeconds * 1000),
                _options.MaxClipBytes, cancellationToken);

    private async Task StoreReadyAsync(
        IncidentMedia media, RingMediaResult result, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var sha256 = Convert.ToHexString(SHA256.HashData(result.Data)).ToLowerInvariant();
        if (_objects.IsConfigured)
        {
            // Upload first, then mark Ready. Deterministic key: a retry
            // after a crash overwrites the same object, never duplicates.
            // Upload failure throws and the row retries until its deadline
            // with reason fetch_failed; bytes are never silently dropped
            // into a Ready row with nothing behind it.
            var key = VaultMediaObjectKey.For(
                _storage.NormalizedPrefix, media.HouseholdId, media.GroupId,
                media.Id, media.Kind);
            await _objects.PutAsync(
                key, result.Data, result.ContentType, sha256, cancellationToken);
            media.ObjectKey = key;
            media.StorageBackend = "s3";
            media.Data = null;
        }
        else
        {
            media.ObjectKey = null;
            media.StorageBackend = "database";
            media.Data = result.Data;
        }
        media.Status = IncidentMediaStatus.Ready;
        media.UnavailableReason = null;
        media.ContentType = result.ContentType;
        media.SizeBytes = result.Data.LongLength;
        media.Sha256 = sha256;
        media.MediaTimestampAt = result.MediaTimestampAt;
        media.MediaDurationMs = result.MediaDurationMs;
        media.MediaOrigin = result.MediaOrigin;
        media.FileName = media.Kind == MediaKind.Snapshot
            ? $"snapshot-{media.EventAt.UtcDateTime:yyyyMMdd-HHmmss}.jpg"
            : $"clip-{media.EventAt.UtcDateTime:yyyyMMdd-HHmmss}.mp4";
        media.FetchedAt = now;
        media.ExpiresAt = now.AddDays(_options.RetentionDays);
        media.UpdatedAt = now;
        await _store.SaveChangesAsync(cancellationToken);
        _logger.LogInformation(
            "Vault media ready (kind={Kind}, bytes={Bytes}, attempts={Attempts}).",
            media.Kind, media.SizeBytes, media.AttemptCount);
    }

    private async Task HandleDownloadFailureAsync(
        IncidentMedia media, Exception ex, CancellationToken cancellationToken)
    {
        var (reason, retryable) = ex switch
        {
            RingMediaTooLargeException => ("too_large", false),
            RingMediaContentTypeException => ("unsupported_content_type", false),
            RingApiException { StatusCode: 416 } => ("media_not_found", true),
            RingApiException { StatusCode: 425 } => ("recording_not_ready", true),
            RingApiException { StatusCode: 429 } => ("rate_limited", true),
            RingApiException { StatusCode: >= 500 } => ("ring_unavailable", true),
            RingApiException { StatusCode: 401 } => ("unauthorized", false),
            RingApiException { StatusCode: 403 } => ("forbidden", false),
            RingApiException { StatusCode: 404 } => ("device_not_found", false),
            RingApiException { StatusCode: 406 or 415 } => ("ring_configuration", false),
            RingApiException { StatusCode: 422 } => ("corrupt_recording", false),
            RingApiException { StatusCode: { } status } => ($"ring_{status}", false),
            HttpRequestException => ("network", true),
            TaskCanceledException => ("timeout", true),
            _ => ("fetch_failed", true),
        };

        if (retryable)
        {
            await ScheduleRetryOrUnavailableAsync(media, reason, cancellationToken);
        }
        else
        {
            await MarkUnavailableAsync(media, reason, cancellationToken);
        }
    }

    private async Task ScheduleRetryOrUnavailableAsync(
        IncidentMedia media, string reason, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var delay = RetryDelays[Math.Min(Math.Max(media.AttemptCount - 1, 0), RetryDelays.Length - 1)];
        var next = now + delay;
        media.UnavailableReason = reason;
        media.UpdatedAt = now;
        if (next > media.DeadlineAt)
        {
            media.Status = IncidentMediaStatus.Unavailable;
            media.NextAttemptAt = media.DeadlineAt;
            _logger.LogInformation(
                "Vault media unavailable (kind={Kind}, reason={Reason}, attempts={Attempts}).",
                media.Kind, reason, media.AttemptCount);
        }
        else
        {
            media.Status = IncidentMediaStatus.Pending;
            media.NextAttemptAt = next;
            _logger.LogInformation(
                "Vault media pending (kind={Kind}, reason={Reason}, attempts={Attempts}).",
                media.Kind, reason, media.AttemptCount);
        }
        await _store.SaveChangesAsync(cancellationToken);
    }

    private async Task MarkUnavailableAsync(
        IncidentMedia media, string reason, CancellationToken cancellationToken)
    {
        media.Status = IncidentMediaStatus.Unavailable;
        media.UnavailableReason = reason;
        media.UpdatedAt = _clock.UtcNow;
        await _store.SaveChangesAsync(cancellationToken);
        _logger.LogInformation(
            "Vault media unavailable (kind={Kind}, reason={Reason}, attempts={Attempts}).",
            media.Kind, reason, media.AttemptCount);
    }
}

/// <summary>Ring returned more bytes than the configured Vault cap.</summary>
public sealed class RingMediaTooLargeException : Exception
{
    public RingMediaTooLargeException() : base("Ring media exceeded the configured size cap.") { }
}

/// <summary>Ring returned a content type Watchdog does not store for this kind.</summary>
public sealed class RingMediaContentTypeException : Exception
{
    public RingMediaContentTypeException() : base("Ring media content type is not supported.") { }
}
