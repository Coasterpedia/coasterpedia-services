using Refit;

namespace CoasterpediaServices.ImageFetch.Clients.YouTube;

public interface IYouTubeClient
{
    /// <summary>One quota unit of the 10,000 a day.</summary>
    [Get("/youtube/v3/videos?part=snippet,status")]
    Task<YouTubeVideosResponse> GetVideosAsync([AliasAs("id")] string videoId, CancellationToken cancellationToken);
}
