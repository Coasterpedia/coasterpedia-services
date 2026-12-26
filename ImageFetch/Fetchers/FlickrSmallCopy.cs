using CoasterpediaServices.ImageFetch.Clients.Flickr;
using NetVips;

namespace CoasterpediaServices.ImageFetch.Fetchers;

/// <summary>
/// Spots the 1024px copy Flickr sends in place of an original.
///
/// Since December 2026 an original's URL needs a signature that only the photo's owner can
/// get. Without one Flickr answers 200 with the 1024px rendition, while getSizes still gives
/// the original's true size, so comparing the two is the only sign. Flickr support confirmed
/// this is deliberate and that they won't exempt us.
/// </summary>
internal static class FlickrSmallCopy
{
    // Rounding, not a real difference, below this.
    private const double Tolerance = 0.95;

    public static (int Width, int Height)? SizeOf(byte[] bytes)
    {
        try
        {
            using var image = Image.NewFromBuffer(bytes);
            return (image.Width, image.Height);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <returns>
    /// The original's size as the photo is displayed, or null when the bytes are the size
    /// Flickr promised. A copy is already the right way up, so it must not be turned again.
    /// </returns>
    public static (int Width, int Height)? FullSizeIfSmaller(byte[] bytes, FlickrSize promised)
    {
        if (promised is not { Width: > 0, Height: > 0 } || SizeOf(bytes) is not { } held)
        {
            return null;
        }

        if (Math.Max(held.Width, held.Height) >= Math.Max(promised.Width, promised.Height) * Tolerance)
        {
            return null;
        }

        // "Original" is listed as stored, before Flickr's own rotation.
        var turned = held.Width > held.Height != promised.Width > promised.Height && held.Width != held.Height;
        return turned ? (promised.Height, promised.Width) : (promised.Width, promised.Height);
    }
}
