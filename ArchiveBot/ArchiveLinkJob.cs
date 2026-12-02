using System.Globalization;
using System.Text.RegularExpressions;
using CoasterpediaServices.ArchiveBot.Clients.Archive;
using CoasterpediaServices.ArchiveBot.Clients.Wayback;
using CoasterpediaServices.ArchiveBot.Links;
using CoasterpediaServices.ArchiveBot.Options;
using CoasterpediaServices.ArchiveBot.Sweep;
using CoasterpediaServices.Common.Wiki;
using Hangfire;
using MarketAlly.IronWiki.Analysis;
using MarketAlly.IronWiki.Nodes;
using MarketAlly.IronWiki.Parsing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WikiClientLibrary.Pages;
using static CoasterpediaServices.ArchiveBot.ArgumentUtilities;

namespace CoasterpediaServices.ArchiveBot;

public partial class ArchiveLinkJob
{
    private static readonly string[] CitationDateFormats =
        ["yyyy-MM-dd", "d MMMM yyyy", "d MMM yyyy", "MMMM d, yyyy", "MMM d, yyyy", "yyyy-MM", "MMMM yyyy", "MMM yyyy", "yyyy"];

    private readonly WikiSiteAccessor _siteAccessor;
    private readonly PacedWaybackClient _waybackClient;
    private readonly PacedArchiveClient _archiveClient;
    private readonly LinkChecker _linkChecker;
    private readonly BotConfigProvider _botConfigProvider;
    private readonly IPageCheckStore _pageChecks;
    private readonly TimeProvider _time;
    private readonly ILogger<ArchiveLinkJob> _logger;
    private readonly ArchiveBotConfig _archiveBotConfig;

    public ArchiveLinkJob(WikiSiteAccessor siteAccessor, PacedWaybackClient waybackClient, PacedArchiveClient archiveClient, LinkChecker linkChecker,
        BotConfigProvider botConfigProvider, IPageCheckStore pageChecks, TimeProvider time, ILogger<ArchiveLinkJob> logger,
        IOptions<ArchiveBotConfig> archiveBotConfig)
    {
        _siteAccessor = siteAccessor;
        _waybackClient = waybackClient;
        _archiveClient = archiveClient;
        _linkChecker = linkChecker;
        _botConfigProvider = botConfigProvider;
        _pageChecks = pageChecks;
        _time = time;
        _logger = logger;
        _archiveBotConfig = archiveBotConfig.Value;
    }

    // Jobs scheduled before the revision ID was passed in still name this overload.
    [Queue(ArchiveBotConfig.ArchiveQueue)]
    public Task Run(string pageName) => Run(pageName, null);

    // The same run, queued by ArchiveSweepJob behind every edit-triggered one.
    [Queue(ArchiveBotConfig.SweepQueue)]
    public Task RunFromSweep(string pageName) => Run(pageName, null);

    [Queue(ArchiveBotConfig.ArchiveQueue)]
    public async Task Run(string pageName, long? revisionId)
    {
        var site = await _siteAccessor.GetCoasterpedia(_archiveBotConfig.BotUsername, _archiveBotConfig.BotPassword);

        var page = new WikiPage(site, pageName);
        await page.RefreshAsync(PageQueryOptions.FetchContent | PageQueryOptions.ResolveRedirects);
        // A later edit scheduled its own run, which covers this one.
        if (revisionId != null && page.LastRevisionId != revisionId)
        {
            _logger.LogInformation("{PageName} has been edited since revision {RevisionId}, skipping", pageName, revisionId);
            return;
        }

        if (page.Content == null)
        {
            _logger.LogInformation("{PageName} does not exist, skipping", pageName);
            return;
        }

        // A sweep run would otherwise save over someone still writing the page: its first citation puts it at the
        // front of the sweep (Nov 2026). The run that edit scheduled covers it, and leaving it unchecked keeps it due.
        if (revisionId == null && EditedTooRecently(page.LastRevision?.TimeStamp, _time.GetUtcNow()))
        {
            _logger.LogInformation("{PageName} was edited within {Delay}, skipping", pageName, ArchiveBotConfig.Delay);
            return;
        }

        var botConfig = await _botConfigProvider.Get(site);
        var result = await RewriteReferences(page.Content, botConfig);
        if (result.Content == page.Content)
        {
            _logger.LogInformation("No references edited");
        }
        else
        {
            var summary = result.Changes.Summary();
            _logger.LogInformation("Saving page: {Summary}", summary);
            await page.EditAsync(new WikiPageEditOptions
            {
                Content = result.Content,
                Summary = summary,
                Bot = true
            });
        }

        // Only once the page is through: a run that fails is retried, so its check hasn't happened.
        await _pageChecks.MarkChecked(page.Id, _time.GetUtcNow());
    }

