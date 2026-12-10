using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// What <see cref="FindPagesUseCase"/> and <see cref="FindMetaUseCase"/> share (AD-12): the exactly-one start rule,
/// reading the result's pages, cutting the removed ones out byte for byte (AD-4) and the meta every search returns.
/// Pages withheld under AD-21 are cut too, but kept apart from the removals: they never go in <c>meta.filtered</c>, and
/// their sections go in <c>meta.withheld</c> instead. Every notebook, section group and section left holding no page is
/// cut as well (withheld sections included), so the XML holds only the kept pages and their parents under the root
/// (#310); those containers aren't listed anywhere.
/// </summary>
internal static class SearchResults
{
    public const string StartRuleUserAction =
        "Pass exactly one of: a non-empty startNodeId (the notebook, section group or section to search under), or fromRoot: true to search every open notebook.";

    /// <summary>
    /// The start node to pass to the gateway: <paramref name="startNodeId"/> unchanged, or the empty string with
    /// <paramref name="fromRoot"/>. Neither or both is <see cref="ErrorCode.InvalidQuery"/>, before any COM call.
    /// </summary>
    public static string Start(string? startNodeId, bool fromRoot, string method)
    {
        var hasStart = !string.IsNullOrEmpty(startNodeId);
        if (hasStart == fromRoot)
        {
            throw new OneNoteException(
                ErrorCode.InvalidQuery,
                hasStart
                    ? $"{method} got both a startNodeId and fromRoot: true; give exactly one."
                    : $"{method} needs a start: a startNodeId or fromRoot: true.",
                userAction: StartRuleUserAction);
        }

        return fromRoot ? string.Empty : startNodeId!;
    }

    public static IReadOnlyList<SearchResultPage> Pages(string xml, string method) =>
        Readable(() => SearchResultFilter.Pages(xml), method);

    /// <summary>
    /// The XML with every page in <paramref name="removals"/>, and every page <paramref name="broad"/> withholds, cut out,
    /// along with every container below the root left holding no page, as the success result with its meta.
    /// <paramref name="snippets"/> is <c>find_pages</c>' <c>meta.snippets</c> (#323); null, as for <c>find_meta</c>, omits it.
    /// </summary>
    public static ToolSuccess Result(
        ToolCallContext context,
        string xml,
        IReadOnlyList<SearchResultPage> pages,
        IReadOnlyDictionary<int, string> removals,
        BroadAccess broad,
        string method,
        IReadOnlyList<PageSnippet>? snippets = null)
    {
        var cut = Readable(() => SearchResultFilter.RemoveAndPrune(xml, p => removals.ContainsKey(p.Index) || broad.IsWithheld(p.SectionId)), method);
        var filtered = pages
            .Where(p => removals.ContainsKey(p.Index))
            .Select(p => new FilteredPage(p.Id, removals[p.Index]))
            .ToList();
        return new ToolSuccess(cut.Xml, new ToolMeta(context.CorrelationId, Filtered: filtered, PossiblyIncomplete: true, Withheld: broad.Meta, Snippets: snippets), broad.Warnings)
        {
            Source = new ResultSource(ResultKind.HierarchyXml),
            Grants = broad.ResultGrants,
        };
    }

    private static T Readable<T>(Func<T> read, string method) => XmlReads.Readable(read, method);
}
