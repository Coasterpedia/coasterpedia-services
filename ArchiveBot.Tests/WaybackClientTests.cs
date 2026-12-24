using System.Net;
using System.Text;
using System.Web;
using CoasterpediaServices.ArchiveBot.Clients.Wayback;
using Microsoft.Extensions.Logging.Abstractions;
using Refit;
using Xunit;

namespace CoasterpediaServices.ArchiveBot.Tests;

public class WaybackClientTests
{
    private sealed class Capture(string body, HttpStatusCode status, (string Name, string Value)? header) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            var response = new HttpResponseMessage(status)
            {
                RequestMessage = request,
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            if (header is var (name, value))
            {
                response.Headers.Add(name, value);
            }

            return Task.FromResult(response);
        }
    }

    private static (IWaybackClient Client, Capture Handler) Client(string body, HttpStatusCode status = HttpStatusCode.OK,
        (string Name, string Value)? header = null)
    {
        var handler = new Capture(body, status, header);
        var client = RestService.ForGenerated<IWaybackClient>(new HttpClient(handler) { BaseAddress = new Uri("https://web.archive.org") },
            RefitSettings.ForJsonContext(WaybackJsonContext.Default));
        return (client, handler);
    }

    [Fact]
    public async Task The_query_is_what_the_CDX_server_expects()
    {
        var (client, handler) = Client("""[["timestamp"],["20151127042738"]]""");

        var snapshot = await client.FindSnapshot("https://www.coaster101.com/a?b=1&c=2", new DateTime(2016, 1, 1), null);

        var request = handler.Requests[0];
        var query = HttpUtility.ParseQueryString(request.Query);
        Assert.Equal("/cdx/search/cdx", request.AbsolutePath);
        Assert.Equal("https://www.coaster101.com/a?b=1&c=2", query["url"]);
        Assert.Equal("20160101235959", query["to"]);
        Assert.Null(query["from"]);
        Assert.Equal("-1", query["limit"]);
        Assert.Equal("statuscode:20[036]", query["filter"]);
        Assert.Equal("json", query["output"]);
        Assert.Equal("timestamp", query["fl"]);

        Assert.Equal("https://web.archive.org/web/20151127042738/https://www.coaster101.com/a?b=1&c=2", snapshot!.Url);
        Assert.Equal(new DateTime(2015, 11, 27, 4, 27, 38), snapshot.Captured);
    }

    [Fact]
    public async Task No_captures_is_no_snapshot()
    {
        var (client, handler) = Client("[]");

        Assert.Null(await client.FindSnapshot("https://example.com/", new DateTime(2016, 1, 1), null));
        // Before, then after.
        Assert.Equal(2, handler.Requests.Count);
    }

    private static PacedWaybackClient Paced(IWaybackClient client, FakePlayback? playback = null) =>
        new(client, (playback ?? new FakePlayback()).Client(), NullLogger<PacedWaybackClient>.Instance, TimeSpan.Zero, TimeSpan.Zero);

    [Fact]
    public async Task An_excluded_site_has_no_snapshot()
    {
        var (client, handler) = Client("", HttpStatusCode.Forbidden,
            ("x-archive-wayback-runtime-error", "AdministrativeAccessControlException: Blocked Site Error"));
        var paced = Paced(client);

        Assert.Null(await paced.FindSnapshot("https://excluded.example/", new DateTime(2016, 1, 1), null));
        Assert.True(paced.IsExcluded("https://excluded.example/"));
        // The second search, for a capture after the access date, isn't sent.
        Assert.Single(handler.Requests);
    }

    private const string Restricted = """
        <!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 3.2 Final//EN">
        <title>403 Forbidden</title>
        <h1>Forbidden</h1>
        <p>This type of CDX query requires authorization.</p>
        """;

    [Fact]
    public async Task A_site_closed_to_search_is_found_through_playback()
    {
        var (client, handler) = Client(Restricted, HttpStatusCode.Forbidden);
        var playback = new FakePlayback();
        playback.Captured("https://www.theguardian.com/media/2001/jan/18/broadcasting7", "20241225200006");
        var paced = Paced(client, playback);

        var snapshot = await paced.FindSnapshot("https://www.theguardian.com/media/2001/jan/18/broadcasting7", new DateTime(2024, 8, 3), null);

        Assert.Equal("https://web.archive.org/web/20241225200006/https://www.theguardian.com/media/2001/jan/18/broadcasting7", snapshot!.Url);
        Assert.False(paced.IsExcluded("https://www.theguardian.com/media/2001/jan/18/broadcasting7"));
        Assert.Single(handler.Requests);
        Assert.Equal("/web/20240803235959id_/https://www.theguardian.com/media/2001/jan/18/broadcasting7", playback.Requests[0].PathAndQuery);
        Assert.Equal(2, playback.Requests.Count);

        // The rest of the site goes straight to playback.
        await paced.FindSnapshot("https://www.theguardian.com/uk", null, null);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_redirect_capture_from_playback_is_no_snapshot()
    {
        var (client, _) = Client(Restricted, HttpStatusCode.Forbidden);
        var playback = new FakePlayback();
        playback.Captured("https://closed.example/a", "20200101000000", redirect: true);

        Assert.Null(await Paced(client, playback).FindSnapshot("https://closed.example/a", null, null));
    }

    [Fact]
    public async Task No_capture_in_playback_is_no_snapshot()
    {
        var (client, _) = Client(Restricted, HttpStatusCode.Forbidden);

        Assert.Null(await Paced(client).FindSnapshot("https://closed.example/a", null, null));
    }

    [Fact]
    public async Task Any_other_403_fails_the_job()
    {
        var (client, _) = Client("", HttpStatusCode.Forbidden);

        await Assert.ThrowsAsync<ApiException>(() => Paced(client).FindSnapshot("https://example.com/", null, null));
    }

    [Fact]
    public async Task A_rate_limited_search_fails_the_job()
    {
        var (client, _) = Client("", HttpStatusCode.TooManyRequests);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Paced(client).FindSnapshot("https://example.com/", null, null));
    }
}
