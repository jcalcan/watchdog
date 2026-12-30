using Watchdog.Core.Domain;

namespace Watchdog.Core.Vault;

/// <summary>
/// S3-compatible Vault media storage configuration. Disabled by default:
/// staging keeps using PostgreSQL bytea until Juan explicitly configures a
/// private bucket. Credentials are read from the environment by the caller
/// and are never logged or returned to clients.
/// </summary>
public sealed class VaultObjectStorageOptions
{
    /// <summary>"database" (default) or "s3" (AWS S3 / Cloudflare R2).</summary>
    public string? Provider { get; set; }
    public string? Bucket { get; set; }
    /// <summary>Custom endpoint, e.g. https://&lt;account&gt;.r2.cloudflarestorage.com for R2. Empty for AWS S3.</summary>
    public string? Endpoint { get; set; }
    /// <summary>AWS region, or "auto" for Cloudflare R2.</summary>
    public string? Region { get; set; }
    public string? AccessKeyId { get; set; }
    public string? SecretAccessKey { get; set; }
    /// <summary>Key prefix inside the bucket. Default "vault".</summary>
    public string? Prefix { get; set; }
    public bool ForcePathStyle { get; set; }

    public bool IsS3 =>
        string.Equals(Provider?.Trim(), "s3", StringComparison.OrdinalIgnoreCase);

    public string NormalizedPrefix =>
        string.IsNullOrWhiteSpace(Prefix) ? "vault" : Prefix.Trim().Trim('/');

    /// <summary>Fail closed on partial/unknown config; never silently fall back.</summary>
    public void Validate()
    {
        var provider = Provider?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(provider) || provider == "database")
        {
            return;
        }
        if (provider != "s3")
        {
            throw new InvalidOperationException(
                "VAULT_STORAGE_PROVIDER must be 'database' or 's3'.");
        }
        if (string.IsNullOrWhiteSpace(Bucket)
            || string.IsNullOrWhiteSpace(AccessKeyId)
            || string.IsNullOrWhiteSpace(SecretAccessKey)
            || (string.IsNullOrWhiteSpace(Endpoint) && string.IsNullOrWhiteSpace(Region)))
        {
            throw new InvalidOperationException(
                "VAULT_STORAGE_PROVIDER=s3 requires VAULT_S3_BUCKET, " +
                "VAULT_S3_ACCESS_KEY_ID, VAULT_S3_SECRET_ACCESS_KEY, and " +
                "VAULT_S3_ENDPOINT (R2) or VAULT_S3_REGION (AWS S3).");
        }
        if (!string.IsNullOrWhiteSpace(Endpoint)
            && !Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var uri)
            || (!string.IsNullOrWhiteSpace(Endpoint)
                && Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var parsed)
                && parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("VAULT_S3_ENDPOINT must be an https URL.");
        }
    }
}

/// <summary>Byte range for a media read. End is inclusive when set.</summary>
public sealed record VaultMediaRange(long Start, long? End);

/// <summary>One opened media stream. Caller owns and disposes the stream.</summary>
public sealed class VaultMediaReadResult : IAsyncDisposable, IDisposable
{
    public required Guid MediaId { get; init; }
    public required Guid GroupId { get; init; }
    public required string? ContentType { get; init; }
    public required string? FileName { get; init; }
    /// <summary>Total object size when known.</summary>
    public required long? TotalLength { get; init; }
    /// <summary>Bytes in this stream (range length when ranged).</summary>
    public required long? Length { get; init; }
    public VaultMediaRange? Range { get; init; }
    public required Stream Stream { get; init; }

    public void Dispose() => Stream.Dispose();
    public async ValueTask DisposeAsync() => await Stream.DisposeAsync();
}

/// <summary>
/// Private object storage for Vault snapshot/clip bytes. Server-side only:
/// implementations never return public or pre-signed URLs, so every read
/// still passes the authenticated household check in the API layer.
/// </summary>
public interface IVaultMediaObjectStore
{
    bool IsConfigured { get; }

    Task PutAsync(
        string key, ReadOnlyMemory<byte> data, string? contentType,
        string? sha256, CancellationToken cancellationToken = default);

    /// <summary>Opens a full or ranged read. Throws if the object is missing.</summary>
    Task<VaultMediaReadResult> OpenReadAsync(
        string key, VaultMediaRange? range,
        CancellationToken cancellationToken = default);

    /// <summary>Idempotent: deleting a missing object succeeds.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>Deterministic private keys; retries/backfill overwrite the same object.</summary>
public static class VaultMediaObjectKey
{
    public static string For(
        string prefix, Guid householdId, Guid groupId, Guid mediaId, MediaKind kind)
    {
        var ext = kind == MediaKind.Snapshot ? "jpg" : "mp4";
        var clean = string.IsNullOrWhiteSpace(prefix) ? "vault" : prefix.Trim().Trim('/');
        return $"{clean}/{householdId:N}/{groupId:N}/{mediaId:N}-{kind.ToString().ToLowerInvariant()}.{ext}";
    }
}

/// <summary>Used when object storage is not configured; database bytea is the store.</summary>
public sealed class DisabledVaultMediaObjectStore : IVaultMediaObjectStore
{
    public bool IsConfigured => false;

    public Task PutAsync(
        string key, ReadOnlyMemory<byte> data, string? contentType,
        string? sha256, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Vault object storage is not configured.");

    public Task<VaultMediaReadResult> OpenReadAsync(
        string key, VaultMediaRange? range,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Vault object storage is not configured.");

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
