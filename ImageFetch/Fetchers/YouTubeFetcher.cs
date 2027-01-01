using CoasterpediaServices.ImageFetch.Clients.YouTube;
using CoasterpediaServices.ImageFetch.Provenance;
using Microsoft.Extensions.Logging;

namespace CoasterpediaServices.ImageFetch.Fetchers;

/// <summary>
/// Reads a video's licence and credit for a still the uploader took from it. There are never any
/// bytes: <see cref="FetchResult.ImageRefused"/> is always set. A video that isn't Creative Commons,
/// or whose licence can't be read, fails the fetch, so the wizard can't publish its still as CC BY.
/// </summary>
public class YouTubeFetcher : ISourceFetcher
{
    private readonly IYouTubeClient _youTubeClient;
    private readonly ILogger<YouTubeFetcher> _logger;

    public YouTubeFetcher(IYouTubeClient youTubeClient, ILogger<YouTubeFetcher> logger)
    {
        _youTubeClient = youTubeClient;
        _logger = logger;
    }

    public bool CanHandle(Uri uri) => YouTubeUrlParser.IsYouTube(uri);

    public async Task<FetchResult> FetchAsync(Uri uri, CancellationToken cancellationToken)
    {
        var (videoId, watchUrl) = YouTubeUrlParser.Parse(uri)
            ?? throw new ImageFetchException(400, "That link isn't to a YouTube video. Link to the video the image came from.");

        var video = await GetVideoAsync(videoId, cancellationToken)
            ?? throw new ImageFetchException(404,
                "We can't see that video on YouTube, so we can't check its licence. It may be private or deleted.");

        switch (video.Status?.License)
        {
            case YouTubeStatus.CreativeCommons:
                break;
            case YouTubeStatus.Standard:
                throw new ImageFetchException(422,
                    "That video isn't under a Creative Commons licence, so we can't use images from it. " +
                    "You can ask the channel to change the video's licence on YouTube, or use a different photo.");
            default:
                _logger.LogWarning("YouTube gave licence {License} for video {VideoId}", video.Status?.License, videoId);
                throw new ImageFetchException(422, "YouTube didn't tell us the licence for that video, so we can't use images from it.");
        }

        var provenance = ProvenanceBuilder.Build(SourceRegistry.YouTube, "cc-by-3.0", watchUrl);

        return new FetchResult
        {
            Bytes = [],
            ContentType = "application/octet-stream",
            SuggestedFileName = $"{videoId}.jpg",
            Title = string.IsNullOrWhiteSpace(video.Snippet?.Title) ? videoId : video.Snippet.Title,
            Author = video.Snippet?.ChannelTitle,
            SourceUrl = watchUrl,
            Source = provenance.Source,
            License = provenance.License,
            Cards = provenance.Cards,
            ImageRefused = true
        };
    }

    private async Task<YouTubeVideo?> GetVideoAsync(string videoId, CancellationToken cancellationToken)
    {
        try
        {
            return (await _youTubeClient.GetVideosAsync(videoId, cancellationToken)).Items?.FirstOrDefault();
        }
        // A missing or refused key, a spent quota, or YouTube being down or slow.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not read YouTube video {VideoId}", videoId);
            throw new ImageFetchException(502, "We couldn't check that video's licence on YouTube. Try again later.");
        }
    }
}
