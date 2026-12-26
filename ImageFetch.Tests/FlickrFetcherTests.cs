using System.Net;
using System.Text.Json;
using CoasterpediaServices.ImageFetch.Clients.Flickr;
using CoasterpediaServices.ImageFetch.Fetchers;
using CoasterpediaServices.ImageFetch.Options;
using Microsoft.Extensions.Logging.Abstractions;
using NetVips;
using Xunit;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace CoasterpediaServices.ImageFetch.Tests;

public class FlickrFetcherTests
{
    private static readonly Uri Photo = new("https://www.flickr.com/photos/someone/6822160326/");

    // A picture whose top half is white, so a turn shows.
    private static byte[] Jpeg(int width, int height)
    {
        using var top = Image.Black(width, height / 2) + 255;
        using var bottom = Image.Black(width, height - height / 2);
        using var whole = top.Join(bottom, Enums.Direction.Vertical).Cast(Enums.BandFormat.Uchar);
        return whole.WriteToBuffer(".jpg");
    }

    private static bool WhiteOnTop(byte[] bytes)
    {
        using var image = Image.NewFromBuffer(bytes);
        return image.Getpoint(image.Width / 2, 5)[0] > 128;
    }

    private static FlickrSizes Sizes(int width, int height) => new(
    [
        new FlickrSize("Large", "https://live.staticflickr.com/1/6822160326_a_b.jpg", 1024, 768),
        new FlickrSize("Original", "https://live.staticflickr.com/1/6822160326_b_o.jpg", width, height)
    ]);

    private static Task<FetchResult> Fetch(byte[] served, FlickrPhotoSizesEnvelope sizes, int rotation = 0)
    {
        var client = new FakeFlickr(sizes, rotation);
        var options = MsOptions.Create(new FlickrConfig { ApiKey = "test" });
        var fetcher = new FlickrFetcher(client, options, new HttpClient(new Serves(served)),
            new FlickrLicenseCache(client, options), NullLogger<FlickrFetcher>.Instance);
        return fetcher.FetchAsync(Photo, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_small_copy_sent_as_the_original_is_reported_with_the_true_size()
    {
        var result = await Fetch(Jpeg(1024, 768), new("ok", null, Sizes(3648, 2736)));

        Assert.Equal((1024, 768), (result.Width, result.Height));
        Assert.Equal((3648, 2736), (result.FullWidth, result.FullHeight));
        Assert.False(result.ImageRefused);
    }

    [Fact]
    public async Task The_page_is_given_by_name_and_by_account_number()
    {
        var result = await Fetch(Jpeg(1024, 768), new("ok", null, Sizes(1024, 768)));

        Assert.Equal(Photo.ToString(), result.SourceUrl);
        Assert.Equal("https://www.flickr.com/photos/1@N04/6822160326/", result.SourceUrlAlias);
    }

    [Fact]
    public async Task A_real_original_is_not_reported_as_small()
    {
        var result = await Fetch(Jpeg(3648, 2736), new("ok", null, Sizes(3648, 2736)));

        Assert.Equal((3648, 2736), (result.Width, result.Height));
        Assert.Null(result.FullWidth);
        Assert.Null(result.FullHeight);
    }

    [Fact]
    public async Task A_small_copy_is_already_the_right_way_up_so_it_is_not_turned_again()
    {
        var copy = await Fetch(Jpeg(1024, 768), new("ok", null, Sizes(3648, 2736)), rotation: 180);
        Assert.True(WhiteOnTop(copy.Bytes));

        var original = await Fetch(Jpeg(3648, 2736), new("ok", null, Sizes(3648, 2736)), rotation: 180);
        Assert.False(WhiteOnTop(original.Bytes));
    }

    [Fact]
    public async Task The_true_size_is_given_the_way_the_photo_is_displayed()
    {
        // Stored on its side, displayed upright.
        var result = await Fetch(Jpeg(768, 1024), new("ok", null, Sizes(3648, 2736)), rotation: 90);

        Assert.Equal((2736, 3648), (result.FullWidth, result.FullHeight));
    }

    [Fact]
    public async Task A_refused_photo_still_brings_its_licence_and_credit()
    {
        var refused = new FlickrPhotoSizesEnvelope("fail",
            "This API key can only access the calling user's own photos", null, FlickrPhotoSizesEnvelope.OwnPhotosOnly);

        var result = await Fetch([], refused);

        Assert.True(result.ImageRefused);
        Assert.Empty(result.Bytes);
        Assert.Equal("cc-by-2.0", result.License);
        Assert.Equal("Jeremy Thompson", result.Author);
        Assert.Equal("Flickr", result.Source);
        Assert.NotEmpty(result.Cards);
    }

    [Fact]
    public async Task Any_other_Flickr_error_still_fails_the_fetch()
    {
        var error = await Assert.ThrowsAsync<ImageFetchException>(
            () => Fetch([], new FlickrPhotoSizesEnvelope("fail", "Photo not found", null, 1)));

        Assert.Equal(502, error.StatusCode);
    }

    [Fact]
    public void Flickrs_error_code_is_read_from_its_reply()
    {
        var reply = JsonSerializer.Deserialize("""{"stat":"fail","code":3,"message":"This API key can only access the calling user's own photos"}""",
            FlickrJsonContext.Default.FlickrPhotoSizesEnvelope);

        Assert.Equal(FlickrPhotoSizesEnvelope.OwnPhotosOnly, reply!.Code);
    }

    private sealed class Serves(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    private sealed class FakeFlickr(FlickrPhotoSizesEnvelope sizes, int rotation) : IFlickrClient
    {
        public Task<FlickrPhotoInfoEnvelope> GetPhotoInfoAsync(string apiKey, string photoId) =>
            Task.FromResult(new FlickrPhotoInfoEnvelope("ok", null, new FlickrPhoto(
                "4", new FlickrOwner("1@N04", "Roller Coaster Philosophy", "Jeremy Thompson"),
                new FlickrContent("Islands of Adventure 165"), null, new FlickrDates("2012-03-01 11:39:02"),
                new FlickrUrls([new FlickrUrl("photopage", Photo.ToString())]), null, rotation)));

        public Task<FlickrPhotoSizesEnvelope> GetPhotoSizesAsync(string apiKey, string photoId) => Task.FromResult(sizes);

        public Task<FlickrLicensesEnvelope> GetLicensesAsync(string apiKey) =>
            Task.FromResult(new FlickrLicensesEnvelope("ok", null, new FlickrLicenseList([new FlickrLicenseEntry(4, "CC BY 2.0")])));

        public Task<FlickrPhotosetPhotosEnvelope> GetPhotosetPhotosAsync(
            string apiKey, string photosetId, int perPage, int page, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
