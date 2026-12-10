using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>FindPages</c>, always with unindexed pages included (AD-12). OneNote then returns every page under the start node
/// (story 9's finding), so the server removes, in order: recycle-bin pages (<c>recycleBin</c>, never read), then the
/// pages where some whitespace-separated term of the query is in neither the page's <c>name</c> nor its <c>one:T</c>
/// text, ignoring case (<c>noMatch</c>). A page whose <c>name</c> already holds every term is kept without a read; the
/// others are read with piBasic in document order. A page deleted since the
/// search (<see cref="ErrorCode.ObjectNotFound"/> on its read) is removed as <c>notFound</c>; any other read error fails
/// the call. Every notebook, section group and section then left holding no page is cut too, so the XML holds only the
/// matches and their parents (#310). Every other byte is OneNote's (AD-4). Throws only <see cref="OneNoteException"/>.
/// <para>
/// With <c>titleOnly</c> (#321), the pages come from <c>GetHierarchy</c> of the start node at pages scope instead of
/// <c>FindPages</c>, and a page is kept only when its <c>name</c> holds every term: no page is read and the cache is never
/// looked up, trimmed, added to or dropped from. The protected-section, recycle-bin and pruning steps are the same.
/// </para>
/// <para>
/// A candidate's text comes from <see cref="PageTextCache"/> when the page was cached at the <c>lastModifiedTime</c> the
/// search XML gives it, and is read otherwise (AD-12); the result is the same either way. <c>search.cacheMaxMB</c> is
/// read once per call, and 0 turns the cache off and empties it.
/// </para>
/// <para>
/// Before any of that, pages in password-protected sections without a read grant are dropped (AD-21): never read, never
/// looked up in or added to the cache, never in <c>meta.filtered</c>; their sections go in <c>meta.withheld</c>. Any page
/// in a protected section, withheld or granted, is removed from the cache if it is there (AD-12).
/// </para>
/// <para>
/// A full-text search (#323) sets <c>meta.snippets</c>: for each kept page whose text was read or found cached for the
/// match, at most <see cref="SnippetMaxChars"/> characters of that text centred on the first term it holds that the page's name lacks
/// (<see cref="PageText.Snippet"/>), in document order. A page kept on its name alone (no read), a page in a protected
/// section (even under a grant) and a page whose text holds no term get none. No page is read for a snippet.
/// </para>
/// </summary>
public sealed class FindPagesUseCase : IUseCase
{
    private const string Method = "FindPages";

    /// <summary>The most characters a <c>meta.snippets</c> excerpt has, ellipses included (#323).</summary>
    public const int SnippetMaxChars = 200;

    private readonly IOneNoteGateway gateway;
    private readonly PageTextCache cache;
    private readonly ReadAccess access;

