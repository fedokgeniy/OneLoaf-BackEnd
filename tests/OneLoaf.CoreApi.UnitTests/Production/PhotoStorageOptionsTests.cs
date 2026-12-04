using System.ComponentModel.DataAnnotations;
using OneLoaf.CoreApi.Infrastructure.Persistence;

namespace OneLoaf.CoreApi.UnitTests.Production;

public sealed class PhotoStorageOptionsTests
{
    [Fact]
    public void Validate_LocalByDefault_IsValid() => Assert.Empty(Errors(new PhotoStorageOptions()));

    [Fact]
    public void Validate_S3WithoutBucket_NamesTheMissingSetting()
    {
        var error = Assert.Single(Errors(new PhotoStorageOptions { Provider = PhotoStorageOptions.S3 }));

        Assert.Contains("Storage__S3Bucket", error.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(Errors(new PhotoStorageOptions { Provider = "S3", S3Bucket = "oneloaf-photos" }));
    }

    [Fact]
    public void Validate_UnknownProvider_IsRejected() =>
        Assert.Single(Errors(new PhotoStorageOptions { Provider = "ftp" }));

    private static List<ValidationResult> Errors(PhotoStorageOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }
}
