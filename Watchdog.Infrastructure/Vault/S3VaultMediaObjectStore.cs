using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Watchdog.Core.Vault;

namespace Watchdog.Infrastructure.Vault;

/// <summary>
/// S3-compatible private object storage for Vault media (AWS S3 or
/// Cloudflare R2 via custom endpoint). Server-side only: no public ACLs, no
/// pre-signed URLs are ever generated, so reads always go through the
/// authenticated household endpoint. Bucket must stay private; see
/// docs/production/vault-object-storage.md.
/// </summary>
public sealed class S3VaultMediaObjectStore : IVaultMediaObjectStore, IDisposable
{
    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly bool _ownsClient;

    public S3VaultMediaObjectStore(VaultObjectStorageOptions options)
        : this(CreateClient(options), options.Bucket!.Trim(), ownsClient: true)
    {
    }

    internal S3VaultMediaObjectStore(IAmazonS3 s3, string bucket, bool ownsClient = false)
    {
        _s3 = s3;
        _bucket = bucket;
        _ownsClient = ownsClient;
    }

    public bool IsConfigured => true;

    private static IAmazonS3 CreateClient(VaultObjectStorageOptions options)
    {
        options.Validate();
        var config = new AmazonS3Config
        {
            ForcePathStyle = options.ForcePathStyle,
        };
        if (!string.IsNullOrWhiteSpace(options.Endpoint))
        {
            // Cloudflare R2: https://<account-id>.r2.cloudflarestorage.com
            config.ServiceURL = options.Endpoint.Trim();
            config.AuthenticationRegion =
                string.IsNullOrWhiteSpace(options.Region) ? "auto" : options.Region.Trim();
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region!.Trim());
        }
        var credentials = new BasicAWSCredentials(
            options.AccessKeyId!.Trim(), options.SecretAccessKey!.Trim());
        return new AmazonS3Client(credentials, config);
    }

    public async Task PutAsync(
        string key, ReadOnlyMemory<byte> data, string? contentType,
        string? sha256, CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(data.ToArray(), writable: false);
        var request = new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = stream,
            ContentType = contentType ?? "application/octet-stream",
            // Private by default; never set a public ACL. Server-side
            // encryption is left to the bucket default (SSE-S3 on AWS,
            // always-on at rest on R2) so R2 compatibility is not broken
            // by AWS-only headers.
            AutoCloseStream = false,
        };
        if (!string.IsNullOrWhiteSpace(sha256))
        {
            request.Metadata.Add("sha256", sha256);
        }
        await _s3.PutObjectAsync(request, cancellationToken);
    }

    public async Task<VaultMediaReadResult> OpenReadAsync(
        string key, VaultMediaRange? range,
        CancellationToken cancellationToken = default)
    {
        var request = new GetObjectRequest
        {
            BucketName = _bucket,
            Key = key,
        };
        if (range is not null)
        {
            request.ByteRange = range.End is { } end
                ? new ByteRange(range.Start, end)
                : new ByteRange(range.Start, long.MaxValue);
        }
        var response = await _s3.GetObjectAsync(request, cancellationToken);
        long? total = null;
        if (!string.IsNullOrWhiteSpace(response.ContentRange)
            && response.ContentRange.Contains('/'))
        {
            var tail = response.ContentRange.Split('/')[^1];
            if (long.TryParse(tail, out var parsed))
            {
                total = parsed;
            }
        }
        total ??= range is null ? response.ContentLength : null;
        return new VaultMediaReadResult
        {
            MediaId = Guid.Empty,
            GroupId = Guid.Empty,
            ContentType = response.Headers.ContentType,
            FileName = null,
            TotalLength = total,
            Length = response.ContentLength,
            Range = range,
            Stream = response.ResponseStream,
        };
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        // S3/R2 DeleteObject is idempotent for missing keys.
        await _s3.DeleteObjectAsync(
            new DeleteObjectRequest { BucketName = _bucket, Key = key },
            cancellationToken);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _s3.Dispose();
        }
    }
}
