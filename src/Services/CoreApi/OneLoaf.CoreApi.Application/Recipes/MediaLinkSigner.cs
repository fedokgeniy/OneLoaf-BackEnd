using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OneLoaf.CoreApi.Application.Recipes;

/// <summary>
/// Signs links to a media file for a player: a video element cannot send the bearer token, so it gets a link that
/// names the file and its expiry and carries their HMAC. The key lives in the memory of the service, so a restart
/// ends the links issued before it.
/// </summary>
public sealed class MediaLinkSigner
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    /// <summary>Signature of a link to the media item that expires at the given Unix time.</summary>
    public string Sign(Guid mediaId, long expiresUnixSeconds) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(Payload(mediaId, expiresUnixSeconds))));

    /// <summary>The signature belongs to this media item and expiry, and the link has not expired.</summary>
    public bool IsValid(Guid mediaId, long expiresUnixSeconds, string? signature, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(signature) || now.ToUnixTimeSeconds() > expiresUnixSeconds)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(mediaId, expiresUnixSeconds)), Encoding.ASCII.GetBytes(signature));
    }

    private static string Payload(Guid mediaId, long expiresUnixSeconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{mediaId:N}.{expiresUnixSeconds}");
}
