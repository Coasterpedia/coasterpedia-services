using System.Net;
using CoasterpediaServices.ArchiveBot.Links;
using CoasterpediaServices.ArchiveBot.Options;
using Xunit;

namespace CoasterpediaServices.ArchiveBot.Tests;

public class ArchiveLinkJobTests
{
    private static readonly TimeSpan Recheck = LinkStates.RecheckInterval;

    private readonly JobHarness _h = new();

    // Runs the job again after the recheck interval, as later edits would.
    private async Task<string> RewriteOnDays(string wikitext, int checks)
    {
        for (var i = 0; i < checks; i++)
        {
            if (i > 0)
            {
                _h.Time.Advance(Recheck);
            }

            wikitext = await _h.Rewrite(wikitext);
        }

        return wikitext;
    }

    // The reference itself

    [Fact]
    public async Task Text_around_the_citation_is_kept()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20150320101010");

        var output = await _h.Rewrite("A.<ref>See {{cite web|url=https://live.example/a|title=A}}, p. 4.</ref>");

        Assert.StartsWith("A.<ref>See {{cite web|url=https://live.example/a|title=A|archive-url=", output);
        Assert.EndsWith("}}, p. 4.</ref>", output);
    }

    [Fact]
    public async Task Other_templates_in_the_reference_are_kept()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20150320101010");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/a|title=A}} and {{cite book|title=Other}}</ref>");

        Assert.EndsWith("}} and {{cite book|title=Other}}</ref>", output);
    }

    [Fact]
    public async Task A_back_reference_is_untouched()
    {
        Assert.Equal("A.<ref name=\"a\" /> end", await _h.Rewrite("A.<ref name=\"a\" /> end"));
    }

    [Fact]
    public async Task An_ignored_site_is_untouched()
    {
        const string page = "A.<ref>{{cite web|url=https://paywall.example/a|title=A}}</ref>";
        Assert.Equal(page, await _h.Rewrite(page));
        Assert.Empty(_h.Sites.Requests);
    }

    [Fact]
    public async Task A_second_pass_changes_nothing()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Sites.Answer("https://live.example/c", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20150320101010");

        var once = await _h.Rewrite(string.Join("\n",
            "A.<ref>See {{cite web|url=https://live.example/a|title=A|access-date=26 March 2015}}, p. 4.</ref>",
            "B.<ref>{{cite web|url=https://live.example/c|title=C}}</ref>"));

        Assert.Equal(once, await _h.Rewrite(once));
    }

    // Choosing a snapshot

    [Fact]
    public async Task The_snapshot_is_the_last_one_on_or_before_the_access_date()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20140101000000", "20150326180000", "20190101000000");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/a|title=A|access-date=26 March 2015}}</ref>");

        Assert.Contains("archive-url=https://web.archive.org/web/20150326180000/https://live.example/a|archive-date=2015-03-26", output);
    }

    [Fact]
    public async Task Without_an_earlier_snapshot_the_first_one_after_the_access_date_is_used()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20160501000000", "20190101000000");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/a|title=A|access-date=2015-03-26}}</ref>");

        Assert.Contains("/web/20160501000000/", output);
    }

    [Fact]
    public async Task With_only_a_publication_date_the_first_snapshot_after_it_is_used()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20120101000000", "20180605000000", "20230101000000");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/a|title=A|date=1 June 2018}}</ref>");

        Assert.Contains("/web/20180605000000/", output);
    }

    [Fact]
    public async Task Without_dates_the_latest_snapshot_is_used()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        _h.Wayback.Captured("https://live.example/a", "20120101000000", "20230101000000");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/a|title=A}}</ref>");

        Assert.Contains("/web/20230101000000/", output);
    }

    [Fact]
    public async Task Only_successful_captures_are_asked_for()
    {
        _h.Sites.Answer("https://live.example/a", HttpStatusCode.OK);
        await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/a|title=A}}</ref>");

        Assert.All(_h.Wayback.Calls, c => Assert.Equal("statuscode:20[036]", c.Filter));
    }

    // Saving to the Wayback Machine

    [Fact]
    public async Task A_live_link_without_a_snapshot_is_saved()
    {
        _h.Sites.Answer("https://live.example/c", HttpStatusCode.OK);

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://live.example/c|title=C}}</ref>");

        Assert.Equal(["https://live.example/c"], _h.Archive.Saved);
        Assert.Contains($"archive-url=https://web.archive.org/web/{FakeArchive.SavedAt}/https://live.example/c|archive-date=2026-10-24", output);
    }

    [Fact]
    public async Task A_link_excluded_from_the_Wayback_Machine_is_not_saved()
    {
        _h.Sites.Answer("https://excluded.example/a", HttpStatusCode.OK);
        _h.Wayback.Excluded("https://excluded.example/a");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://excluded.example/a|title=A}}</ref>");

        Assert.Empty(_h.Archive.Saved);
        Assert.DoesNotContain("archive-url", output);
        Assert.DoesNotContain("url-status", output);
    }

    [Fact]
    public async Task A_link_on_a_site_closed_to_search_gets_its_playback_capture()
    {
        _h.Sites.Answer("https://www.theguardian.com/a", HttpStatusCode.OK);
        _h.Wayback.Restricted("www.theguardian.com");
        _h.Playback.Captured("https://www.theguardian.com/a", "20241225200006");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://www.theguardian.com/a|title=A|access-date=2024-08-03}}</ref>");

        Assert.Empty(_h.Archive.Saved);
        Assert.Contains("archive-url=https://web.archive.org/web/20241225200006/https://www.theguardian.com/a", output);
    }

    [Fact]
    public async Task A_link_on_a_site_closed_to_search_with_no_capture_is_saved()
    {
        _h.Sites.Answer("https://www.theguardian.com/a", HttpStatusCode.OK);
        _h.Wayback.Restricted("www.theguardian.com");

        await _h.Rewrite("A.<ref>{{cite web|url=https://www.theguardian.com/a|title=A}}</ref>");

        Assert.Equal(["https://www.theguardian.com/a"], _h.Archive.Saved);
    }

    [Fact]
    public async Task A_link_on_a_host_whose_captures_keep_failing_is_not_saved()
    {
        _h.Archive.Failing("www.flickr.com");
        var refs = string.Concat(Enumerable.Range(1, ArchiveBotConfig.HostFailuresBeforePause + 2).Select(i =>
        {
            _h.Sites.Answer($"https://www.flickr.com/photos/a/{i}/", HttpStatusCode.OK);
            return $"<ref>{{{{cite web|url=https://www.flickr.com/photos/a/{i}/|title={i}}}}}</ref>";
        }));

        await _h.Rewrite("A." + refs);

        Assert.Equal(ArchiveBotConfig.HostFailuresBeforePause, _h.Archive.Saved.Count);
    }

    [Fact]
    public async Task A_link_blocking_the_bot_is_still_saved()
    {
        _h.Sites.Answer("https://blocked.example/a", HttpStatusCode.Forbidden);
        await _h.Rewrite("A.<ref>{{cite web|url=https://blocked.example/a|title=A}}</ref>");

        Assert.Equal(["https://blocked.example/a"], _h.Archive.Saved);
    }

    [Fact]
    public async Task A_failing_link_is_not_saved()
    {
        _h.Sites.Answer("https://dead.example/gone", HttpStatusCode.NotFound);
        await RewriteOnDays("A.<ref>{{cite web|url=https://dead.example/gone|title=A}}</ref>", 3);

        Assert.Empty(_h.Archive.Saved);
    }

    [Fact]
    public async Task A_page_redirecting_to_the_home_page_is_not_saved_or_given_its_archive()
    {
        _h.Sites.Answer("https://soft.example/article", HttpStatusCode.OK, "https://soft.example/");
        _h.Wayback.Captured("https://soft.example/", "20240101000000");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://soft.example/article|title=A}}</ref>");

        Assert.Empty(_h.Archive.Saved);
        Assert.DoesNotContain("archive-url", output);
        Assert.DoesNotContain(_h.Wayback.Calls, c => c.Url == "https://soft.example/");
    }

    [Fact]
    public async Task A_page_redirecting_to_a_landing_page_gets_its_own_archive_and_dies_on_the_third_check()
    {
        const string url = "https://www.cedarpoint.com/play/rides/top-thrill-dragster";
        _h.Sites.Answer(url, HttpStatusCode.OK, "https://www.sixflags.com/cedarpoint");
        _h.Wayback.Captured(url, "20190601000000", "20250101000000");
        _h.Wayback.Captured("https://www.sixflags.com/cedarpoint", "20260101000000");
        const string page = "A.<ref>{{cite web|url=" + url + "|title=Top Thrill Dragster|access-date=2019-07-01}}</ref>";

        var first = await _h.Rewrite(page);
        Assert.Contains("archive-url=https://web.archive.org/web/20190601000000/" + url, first);
        Assert.DoesNotContain("url-status", first);

        var third = await RewriteOnDays(first, 3);
        Assert.Contains("url-status=dead", third);
        Assert.DoesNotContain("Dead link", third);
        Assert.Empty(_h.Archive.Saved);
        Assert.DoesNotContain(_h.Wayback.Calls, c => c.Url.Contains("sixflags.com"));
    }

    // Uri.ToString() unescapes, and a space ends the link in wikitext (Fun House (Ramona Park), Nov 2026).
    [Fact]
    public async Task A_saved_archive_keeps_the_link_escaped()
    {
        _h.Sites.Answer("https://spaces.example/The%20Ledger/1939.pdf", HttpStatusCode.OK);

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://spaces.example/The%20Ledger/1939.pdf|title=C}}</ref>");

        Assert.Equal(["https://spaces.example/The%20Ledger/1939.pdf"], _h.Archive.Saved);
        Assert.Contains($"archive-url=https://web.archive.org/web/{FakeArchive.SavedAt}/https://spaces.example/The%20Ledger/1939.pdf|", output);
    }

    [Fact]
    public async Task A_moved_page_keeps_its_new_address_escaped()
    {
        _h.Sites.Answer("https://moved.example/old", HttpStatusCode.OK, "https://moved.example/The%20New");

        await _h.Rewrite("A.<ref>{{cite web|url=https://moved.example/old|title=A}}</ref>");

        Assert.Contains(_h.Wayback.Calls, c => c.Url == "https://moved.example/The%20New");
        Assert.Equal(["https://moved.example/The%20New"], _h.Archive.Saved);
    }

    [Fact]
    public async Task A_moved_page_uses_its_new_address()
    {
        _h.Sites.Answer("https://moved.example/old", HttpStatusCode.OK, "https://moved.example/new");

        await _h.Rewrite("A.<ref>{{cite web|url=https://moved.example/old|title=A}}</ref>");

        Assert.Contains(_h.Wayback.Calls, c => c.Url == "https://moved.example/new");
        Assert.Equal(["https://moved.example/new"], _h.Archive.Saved);
    }

    [Fact]
    public async Task An_ignored_redirect_saves_the_cited_address()
    {
        _h.Sites.Answer("https://www.facebook.com/park/posts/1", HttpStatusCode.OK, "https://www.facebook.com/login/?next=x");

        await _h.Rewrite("A.<ref>{{cite web|url=https://www.facebook.com/park/posts/1|title=A}}</ref>");

        Assert.Equal(["https://www.facebook.com/park/posts/1"], _h.Archive.Saved);
    }

    // The status of a link. The citation template reads |url-status= only beside |archive-url=, and flags the
    // page when it stands alone (Fun House (Ramona Park), Nov 2026), so without an archive {{Dead link}} says it.

    [Fact]
    public async Task A_live_link_that_could_not_be_archived_gets_no_status()
    {
        _h.Sites.Answer("https://www.loc.gov/resource/a/", HttpStatusCode.OK);
        _h.Archive.Failing("www.loc.gov");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://www.loc.gov/resource/a/|title=A}}</ref>");

        Assert.Equal("A.<ref>{{cite web|url=https://www.loc.gov/resource/a/|title=A}}</ref>", output);
    }

    [Fact]
    public async Task An_unknown_link_without_an_archive_gets_no_status()
    {
        _h.Sites.Answer("https://blocked.example/a", HttpStatusCode.Forbidden);
        _h.Archive.Failing("blocked.example");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://blocked.example/a|title=A}}</ref>");

        Assert.DoesNotContain("url-status", output);
    }

    [Fact]
    public async Task An_unknown_link_with_an_archive_is_called_live()
    {
        _h.Sites.Answer("https://blocked.example/a", HttpStatusCode.Forbidden);
        _h.Wayback.Captured("https://blocked.example/a", "20250101000000");

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://blocked.example/a|title=A}}</ref>");

        Assert.Contains("archive-url=https://web.archive.org/web/20250101000000/https://blocked.example/a", output);
        Assert.Contains("url-status=live", output);
    }

    [Fact]
    public async Task A_status_without_an_archive_that_still_holds_is_left_alone()
    {
        // Clearing these from every page is its own decision, not something a run does on the way past.
        _h.Sites.Answer("https://excluded.example/a", HttpStatusCode.OK);
        _h.Wayback.Excluded("https://excluded.example/a");
        const string page = "A.<ref>{{cite web|url=https://excluded.example/a|title=A|url-status=live}}</ref>";

        Assert.Equal(page, await _h.Rewrite(page));
    }

    [Fact]
    public async Task A_status_without_an_archive_comes_off_when_the_link_dies()
    {
        _h.Sites.Answer("https://dead.example/gone", HttpStatusCode.NotFound);

        var output = await RewriteOnDays("A.<ref>{{cite web|url=https://dead.example/gone|title=A|url-status=live}}</ref>", 3);

        Assert.Equal("A.<ref>{{cite web|url=https://dead.example/gone|title=A}}{{Dead link}}</ref>", output);
    }

    // Live and dead, over time

    [Fact]
    public async Task A_404_is_marked_dead_only_on_its_third_check()
    {
        _h.Sites.Answer("https://dead.example/gone", HttpStatusCode.NotFound);
        const string page = "A.<ref>{{cite web|url=https://dead.example/gone|title=A}}</ref>";

        var afterTwo = await RewriteOnDays(page, 2);
        Assert.DoesNotContain("url-status=dead", afterTwo);
        Assert.DoesNotContain("Dead link", afterTwo);

        _h.Time.Advance(Recheck);
        var afterThree = await _h.Rewrite(afterTwo);
        Assert.Contains("|title=A}}{{Dead link}}</ref>", afterThree);
    }

    [Fact]
    public async Task Editing_again_within_three_days_does_not_count_as_another_check()
    {
        _h.Sites.Answer("https://dead.example/gone", HttpStatusCode.NotFound);
        var page = "A.<ref>{{cite web|url=https://dead.example/gone|title=A}}</ref>";

        for (var i = 0; i < 5; i++)
        {
            page = await _h.Rewrite(page);
            _h.Time.Advance(TimeSpan.FromHours(12));
        }

        Assert.Single(_h.Sites.Requests);
        Assert.DoesNotContain("Dead link", page);
    }

    [Fact]
    public async Task A_link_that_fails_now_and_then_never_goes_dead()
    {
        const string url = "https://flaky.example/news";
        var page = $"A.<ref>{{{{cite web|url={url}|title=A}}}}</ref>";
        var answers = new[] { HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK };
        _h.Wayback.Captured(url, "20250101000000");

        foreach (var answer in answers)
        {
            _h.Sites.Answer(url, answer);
            page = await _h.Rewrite(page);
            Assert.DoesNotContain("url-status=dead", page);
            _h.Time.Advance(TimeSpan.FromDays(7));
        }
    }

    [Fact]
    public async Task One_success_brings_a_dead_link_back()
    {
        _h.Sites.Answer("https://back.example/x", HttpStatusCode.OK);
        await _h.Links.Save("https://back.example/x", new LinkState(LinkHealth.Dead, 3, _h.Time.Now.AddDays(-3), null));

        var output = await _h.Rewrite("A.<ref>Quote. {{cite web|url=https://back.example/x|title=A|url-status=dead}}{{dead link|date=May 2024}} More.</ref>");

        Assert.StartsWith("A.<ref>Quote. {{cite web", output);
        Assert.EndsWith("}} More.</ref>", output);
        Assert.Contains("url-status=live", output);
        Assert.DoesNotContain("ead link", output);
    }

    [Fact]
    public async Task A_dead_link_back_without_an_archive_loses_its_status()
    {
        _h.Sites.Answer("https://excluded.example/x", HttpStatusCode.OK);
        _h.Wayback.Excluded("https://excluded.example/x");
        await _h.Links.Save("https://excluded.example/x", new LinkState(LinkHealth.Dead, 3, _h.Time.Now.AddDays(-3), null));

        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://excluded.example/x|title=A|url-status=dead}}{{Dead link}}</ref>");

        Assert.Equal("A.<ref>{{cite web|url=https://excluded.example/x|title=A}}</ref>", output);
    }

    [Fact]
    public async Task A_link_already_marked_dead_stays_marked_until_the_checks_decide()
    {
        // What the one-check version left behind. One more failure must not undo it, and nor may an unknown.
        _h.Sites.Answer("https://dead.example/gone", HttpStatusCode.NotFound);
        const string page = "A.<ref>{{cite web|url=https://dead.example/gone|title=A|url-status=dead}}{{Dead link}}</ref>";

        Assert.Equal(page, await _h.Rewrite(page));
    }

    [Fact]
    public async Task A_site_marked_dead_by_hand_is_never_fetched()
    {
        var output = await _h.Rewrite("A.<ref>{{cite web|url=https://closed.example/a|title=A}}</ref>");

        Assert.Empty(_h.Sites.Requests);
        Assert.Empty(_h.Archive.Saved);
        Assert.Contains("|title=A}}{{Dead link}}", output);
    }

    [Fact]
    public async Task A_link_cited_on_many_pages_is_fetched_once()
    {
        _h.Sites.Answer("https://park.example/", HttpStatusCode.OK);
        _h.Wayback.Captured("https://park.example/", "20250101000000");

        await _h.Rewrite("A.<ref>{{cite web|url=https://park.example/|title=Park}}</ref>");
        await _h.Rewrite("B.<ref>{{cite news|url=https://park.example/|title=Park home}}</ref>");

        Assert.Single(_h.Sites.Requests);
    }

    // When a run that no edit scheduled may touch the page

    private static readonly DateTimeOffset Now = new(2026, 11, 5, 21, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_page_edited_minutes_ago_is_left_alone() =>
        Assert.True(ArchiveLinkJob.EditedTooRecently(new DateTime(2026, 11, 5, 21, 17, 21, DateTimeKind.Utc), Now));

    [Fact]
    public void A_page_edited_more_than_the_delay_ago_is_checked() =>
        Assert.False(ArchiveLinkJob.EditedTooRecently(Now.UtcDateTime - ArchiveBotConfig.Delay - TimeSpan.FromMinutes(1), Now));

    [Fact]
    public void A_page_edited_exactly_the_delay_ago_is_checked() =>
        Assert.False(ArchiveLinkJob.EditedTooRecently(Now.UtcDateTime - ArchiveBotConfig.Delay, Now));

    [Fact]
    public void An_unspecified_timestamp_is_read_as_UTC() =>
        Assert.True(ArchiveLinkJob.EditedTooRecently(new DateTime(2026, 11, 5, 21, 17, 21, DateTimeKind.Unspecified), Now));

    [Fact]
    public void A_page_without_a_revision_time_is_not_held_back() =>
        Assert.False(ArchiveLinkJob.EditedTooRecently(null, Now));
}
