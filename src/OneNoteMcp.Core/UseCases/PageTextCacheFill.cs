using System.Diagnostics;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// Fills <see cref="PageTextCache"/> once, in the background, after the server starts (#317, AD-12), so the first
/// <c>find_pages</c> of a fresh process doesn't read every page. It lists every page the way find_pages does
/// (<c>FindPages</c> from the root with unindexed pages included, so the cache keys on the same <c>lastModifiedTime</c>),
/// then reads one page per gateway call, waiting before each call until no tool call is running
/// (<see cref="ToolActivity"/>): a tool call that starts during the fill waits for at most the one call already sent.
/// <para>
/// Pages in password-protected sections, granted or not, are never read or cached (AD-12, AD-21); nor are recycle-bin
/// pages, pages without a usable time, or pages already cached at their time. <c>search{}</c> is read at the start and
/// before each page read: with <c>fillCacheAtStart</c> false or <c>cacheMaxMB</c> 0 nothing more is called. The fill never
/// evicts: it stops at the first page whose text would take the cache past the cap. A page's text isn't cached when a
/// tool call started while it was read, since that call may have changed the page. It yields to this process's tool
/// calls only. A page deleted since the listing is skipped; any
/// other <see cref="OneNoteException"/> ends the fill. Memory only (AD-13); the result carries counts and times only.
/// </para>
/// </summary>
public sealed class PageTextCacheFill
{
    private const string Method = "FindPages";

    /// <summary>
    /// The query the listing sends. With unindexed pages included OneNote returns every page under the start node whatever
    /// the query is (spike 2.2), so any non-empty term lists them all.
    /// </summary>
    internal const string ListingQuery = "a";

    private readonly IOneNoteGateway gateway;
    private readonly PageTextCache cache;
    private readonly ReadAccess access;
    private readonly ToolActivity activity;
    private readonly TimeProvider clock;

    public PageTextCacheFill(IOneNoteGateway gateway, PageTextCache cache, ReadAccess access, ToolActivity activity, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(clock);
        this.gateway = gateway;
        this.cache = cache;
        this.access = access;
        this.activity = activity;
        this.clock = clock;
    }

    /// <summary>
    /// Runs the fill to its end. Throws only <see cref="OperationCanceledException"/> when <paramref name="ct"/> is
    /// cancelled; every OneNote failure ends the fill with <see cref="PageTextCacheFillOutcome.Failed"/>.
    /// </summary>
    public async Task<PageTextCacheFillResult> RunAsync(CancellationToken ct)
    {
        var started = clock.GetTimestamp();
        var settings = cache.Settings;
        var maxBytes = settings.CacheMaxBytes;
        int pages = 0, read = 0, cached = 0;

        PageTextCacheFillResult Finish(PageTextCacheFillOutcome outcome, ErrorCode? error = null) =>
            new(outcome, pages, read, cached, (long)clock.GetElapsedTime(started).TotalMilliseconds, cache.Count, cache.TotalBytes, error);

        if (!settings.FillCacheAtStart || maxBytes <= 0)
        {
            return Finish(PageTextCacheFillOutcome.Off);
        }

        try
        {
            // AD-21 first, as find_pages does: the protected sections of every open notebook, before any page read.
            await activity.WaitIdleAsync(ct).ConfigureAwait(false);
            var broad = await access.CheckSearchScopeAsync(string.Empty, ct).ConfigureAwait(false);

            await activity.WaitIdleAsync(ct).ConfigureAwait(false);
            var xml = await gateway.FindPagesAsync(string.Empty, ListingQuery, includeUnindexed: true, ct).ConfigureAwait(false);
            var listed = SearchResults.Pages(xml, Method);
            pages = listed.Count;

            foreach (var page in listed)
            {
                if (broad.IsProtected(page.SectionId) || page.InRecycleBin || page.LastModifiedTime is not { } modified)
                {
                    continue;
                }

                // Again after the wait: a search that ran meanwhile may have cached the page.
                if (cache.Contains(page.Id, modified))
                {
                    continue;
                }

                await activity.WaitIdleAsync(ct).ConfigureAwait(false);
                if (cache.Contains(page.Id, modified))
                {
                    continue;
                }

                // search{} again before each read, so a cap lowered, or the fill turned off, during the fill applies at once.
                settings = cache.Settings;
                maxBytes = settings.CacheMaxBytes;
                if (!settings.FillCacheAtStart || maxBytes <= 0)
                {
                    return Finish(PageTextCacheFillOutcome.Off);
                }

                var callsBefore = activity.Started;
                string pageXml;
                try
                {
                    pageXml = await gateway.GetPageContentAsync(page.Id, PageInfo.Basic, ct).ConfigureAwait(false);
                }
                catch (OneNoteException ex) when (ex.Code == ErrorCode.ObjectNotFound)
                {
                    continue;
                }

                read++;
                string text;
                try
                {
                    text = XmlReads.Readable(() => PageText.Of(pageXml), $"GetPageContent for page {page.Id}");
                }
                catch (OneNoteException)
                {
                    // A page whose XML can't be read is left for a search to report.
                    continue;
                }

                // A tool call that started while the page was read may have written it and dropped its entry (AD-7): text read
                // before that write must not be cached under the listing's time, which a COM edit may not advance (spike 1).
                if (activity.Started != callsBefore)
                {
                    continue;
                }

                if (!cache.TryAddWithinCap(page.Id, modified, text, maxBytes))
                {
                    return Finish(PageTextCacheFillOutcome.Full);
                }

                cached++;
            }

            return Finish(PageTextCacheFillOutcome.Done);
        }
        catch (OneNoteException ex)
        {
            return Finish(PageTextCacheFillOutcome.Failed, ex.Code);
        }
    }
}

/// <summary>How a <see cref="PageTextCacheFill"/> ended.</summary>
public enum PageTextCacheFillOutcome
{
    /// <summary>Every listed page was looked at.</summary>
    Done,

    /// <summary>Stopped at the first page that would have taken the cache past <c>search.cacheMaxMB</c>.</summary>
    Full,

    /// <summary>Not run: <c>search.fillCacheAtStart</c> is false or <c>search.cacheMaxMB</c> is 0.</summary>
    Off,

    /// <summary>Ended by a OneNote error (<see cref="PageTextCacheFillResult.Error"/>).</summary>
    Failed,
}

/// <summary>
/// A fill's outcome, for its one log line (AD-13: counts, sizes and times only, never IDs or text).
/// </summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Pages">Pages the listing returned, every kind included.</param>
/// <param name="Read">Pages read with <c>GetPageContent</c>.</param>
/// <param name="Cached">Pages the fill added to the cache.</param>
/// <param name="ElapsedMs">From the start of the fill to its end.</param>
/// <param name="Entries">Entries in the cache at the end.</param>
/// <param name="Bytes">The cache's size at the end.</param>
/// <param name="Error">The error that ended a failed fill.</param>
public sealed record PageTextCacheFillResult(
    PageTextCacheFillOutcome Outcome,
    int Pages,
    int Read,
    int Cached,
    long ElapsedMs,
    int Entries,
    long Bytes,
    ErrorCode? Error = null);
