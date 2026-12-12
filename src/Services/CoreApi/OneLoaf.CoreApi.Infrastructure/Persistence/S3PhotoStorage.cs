using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using OneLoaf.CoreApi.Application.History;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>
/// Photo files as objects of an Amazon S3 bucket (a managed service: no volume to back up, the files survive the
/// server). The key is the one the service builds (owner, kind, id), under an optional prefix. The bucket is private;
/// photos are still served through the API, which checks who may see them.
/// </summary>
public sealed class S3PhotoStorage(IAmazonS3 s3, IOptions<PhotoStorageOptions> options) : IPhotoStorage
{
    private readonly string _bucket = options.Value.S3Bucket ?? throw new InvalidOperationException("Storage__S3Bucket is not set.");
    private readonly string _prefix = NormalizePrefix(options.Value.S3Prefix);

    /// <inheritdoc />
    public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = KeyOf(key),
            InputStream = content,
            AutoCloseStream = false,
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await s3.GetObjectAsync(_bucket, KeyOf(key), cancellationToken);

            // A photo is at most a few megabytes: it is read into memory so the connection to S3 is released at once.
            var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            return buffer;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = KeyOf(key),
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime),
        });
        return new Uri(url);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        s3.DeleteObjectAsync(_bucket, KeyOf(key), cancellationToken);

    /// <summary>The object key of a photo key: the prefix and the key with forward slashes.</summary>
    internal string KeyOf(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var normalized = key.Replace('\\', '/').TrimStart('/');
        return normalized.Split('/').Contains("..")
            ? throw new InvalidOperationException("Invalid photo key.")
            : _prefix + normalized;
    }

    private static string NormalizePrefix(string? prefix) =>
        string.IsNullOrWhiteSpace(prefix) ? string.Empty : prefix.Trim().Trim('/') + "/";
}
