using System.Net;
using System.Text;
using System.Text.Json;
using CoasterpediaServices.ImageFetch.Clients.YouTube;
using CoasterpediaServices.ImageFetch.Fetchers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CoasterpediaServices.ImageFetch.Tests;

public class YouTubeFetcherTests
{
    private const string Watch = "https://www.youtube.com/watch?v=5FD5DlFpvhM";

    private static YouTubeVideosResponse Video(string? license) =>
        new([new YouTubeVideo("5FD5DlFpvhM", new YouTubeSnippet("Soaky Mountain Waterpark", "Canobie Coaster"), new YouTubeStatus(license))]);

    private static Task<FetchResult> Fetch(Func<YouTubeVideosResponse> answer, string url = Watch) =>
        new YouTubeFetcher(new FakeYouTube(answer), NullLogger<YouTubeFetcher>.Instance)
            .FetchAsync(new Uri(url), TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_Creative_Commons_video_gives_its_licence_credit_and_card_but_no_image()
    {
        var result = await Fetch(() => Video("creativeCommon"));

        Assert.Equal("cc-by-3.0", result.License);
        Assert.Equal("Canobie Coaster", result.Author);
        Assert.Equal("Soaky Mountain Waterpark", result.Title);
        Assert.Equal("YouTube (CC BY)", result.Source);
        Assert.Equal(Watch, result.SourceUrl);
        Assert.Equal(["{{YouTube image creative commons|https://www.youtube.com/watch?v{{=}}5FD5DlFpvhM}}"], result.Cards);
        Assert.True(result.ImageRefused);
        Assert.Empty(result.Bytes);
    }

    [Theory]
    [InlineData("youtube", "isn't under a Creative Commons licence")]
    [InlineData(null, "didn't tell us the licence")]
    [InlineData("somethingNew", "didn't tell us the licence")]
    public async Task Any_other_licence_is_refused(string? license, string says)
    {
        var error = await Assert.ThrowsAsync<ImageFetchException>(() => Fetch(() => Video(license)));

        Assert.Equal(422, error.StatusCode);
        Assert.Contains(says, error.Message);
    }

    [Fact]
    public async Task A_private_or_deleted_video_is_refused()
    {
        foreach (var items in new List<YouTubeVideo>?[] { [], null })
        {
            var error = await Assert.ThrowsAsync<ImageFetchException>(() => Fetch(() => new YouTubeVideosResponse(items)));
            Assert.Equal(404, error.StatusCode);
        }
    }

    [Fact]
    public async Task A_failed_check_is_never_taken_as_a_yes()
    {
        var error = await Assert.ThrowsAsync<ImageFetchException>(
            () => Fetch(() => throw new HttpRequestException("down", null, HttpStatusCode.ServiceUnavailable)));

        Assert.Equal(502, error.StatusCode);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=5FD5DlFpvhM", "")]
    [InlineData("https://youtube.com/watch?feature=shared&v=5FD5DlFpvhM", "")]
    [InlineData("https://m.youtube.com/watch?v=5FD5DlFpvhM&t=28s&pp=0gcJCfMIAYcqIYzv", "&t=28s")]
    [InlineData("https://youtu.be/5FD5DlFpvhM?si=KMMXk0bAq1kAOtVC&t=90", "&t=90")]
    [InlineData("https://www.youtube.com/watch?v=5FD5DlFpvhM&t=1m2s", "&t=1m2s")]
    [InlineData("https://www.youtube.com/watch?v=5FD5DlFpvhM&t=%7D%7D", "")]
    [InlineData("https://www.youtube.com/shorts/5FD5DlFpvhM", "")]
    [InlineData("https://www.youtube.com/live/5FD5DlFpvhM?si=x", "")]
    [InlineData("https://www.youtube.com/embed/5FD5DlFpvhM", "")]
    public async Task Every_form_of_link_becomes_the_watch_page(string url, string time)
    {
        Assert.Equal(Watch + time, (await Fetch(() => Video("creativeCommon"), url)).SourceUrl);
    }

    [Theory]
    [InlineData("https://www.youtube.com/@CanobieCoaster")]
    [InlineData("https://www.youtube.com/playlist?list=PL123")]
    [InlineData("https://www.youtube.com/watch")]
    [InlineData("https://youtu.be/")]
    [InlineData("https://youtu.be/tooshort")]
    public async Task A_link_to_something_else_on_YouTube_is_refused(string url)
    {
        var error = await Assert.ThrowsAsync<ImageFetchException>(() => Fetch(() => Video("creativeCommon"), url));

        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public void The_licence_is_read_from_YouTubes_reply()
    {
        var reply = JsonSerializer.Deserialize("""
            {"kind":"youtube#videoListResponse","items":[{"kind":"youtube#video","id":"5FD5DlFpvhM",
             "snippet":{"publishedAt":"2024-01-01T00:00:00Z","title":"Soaky","channelTitle":"Canobie Coaster"},
             "status":{"uploadStatus":"processed","privacyStatus":"public","license":"creativeCommon","embeddable":true}}]}
            """, YouTubeJsonContext.Default.YouTubeVideosResponse);

        var video = Assert.Single(reply!.Items!);
        Assert.Equal(YouTubeStatus.CreativeCommons, video.Status!.License);
        Assert.Equal("Canobie Coaster", video.Snippet!.ChannelTitle);
    }

    [Fact]
    public async Task The_question_goes_to_YouTube_with_the_key_in_a_header()
    {
        HttpRequestMessage? asked = null;
        var result = await FetchThroughService("secret", request =>
        {
            asked = request;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"items":[{"id":"5FD5DlFpvhM","status":{"license":"creativeCommon"}}]}""",
                    Encoding.UTF8, "application/json")
            };
        });

        Assert.Equal("cc-by-3.0", result.License);
        Assert.Equal("https://www.googleapis.com/youtube/v3/videos?part=snippet,status&id=5FD5DlFpvhM",
            Uri.UnescapeDataString(asked!.RequestUri!.ToString()));
        Assert.Equal("secret", Assert.Single(asked.Headers.GetValues("X-Goog-Api-Key")));
    }

    [Fact]
    public async Task Without_a_key_the_service_starts_and_refuses_stills()
    {
        var asked = 0;
        var error = await Assert.ThrowsAsync<ImageFetchException>(
            () => FetchThroughService(null, _ => { asked++; return new HttpResponseMessage(HttpStatusCode.Forbidden); }));

        Assert.Equal((502, 1), (error.StatusCode, asked));
    }

    [Fact]
    public async Task A_timeout_is_refused_like_any_other_failure()
    {
        var asked = 0;
        var error = await Assert.ThrowsAsync<ImageFetchException>(
            () => FetchThroughService("secret", _ => { asked++; throw new TaskCanceledException("timed out"); }));

        Assert.Equal((502, 1), (error.StatusCode, asked));
    }

    // The whole path the controller takes, with only the network replaced.
    private static async Task<FetchResult> FetchThroughService(string? key, Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CommonsConfig:AccessToken"] = "x", ["GeographConfig:ApiKey"] = "x",
            ["FlickrConfig:ApiKey"] = "x", ["WikimapiaConfig:ApiKey"] = "x", ["YouTubeConfig:ApiKey"] = key
        }).Build();
        var collection = new ServiceCollection().AddLogging();
        collection.AddSingleton<IHttpMessageHandlerBuilderFilter>(new NoNetwork(answer));
        await using var services = collection.AddImageFetch(configuration).BuildServiceProvider();
        return await services.GetRequiredService<ImageFetchDispatcher>().FetchAsync(Watch, TestContext.Current.CancellationToken);
    }

    // Runs after every client has set up its own handler. Refit sets one, so a default is not enough.
    private sealed class NoNetwork(Func<HttpRequestMessage, HttpResponseMessage> answer) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            builder.PrimaryHandler = new Answers(answer);
        };
    }

    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }

    private sealed class FakeYouTube(Func<YouTubeVideosResponse> answer) : IYouTubeClient
    {
        public Task<YouTubeVideosResponse> GetVideosAsync(string videoId, CancellationToken cancellationToken) =>
            Task.FromResult(answer());
    }
}
