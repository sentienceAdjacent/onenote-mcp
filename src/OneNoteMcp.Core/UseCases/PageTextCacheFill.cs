using System.Diagnostics;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// Fills <see cref="PageTextCache"/> once, in the background, after the server starts (#317, AD-12), so the first
/// <c>find_pages</c> of a fresh process doesn't read every page. It lists every page from <c>GetHierarchy</c> of the root at
/// pages scope (#333; a root <c>FindPages</c> listing is slow on its own), and reads them most recently modified first, in
/// turns of up to <see cref="BatchSize"/> pages (<see cref="IOneNoteGateway.GetPageContentsAsync"/>: one STA work item, which
/// stops once <see cref="BatchBudget"/> is spent). Before each turn it waits until no tool call is running
/// (<see cref="ToolActivity"/>): a tool call that starts during the fill waits for at most the one turn already sent.
/// <para>
/// Pages in password-protected sections, granted or not, are never read or cached (AD-12, AD-21); nor are recycle-bin
/// pages, pages without a usable time, or pages already cached at their time. <c>search{}</c> is read at the start and
/// before and after each turn: with <c>fillCacheAtStart</c> false or <c>cacheMaxMB</c> 0 nothing more is called or cached.
/// The fill never evicts: it stops at the first page whose text would take the cache past the cap. A turn's text isn't
/// cached when a tool call started while it ran, since that call may have changed a page. It yields to this process's
/// tool calls only. A page deleted since the listing is skipped; any other <see cref="OneNoteException"/> ends the fill.
/// Memory only (AD-13); the result carries counts and times only.
/// </para>
/// </summary>
public sealed class PageTextCacheFill
{
    /// <summary>Most pages read in one turn (#333).</summary>
    internal const int BatchSize = 5;

    /// <summary>A turn stops after the read that takes it to this long (#333), so a waiting tool call isn't held longer.</summary>
    internal static readonly TimeSpan BatchBudget = TimeSpan.FromMilliseconds(200);

    private const string Method = "GetHierarchy";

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
        var startedAt = clock.GetUtcNow();
        var started = clock.GetTimestamp();
        var settings = cache.Settings;
        int pages = 0, read = 0, cached = 0;

        PageTextCacheFillResult Finish(PageTextCacheFillOutcome outcome, ErrorCode? error = null) =>
            new(outcome, pages, read, cached, (long)clock.GetElapsedTime(started).TotalMilliseconds, cache.Count, cache.TotalBytes, error)
            {
                StartedAt = startedAt,
                FinishedAt = clock.GetUtcNow(),
            };

        if (!settings.FillCacheAtStart || settings.CacheMaxBytes <= 0)
        {
            return Finish(PageTextCacheFillOutcome.Off);
        }

        try
        {
            // AD-21 first, as find_pages does: the protected sections of every open notebook, before any page read.
            await activity.WaitIdleAsync(ct).ConfigureAwait(false);
            var broad = await access.CheckSearchScopeAsync(string.Empty, ct).ConfigureAwait(false);

            await activity.WaitIdleAsync(ct).ConfigureAwait(false);
            var xml = await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Pages, ct).ConfigureAwait(false);
            var listed = SearchResults.Pages(xml, Method);
            pages = listed.Count;

            // Newest first (#333): the pages people ask about are cached soonest. OrderByDescending is stable.
            var queue = listed
                .Where(p => !broad.IsProtected(p.SectionId) && !p.InRecycleBin && p.LastModifiedTime is not null)
                .Select(p => (p.Id, Modified: p.LastModifiedTime!.Value))
                .OrderByDescending(p => p.Modified)
                .ToList();

            var next = 0;
            while (true)
            {
                await activity.WaitIdleAsync(ct).ConfigureAwait(false);

                // After the wait: a search that ran meanwhile may have cached some of them.
                var batch = new List<(string Id, DateTimeOffset Modified, int At)>(BatchSize);
                for (; next < queue.Count && batch.Count < BatchSize; next++)
                {
                    if (!cache.Contains(queue[next].Id, queue[next].Modified))
                    {
                        batch.Add((queue[next].Id, queue[next].Modified, next));
                    }
                }

                if (batch.Count == 0)
                {
                    return Finish(PageTextCacheFillOutcome.Done);
                }

                // search{} again before each turn, so a cap lowered, or the fill turned off, during the fill applies at once.
                if (!IsOn(cache.Settings))
                {
                    return Finish(PageTextCacheFillOutcome.Off);
                }

                var callsBefore = activity.Started;
                var reads = await gateway.GetPageContentsAsync([.. batch.Select(p => p.Id)], PageInfo.Basic, BatchBudget, ct).ConfigureAwait(false);

                // The pages the turn didn't reach go first in the next one; a turn that returns nothing still moves on one page.
                if (reads.Count > 0 && reads.Count < batch.Count)
                {
                    next = batch[reads.Count].At;
                }
                else if (reads.Count == 0)
                {
                    next = batch[0].At + 1;
                }

                read += reads.Count(r => r.Xml is not null);

                // A tool call that started during the turn may have written one of its pages and dropped its entry (AD-7): text
                // read before that write must not be cached under the listing's time, which a COM edit may not advance (spike 1).
                if (activity.Started != callsBefore)
                {
                    continue;
                }

                // And after it: a cap lowered while the turn ran applies to what it read.
                settings = cache.Settings;
                if (!IsOn(settings))
                {
                    return Finish(PageTextCacheFillOutcome.Off);
                }

                for (var i = 0; i < reads.Count && i < batch.Count; i++)
                {
                    if (reads[i].Xml is not { } pageXml)
                    {
                        continue;
                    }

                    string text;
                    try
                    {
                        text = XmlReads.Readable(() => PageText.Of(pageXml), $"GetPageContent for page {batch[i].Id}");
                    }
                    catch (OneNoteException)
                    {
                        // A page whose XML can't be read is left for a search to report.
                        continue;
                    }

                    if (!cache.TryAddWithinCap(batch[i].Id, batch[i].Modified, text, settings.CacheMaxBytes))
                    {
                        return Finish(PageTextCacheFillOutcome.Full);
                    }

                    cached++;
                }
            }
        }
        catch (OneNoteException ex)
        {
            return Finish(PageTextCacheFillOutcome.Failed, ex.Code);
        }
    }

    private static bool IsOn(SearchSettings settings) => settings.FillCacheAtStart && settings.CacheMaxBytes > 0;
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
/// <param name="Pages">Pages the hierarchy listing returned, every kind included.</param>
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
    ErrorCode? Error = null)
{
    /// <summary>When the fill started, UTC (#333).</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When it ended, UTC (#333).</summary>
    public DateTimeOffset FinishedAt { get; init; }
}
