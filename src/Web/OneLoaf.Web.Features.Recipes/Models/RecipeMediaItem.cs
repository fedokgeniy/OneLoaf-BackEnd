namespace OneLoaf.Web.Features.Recipes.Models;

/// <summary>
/// One picture of the recipe page: the photo of the loaf (<see cref="MediaId"/> is null) or a photo or video of a stage.
/// </summary>
/// <param name="MediaId">Id of the stage media; null for the photo of the recipe.</param>
/// <param name="IsVideo">The item is a video.</param>
/// <param name="Label">What it shows, for the accessible name and the viewer heading.</param>
/// <param name="Src">Loaded image; null for a video and while a photo is loading.</param>
public sealed record RecipeMediaItem(Guid? MediaId, bool IsVideo, string Label, string? Src);