    public FindPagesUseCase(IOneNoteGateway gateway, PageTextCache cache, ReadAccess access)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(access);
        this.gateway = gateway;
        this.cache = cache;
        this.access = access;
    }

    /// <summary>A use case with no stored read grants, for tests and tools built by hand.</summary>
    public FindPagesUseCase(IOneNoteGateway gateway, PageTextCache cache)
        : this(gateway, cache, ReadAccess.WithoutStoredGrants(gateway))
    {
    }

    /// <summary>A use case with its own cache on the default settings, for tests and tools built by hand.</summary>
    public FindPagesUseCase(IOneNoteGateway gateway)
        : this(gateway, PageTextCache.WithDefaults())
    {
    }

    public OperationClass Class => OperationClass.Read;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string query, string startNodeId, bool fromRoot, CancellationToken ct) =>
        ExecuteAsync(context, query, startNodeId, fromRoot, titleOnly: false, ct);

    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string query, string startNodeId, bool fromRoot, bool titleOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        var start = SearchResults.Start(startNodeId, fromRoot, Method);
        var text = query ?? string.Empty;
        // AD-21 first: the protected sections of the searched scope, before the search or any page read.
        var broad = await access.CheckSearchScopeAsync(start, ct).ConfigureAwait(false);

        var xml = titleOnly
            ? await gateway.GetHierarchyAsync(start, HierarchyScope.Pages, ct).ConfigureAwait(false)
            : await gateway.FindPagesAsync(start, text, includeUnindexed: true, ct).ConfigureAwait(false);

        var pages = SearchResults.Pages(xml, Method);
        var terms = PageText.Terms(text);
        var removals = new Dictionary<int, string>();
        var snippets = new List<PageSnippet>();

        // search{} is read once per call (AD-10). A lowered cap, or 0, applies before any lookup.
        // Title only (#321) never touches the cache: no trim, lookup, add or drop.
        var maxBytes = titleOnly ? 0 : cache.Settings.CacheMaxBytes;
        var cacheOn = maxBytes > 0;
        var evicted = titleOnly ? 0 : cache.Trim(maxBytes);
        int hits = 0, misses = 0;
        foreach (var page in pages)
        {
            // A page in a protected section, withheld or granted, never stays cached (AD-12): text cached before its
            // section was protected is dropped here, before any other step can skip the page (bug 1.22).
            if (!titleOnly && broad.IsProtected(page.SectionId))
            {
                cache.Remove(page.Id);
            }

            // Withheld before the recycle-bin step, any read and the cache (AD-12, AD-21).
            if (broad.IsWithheld(page.SectionId))
            {
                continue;
            }

            if (page.InRecycleBin)
            {
                removals[page.Index] = FilterReasons.RecycleBin;
                continue;
            }

            // Every term already in the name: kept, with no read (Phill, 2026-11-05).
            if (PageText.ContainsAll(terms, page.Name, string.Empty))
            {
                continue;
            }

            // Title only (#321): the name decides, with no read.
            if (titleOnly)
            {
                removals[page.Index] = FilterReasons.NoMatch;
                continue;
            }

            // Cached at the time the search gives the page: no read. A page without a usable time is never cached, and
            // neither is a page in a protected section, even under a grant (AD-12).
            var cacheable = cacheOn && !broad.IsProtected(page.SectionId);
            var modified = cacheable ? page.LastModifiedTime : null;
            string pageText;
            if (modified is { } cachedAt && cache.TryGet(page.Id, cachedAt, out var cached))
            {
                hits++;
                pageText = cached;
            }
            else
            {
                if (cacheable)
                {
                    misses++;
                }

                string pageXml;
                try
                {
                    pageXml = await gateway.GetPageContentAsync(page.Id, PageInfo.Basic, ct).ConfigureAwait(false);
                }
                catch (OneNoteException ex) when (ex.Code == ErrorCode.ObjectNotFound)
                {
                    cache.Remove(page.Id);
                    removals[page.Index] = FilterReasons.NotFound;
                    continue;
                }

                pageText = TextOf(pageXml, page.Id);
                if (modified is { } readAt)
                {
                    evicted += cache.Set(page.Id, readAt, pageText, maxBytes);
                }
            }

            if (!PageText.ContainsAll(terms, page.Name, pageText))
            {
                removals[page.Index] = FilterReasons.NoMatch;
            }
            else if (!broad.IsProtected(page.SectionId) && PageText.Snippet(pageText, TermsNotIn(terms, page.Name), SnippetMaxChars) is { } snippet)
            {
                // #323: an excerpt from the text the match used, never for a protected page, granted or not. It centres on a
                // term the page's name lacks (the reason it was read), so a title line in the text never takes the centre.
                snippets.Add(new PageSnippet(page.Id, snippet));
            }
        }

        var result = SearchResults.Result(context, xml, pages, removals, broad, Method, titleOnly ? null : snippets);
        return titleOnly ? result : result with
        {
            SearchCache = new PageTextCacheUse(hits, misses, evicted, cache.Count, cache.TotalBytes),
        };
    }

    /// <summary>The terms not in <paramref name="name"/>, ignoring case: at least one for any page that was read.</summary>
    private static List<string> TermsNotIn(IReadOnlyList<string> terms, string name) =>
        [.. terms.Where(t => !(name ?? string.Empty).Contains(t, StringComparison.OrdinalIgnoreCase))];

    private static string TextOf(string pageXml, string pageId) =>
        XmlReads.Readable(() => PageText.Of(pageXml), $"GetPageContent for page {pageId}");
}
