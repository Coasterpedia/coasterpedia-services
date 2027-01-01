using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace CoasterpediaServices.ImageFetch.Fetchers;

public static partial class YouTubeUrlParser
{
    private static readonly string[] VideoPaths = ["shorts", "live", "embed", "v"];

    public static bool IsYouTube(Uri uri) =>
        uri.Host is "youtu.be" or "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com";

    /// <summary>The video's watch page without share tracking, or null when the link isn't to a video.
    /// A start time is kept, so a patroller can find the frame a still came from.</summary>
    public static (string VideoId, string WatchUrl)? Parse(Uri uri)
    {
        if (!IsYouTube(uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = QueryHelpers.ParseQuery(uri.Query);
        var id = uri.Host == "youtu.be" ? segments.FirstOrDefault()
            : segments is ["watch"] ? query.GetValueOrDefault("v").FirstOrDefault()
            : segments.Length > 1 && VideoPaths.Contains(segments[0]) ? segments[1]
            : null;
        if (id == null || !VideoId().IsMatch(id))
        {
            return null;
        }

        var start = query.GetValueOrDefault("t").FirstOrDefault() ?? "";
        return (id, $"https://www.youtube.com/watch?v={id}{(StartTime().IsMatch(start) ? $"&t={start}" : "")}");
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z")]
    private static partial Regex VideoId();

    [GeneratedRegex(@"\A(?=[0-9])([0-9]+h)?([0-9]+m)?([0-9]+s?)?\z")]
    private static partial Regex StartTime();
}
