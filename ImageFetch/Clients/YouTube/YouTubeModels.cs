namespace CoasterpediaServices.ImageFetch.Clients.YouTube;

// A private, deleted or made-up video is not an error: YouTube answers 200 with no items.
public record YouTubeVideosResponse(List<YouTubeVideo>? Items);

public record YouTubeVideo(string Id, YouTubeSnippet? Snippet, YouTubeStatus? Status);

public record YouTubeSnippet(string? Title, string? ChannelTitle);

/// <param name="License"><c>creativeCommon</c> (CC BY 3.0) or <c>youtube</c> (the standard licence).</param>
public record YouTubeStatus(string? License)
{
    public const string CreativeCommons = "creativeCommon";
    public const string Standard = "youtube";
}
