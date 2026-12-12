namespace OneLoaf.Web.Shared.Contracts.Core;

/// <summary>A photo or a video of a recipe stage. <see cref="Kind"/> is <c>photo</c> or <c>video</c>.</summary>
public sealed record StageMediaDto(Guid Id, string Kind, string ContentType, string? Caption, string Url, DateTimeOffset CreatedAt)
{
    /// <summary>The item is a video; otherwise a photo.</summary>
    public bool IsVideo => Kind == "video";
}

/// <summary><c>POST /stage-media/{id}/link</c>: a link a player opens without the bearer token.</summary>
public sealed record StageMediaLinkDto(string Url, DateTimeOffset ExpiresAt);
