using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using OneLoaf.CoreApi.Application.History;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>Photo storage settings (<c>Storage__Provider</c>, <c>Storage__PhotosPath</c>, <c>Storage__S3Bucket</c>, ...).</summary>
public sealed class PhotoStorageOptions : IValidatableObject
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Storage";

    /// <summary>Provider value: files in a directory (a Docker volume).</summary>
    public const string Local = "local";

    /// <summary>Provider value: objects in an Amazon S3 bucket.</summary>
    public const string S3 = "s3";

    /// <summary>Where the photos live: <c>local</c> (default) or <c>s3</c>.</summary>
    [Required]
    public string Provider { get; set; } = Local;

    /// <summary>Directory of the photo files for the local provider.</summary>
    [Required]
    public string PhotosPath { get; set; } = "/data/photos";

    /// <summary>Bucket for the S3 provider.</summary>
    public string? S3Bucket { get; set; }

    /// <summary>Region of the bucket, for example <c>us-east-1</c>; empty takes it from the environment of the service.</summary>
    public string? S3Region { get; set; }

    /// <summary>Optional key prefix inside the bucket, for example <c>photos/</c>.</summary>
    public string? S3Prefix { get; set; }

    /// <summary>
    /// Endpoint of an S3-compatible store (MinIO in development); empty for Amazon S3. No credentials are configured
    /// here: the SDK takes them from its default chain, in production the IAM role of the instance.
    /// </summary>
    public string? S3ServiceUrl { get; set; }

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.Equals(Provider, Local, StringComparison.OrdinalIgnoreCase) && !string.Equals(Provider, S3, StringComparison.OrdinalIgnoreCase))
        {
            yield return new ValidationResult($"Storage provider must be '{Local}' or '{S3}'.", [nameof(Provider)]);
        }

        if (string.Equals(Provider, S3, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(S3Bucket))
        {
            yield return new ValidationResult("Storage__S3Bucket is required for the s3 provider.", [nameof(S3Bucket)]);
        }
    }
}

/// <summary>Photo files on the local file system (mounted volume). Keys are relative paths built by the service.</summary>
public sealed class LocalPhotoStorage(IOptions<PhotoStorageOptions> options) : IPhotoStorage
{
    /// <inheritdoc />
    public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(file, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        return Task.FromResult<Stream?>(File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null);
    }

    /// <inheritdoc />
    public Task<Uri?> GetTemporaryUrlAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);

    /// <inheritdoc />
    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    // Keys come from the service (ids and a known extension), but the path is still checked to stay inside the root.
    private string PathOf(string key)
    {
        var root = Path.GetFullPath(options.Value.PhotosPath);
        var path = Path.GetFullPath(Path.Combine(root, key));
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new InvalidOperationException("Invalid photo key.");
    }
}