    // Checks and archives every citation on the page, returning the new wikitext and what changed. Saves
    // to the Wayback Machine as it goes, but never edits the wiki.
    public async Task<RewriteResult> RewriteReferences(string content, BotConfig botConfig)
    {
        var parser = new WikitextParser();
        var analyzer = new DocumentAnalyzer();
        var document = await parser.ParseAsync(content);
        var metadata = analyzer.Analyze(document);
        _logger.LogInformation("Found {ReferencesCount} references", metadata.References.Count);

        var newContent = content;
        var changes = new CitationChanges();
        foreach (var reference in metadata.References)
        {
            var referenceMetadata = await parser.ParseAsync(reference.Content);
            var citationTemplate = referenceMetadata.EnumerateDescendants<Template>().FirstOrDefault();
            if (citationTemplate?.Name == null || !botConfig.CitationTemplates.Contains(citationTemplate.Name.ToString().Trim().ToLower()))
            {
                _logger.LogInformation("Citation invalid, skipping {CitationTemplate}", citationTemplate);
                continue;
            }

            // The reference can hold text and other templates around the citation; only the citation is rewritten.
            var originalTemplate = citationTemplate.ToString();
            if (!reference.Content.Contains(originalTemplate))
            {
                _logger.LogWarning("Citation {CitationTemplate} did not round-trip, skipping", citationTemplate);
                continue;
            }

            var url = citationTemplate.Arguments.FirstOrDefault(x => x.Name?.ToString().ToLower() == "url")?.Value.ToString().Trim();
            if (url == null)
            {
                _logger.LogInformation("Skipping reference {CitationTemplate}, no URL in citation", citationTemplate);
                continue;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                _logger.LogInformation("Skipping reference {CitationTemplate}, URL invalid", citationTemplate);
                continue;
            }

            var siteRule = botConfig.SiteRule(uri.Host);
            var ignoreRedirect = "IgnoreRedirect".Equals(siteRule, StringComparison.OrdinalIgnoreCase);
            var statusOverride = ignoreRedirect ? null : siteRule;

            if (statusOverride?.ToLower() is "ignore")
            {
                _logger.LogInformation("Skipping reference {CitationTemplate}, URL set to ignore", citationTemplate);
                continue;
            }

            _logger.LogInformation("Processing reference {CitationTemplate}", citationTemplate);

            var oldArchiveFormat = citationTemplate.Arguments.FirstOrDefault(x => x.Name?.ToString().Trim().ToLower() == "archiveurl");
            if (oldArchiveFormat != null)
            {
                citationTemplate.Arguments.Remove(oldArchiveFormat);
                UpdateArgument(citationTemplate, "archive-url", oldArchiveFormat.Value.ToString());
            }

            var oldArchiveDateFormat = citationTemplate.Arguments.FirstOrDefault(x => x.Name?.ToString().Trim().ToLower() == "archivedate");
            if (oldArchiveDateFormat != null)
            {
                citationTemplate.Arguments.Remove(oldArchiveDateFormat);
                UpdateArgument(citationTemplate, "archive-date", oldArchiveDateFormat.Value.ToString());
            }

            var urlStatus = citationTemplate.Arguments.FirstOrDefault(x => x.Name?.ToString().ToLower() == "url-status")?.Value.ToString().Trim();
            var hasArchive = !string.IsNullOrWhiteSpace(citationTemplate.Arguments.FirstOrDefault(x => x.Name?.ToString().Trim().ToLower() == "archive-url")
                ?.Value.ToString().Trim());
            var hadArchive = hasArchive;
            // A manual status stands in for the check, and is treated as dead: nothing is saved or followed.
            var link = statusOverride == null ? await _linkChecker.Check(uri, ignoreRedirect) : null;
            bool? available = link?.Health switch
            {
                null or LinkHealth.Dead => false,
                LinkHealth.Alive => true,
                _ => null
            };
            // Unknown has never failed, so it can still be saved; dying failed its last check.
            var savable = link?.Health is LinkHealth.Alive or LinkHealth.Unknown;

            // Only a live link keeps its redirect: one landing on a home or landing page is a failure.
            // Every Uri leaves as AbsoluteUri: ToString() unescapes, and a space ends a link in wikitext.
            var redirectTarget = ignoreRedirect || link?.RedirectTarget == null ? null : new Uri(link.RedirectTarget).AbsoluteUri;

            if (!hasArchive)
            {
                _logger.LogInformation("Reference does not currently contain archive link, checking web archive");
                var accessDate = ParseCitationDate(GetArgument(citationTemplate, "access-date") ?? GetArgument(citationTemplate, "accessdate"));
                var publishDate = ParseCitationDate(GetArgument(citationTemplate, "date"));
                var snapshot = await _waybackClient.FindSnapshot(url, accessDate, publishDate);

                if (snapshot == null && redirectTarget != null)
                {
                    _logger.LogInformation("Checking web archive for redirect link");
                    snapshot = await _waybackClient.FindSnapshot(redirectTarget, accessDate, publishDate);
                }

                if (snapshot != null)
                {
                    _logger.LogInformation("Archive found, updating reference");
                    UpdateArgument(citationTemplate, "archive-url", snapshot.Url);
                    UpdateArgument(citationTemplate, "archive-date", snapshot.Captured.ToString("yyyy-MM-dd"));
                    hasArchive = true;
                }
                else if (statusOverride != null)
                {
                    _logger.LogInformation("Archive not found and manual status set, skipping archive");
                }
                else if (!savable)
                {
                    // Saving now would capture the error or the page it redirects to, not the cited page.
                    _logger.LogInformation("Archive not found and URL is failing, not saving");
                }
                else if (_waybackClient.IsExcluded(redirectTarget ?? url))
                {
                    _logger.LogInformation("Archive not found and URL is excluded from the Wayback Machine, not saving");
                }
                else if (_archiveClient.PausedUntil(redirectTarget ?? url) is { } until)
                {
                    _logger.LogInformation("Archive not found and saves to this host are paused until {Until}, not saving", until);
                }
                else
                {
                    _logger.LogInformation("Archive not found, saving page");
                    var capture = await _archiveClient.SavePage(redirectTarget ?? url);

                    if (capture.Snapshot is { } location)
                    {
                        _logger.LogInformation("Saving page successful, updating reference");
                        UpdateArgument(citationTemplate, "archive-url", location.AbsoluteUri);
                        UpdateArgument(citationTemplate, "archive-date", _time.GetUtcNow().ToString("yyyy-MM-dd"));
                        hasArchive = true;
                    }
                    else
                    {
                        _logger.LogInformation("Saving page failed with {Reason}", capture.Reason);
                    }
                }
            }

            string? newStatus = null;
            if (statusOverride != null && (urlStatus == null || !urlStatus.Equals(statusOverride, StringComparison.CurrentCultureIgnoreCase)))
            {
                _logger.LogInformation("URL status is manually overwritten, updating to {siteConfig}", statusOverride);
                newStatus = statusOverride.ToLower();
            }
            // A dying link has failed, so it isn't called live while the checks decide.
            else if (link?.Health == LinkHealth.Unknown && urlStatus == null)
            {
                _logger.LogInformation("URL status is unknown, updating to live");
                newStatus = "live";
            }
            else if (available == true && urlStatus != "live")
            {
                _logger.LogInformation("Updating URL status to live");
                newStatus = "live";
            }
            else if (available == false && urlStatus is null or "live")
            {
                _logger.LogInformation("Updating URL status to dead");
                newStatus = "dead";
            }

            // |url-status= only means something beside |archive-url=; alone it flags the page (CS1 maint:
            // url-status), so without an archive {{Dead link}} carries a dead link. One the bot would change
            // comes off; one it wouldn't is left for the person who wrote it.
            if (newStatus != null && hasArchive)
            {
                UpdateArgument(citationTemplate, "url-status", newStatus);
            }
            else if (newStatus != null && urlStatus != null)
            {
                _logger.LogInformation("No archive link, removing URL status");
                RemoveArgument(citationTemplate, "url-status");
            }

            var newTemplate = citationTemplate.ToString();
            var referenceContent = reference.Content.Replace(originalTemplate, newTemplate);
            var taggedDead = DeadLinkRegex().IsMatch(referenceContent);
            var tagAdded = available == false && !hasArchive && !taggedDead;
            var tagRemoved = !tagAdded && (available == true || hasArchive) && taggedDead;
            if (tagAdded)
            {
                _logger.LogInformation("Adding dead link template");
                referenceContent = referenceContent.Replace(newTemplate, newTemplate + "{{Dead link}}");
            }
            else if (tagRemoved)
            {
                _logger.LogInformation("Removing dead link template");
                referenceContent = DeadLinkRegex().Replace(referenceContent, "");
            }

            // A second ref with the same text was already rewritten along with the first, so it isn't counted twice.
            if (referenceContent != reference.Content && newContent.Contains(reference.Content))
            {
                newContent = newContent.Replace(reference.Content, referenceContent);
                Tally(changes, urlStatus, GetArgument(citationTemplate, "url-status"), !hadArchive && hasArchive,
                    tagAdded, tagRemoved && available == true);
            }
        }

        return new RewriteResult(newContent, changes);
    }

    private static void Tally(CitationChanges changes, string? statusBefore, string? statusAfter, bool archived, bool tagAdded, bool revived)
    {
        if (archived)
        {
            changes.Archived++;
        }

        var dead = tagAdded || (statusAfter == "dead" && statusBefore != "dead");
        var live = revived || (statusBefore == "dead" && statusAfter == "live");
        if (dead)
        {
            changes.MarkedDead++;
        }
        else if (live)
        {
            changes.MarkedLive++;
        }
        else if (!archived)
        {
            changes.Updated++;
        }
    }

    // Edit-triggered runs wait out Delay by being scheduled; any other run checks it here.
    public static bool EditedTooRecently(DateTime? lastEdit, DateTimeOffset now) =>
        lastEdit is { } at && now - new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) < ArchiveBotConfig.Delay;

    private static DateTime? ParseCitationDate(string? value) =>
        DateTime.TryParseExact(value, CitationDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date
            : null;

    [GeneratedRegex(@"\{\{\s*[Dd]ead[ _]link\s*(\|[^{}]*)?\}\}")]
    private static partial Regex DeadLinkRegex();
}
