using Microsoft.AspNetCore.Components.Forms;

namespace OneLoaf.Web.Shared.Ui;

/// <summary>Reads a photo chosen in the browser; a photo over the limit of the Core API is first reduced by the browser.</summary>
public static class BrowserPhoto
{
    private const int ReducedSide = 2048;

    /// <summary>Returns the photo, or null when it stays over <paramref name="maxBytes"/> or cannot be read.</summary>
    public static async Task<PhotoFile?> ReadAsync(IBrowserFile file, long maxBytes)
    {
        var name = file.Name;
        if (file.Size > maxBytes)
        {
            file = await file.RequestImageFileAsync("image/jpeg", ReducedSide, ReducedSide);
            name = Path.ChangeExtension(name, ".jpg");
            if (file.Size == 0 || file.Size > maxBytes)
            {
                return null;
            }
        }

        using var buffer = new MemoryStream();
        try
        {
            await using var stream = file.OpenReadStream(maxBytes);
            await stream.CopyToAsync(buffer);
        }
        catch (IOException)
        {
            return null;
        }

        return new PhotoFile(buffer.ToArray(), name, file.ContentType);
    }
}
