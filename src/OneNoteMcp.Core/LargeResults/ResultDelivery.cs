using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.LargeResults;

/// <summary>A result the store took, for the log (AD-13: the ID and sizes only).</summary>
public sealed record StoredEvent(string ResultId, int TotalChars, StoreChange Change);

/// <summary>
/// What <see cref="ResultDelivery.Deliver"/> returns: the success to send, the store event when it stored one, and the
/// events of the lists moved out of its header into results of their own (backlog 15's <c>meta.filtered</c>, then D189's
/// <c>meta.withheld</c>, then #323's <c>meta.snippets</c>; or, for a result with no body, backlog 38's <c>meta.pageDates</c>), in the
/// order they were stored, all before <paramref name="Stored"/>. Each is logged like the main one (AD-13).
/// </summary>
public sealed record DeliveryOutcome(ToolSuccess Success, StoredEvent? Stored, IReadOnlyList<StoredEvent> MovedLists)
{
    public DeliveryOutcome(ToolSuccess success, StoredEvent? stored)
        : this(success, stored, [])
    {
    }
}

/// <summary>
/// AD-20's over-threshold decision, made once for every tool in the runner: a success whose text block (AD-9) is
/// over <c>results.inlineMaxChars</c> is stored, and the tool returns <c>meta.result</c> and the first index page
/// instead of the body, unless moving its <c>meta.filtered</c>, <c>meta.withheld</c> and <c>meta.snippets</c> lists out makes it fit (#316).
/// Every other success passes through unchanged.
/// </summary>
public sealed class ResultDelivery
{
    private readonly ResultStore store;
    private readonly ITextBlockMeasure measure;
    private readonly ResultResponses responses;

    public ResultDelivery(ResultStore store, ITextBlockMeasure measure)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(measure);
        this.store = store;
        this.measure = measure;
        responses = new ResultResponses(measure);
    }

    public ResultStore Store => store;

    /// <summary>
    /// Throws only <see cref="OneNoteException"/>. <paramref name="settings"/> is the call's one read of <c>results{}</c>;
    /// omitted, the settings are read now.
    /// </summary>
    public DeliveryOutcome Deliver(ToolSuccess success, ResultSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(success);
        settings ??= store.Settings;
        var inlineMax = settings.InlineMaxChars;

        // Backlog 38: list_protected_pages has no body, only meta.pageDates. A list too long for the text block moves whole to
        // a stored JSON array, as backlog 15's meta.filtered does, and keeps its count and resultId (AD-20, no loss).
        if (success.Body is null
            && success.Meta.PageDates is { Count: > 0 } dates
            && measure.TextBlock(success) > inlineMax)
        {
            var list = StoreList(success.Meta.CorrelationId, dates, success.Grants ?? ResultGrants.None, settings);
            var shortened = success with { Meta = success.Meta with { PageDates = null, PageDatesCount = dates.Count, PageDatesResultId = list.ResultId } };
            return new DeliveryOutcome(shortened, null, [list]);
        }

        // Only a read body is ever stored: never a read_result response or a scalar result.
        if (success.Source is not { } source || success.Body is not { } body)
        {
            return new DeliveryOutcome(success, null);
        }

        if (measure.TextBlock(success) <= inlineMax)
        {
            return new DeliveryOutcome(success, null);
        }

        // #316: a small body pushed over the threshold only by its lists stays inline. meta.filtered (then meta.withheld)
        // moves to its stored list first, and only when the body then fits; otherwise nothing is stored here and the
        // body is stored below as before, its header moves judged on the first index.
        if (InlineAfterMovingLists(success, inlineMax, settings) is { } inline)
        {
            return inline;
        }

        var (tree, warning) = Spans(source, body);
        var original = warning is null ? success : success with { Warnings = [.. success.Warnings, warning] };
        var resultId = Guid.NewGuid().ToString("N");
        var hashChars = SubtreeHashChars(tree, success.Meta.Basis);
        var grants = success.Grants ?? ResultGrants.None;
        var entry = new StoredResult(resultId, source.Kind, tree, source.PiBasicXml, original, hashChars, grants);
        var moved = new List<StoredEvent>();

        // Backlog 15 (Phill, 2026-11-19, Q1 a, Q3 a): a header too long for the first index loses meta.filtered to a second
        // stored result, JSON text read with read_result, and keeps its count and resultId. Every index of the result shows
        // the same header, so the stored original carries the moved form. Nothing is dropped (AD-20, no loss).
        if (original.Meta.Filtered is { Count: > 0 } filtered
            && measure.TextBlock(responses.FirstIndex(entry, DateTimeOffset.MaxValue, inlineMax)) > inlineMax)
        {
            var list = StoreList(original.Meta.CorrelationId, filtered, grants, settings);
            moved.Add(list);
            original = original with { Meta = original.Meta with { Filtered = null, FilteredCount = filtered.Count, FilteredResultId = list.ResultId } };
            entry = new StoredResult(resultId, source.Kind, tree, source.PiBasicXml, original, hashChars, grants);
        }

        // D189: after any filtered move, a header still too long loses meta.withheld the same way, to a JSON array of the
        // section IDs under the same grants, and keeps its count and resultId. Every withheld ID stays reachable (AD-21).
        if (original.Meta.Withheld is { Count: > 0 } withheld
            && measure.TextBlock(responses.FirstIndex(entry, DateTimeOffset.MaxValue, inlineMax)) > inlineMax)
        {
            var list = StoreList(original.Meta.CorrelationId, withheld, grants, settings);
            moved.Add(list);
            original = original with { Meta = original.Meta with { Withheld = null, WithheldCount = withheld.Count, WithheldResultId = list.ResultId } };
            entry = new StoredResult(resultId, source.Kind, tree, source.PiBasicXml, original, hashChars, grants);
        }

        // #323: last, a header still too long loses meta.snippets the same way, to a JSON array of {pageId, text} under the
        // same grants (snippet text is page content), and keeps its count and resultId.
        if (original.Meta.Snippets is { Count: > 0 } snippets
            && measure.TextBlock(responses.FirstIndex(entry, DateTimeOffset.MaxValue, inlineMax)) > inlineMax)
        {
            var list = StoreList(original.Meta.CorrelationId, snippets, grants, settings);
            moved.Add(list);
            original = original with { Meta = original.Meta with { Snippets = null, SnippetsCount = snippets.Count, SnippetsResultId = list.ResultId } };
            entry = new StoredResult(resultId, source.Kind, tree, source.PiBasicXml, original, hashChars, grants);
        }

        var (expiresAt, change) = store.Add(entry, settings);
        return new DeliveryOutcome(responses.FirstIndex(entry, expiresAt, inlineMax), new StoredEvent(entry.ResultId, body.Length, change), moved);
    }

    /// <summary>
    /// #316: the success with `meta.filtered`, then `meta.withheld`, then `meta.snippets` (#323) while still too long, moved to stored lists, when that
    /// makes it fit the threshold; null (and nothing stored) when no list moves or the body is still too long. The lists'
    /// IDs are chosen before measuring, so the measured header is the one sent.
    /// </summary>
    private DeliveryOutcome? InlineAfterMovingLists(ToolSuccess success, int inlineMax, ResultSettings settings)
    {
        var original = success.Meta;
        var meta = original;
        string? filteredId = null;
        string? withheldId = null;
        string? snippetsId = null;
        if (original.Filtered is { Count: > 0 } filtered)
        {
            filteredId = NewResultId();
            meta = meta with { Filtered = null, FilteredCount = filtered.Count, FilteredResultId = filteredId };
        }

        if (original.Withheld is { Count: > 0 } withheld && measure.TextBlock(success with { Meta = meta }) > inlineMax)
        {
            withheldId = NewResultId();
            meta = meta with { Withheld = null, WithheldCount = withheld.Count, WithheldResultId = withheldId };
        }

        if (original.Snippets is { Count: > 0 } snippets && measure.TextBlock(success with { Meta = meta }) > inlineMax)
        {
            snippetsId = NewResultId();
            meta = meta with { Snippets = null, SnippetsCount = snippets.Count, SnippetsResultId = snippetsId };
        }

        var shortened = success with { Meta = meta };
        if ((filteredId is null && withheldId is null && snippetsId is null) || measure.TextBlock(shortened) > inlineMax)
        {
            return null;
        }

        var grants = success.Grants ?? ResultGrants.None;
        var moved = new List<StoredEvent>();
        if (filteredId is not null)
        {
            moved.Add(StoreList(original.CorrelationId, original.Filtered!, grants, settings, filteredId));
        }

        if (withheldId is not null)
        {
            moved.Add(StoreList(original.CorrelationId, original.Withheld!, grants, settings, withheldId));
        }

        if (snippetsId is not null)
        {
            moved.Add(StoreList(original.CorrelationId, original.Snippets!, grants, settings, snippetsId));
        }

        return new DeliveryOutcome(shortened, null, moved);
    }

    private static string NewResultId() => Guid.NewGuid().ToString("N");

    /// <summary>The camelCase of the envelope, so a stored list reads as <c>meta.filtered</c> or <c>meta.withheld</c> would have.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions ListJson = new() { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

    /// <summary>Stores <paramref name="items"/> as JSON text, under the parent's grants, and returns its store event (D188).</summary>
    private StoredEvent StoreList<T>(string correlationId, IReadOnlyList<T> items, ResultGrants grants, ResultSettings settings, string? resultId = null)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(items, ListJson);
        var tree = ElementSpans.Text(json);
        var list = new StoredResult(
            resultId ?? NewResultId(),
            ResultKind.Text,
            tree,
            null,
            new ToolSuccess(null, new ToolMeta(correlationId, Binary: json), []),
            new int[tree.Nodes.Count],
            grants);
        var (_, change) = store.Add(list, settings);
        return new StoredEvent(list.ResultId, json.Length, change);
    }

    /// <summary>
    /// The body's span tree. XML that can't be indexed is never lost (AD-20): it is stored as one span, <c>/</c>, with an
    /// empty index, so offset reads still reach every character, and the result carries a <c>resultNotIndexed</c> warning.
    /// </summary>
    private static (SpanTree Tree, ToolWarning? Warning) Spans(ResultSource source, string body)
    {
        // A Markdown read brings its line tree (#296, AD-20 Markdown bodies): lines are known only to the renderer.
        if (source.Tree is { } built && string.Equals(built.Text, body, StringComparison.Ordinal))
        {
            return (built, null);
        }

        try
        {
            return (source.Kind switch
            {
                ResultKind.PageXml => ElementSpans.Page(body),
                ResultKind.HierarchyXml => ElementSpans.Hierarchy(body),
                _ => ElementSpans.Text(body),
            }, null);
        }
        catch (OneNoteXmlException ex)
        {
            // OneNoteXmlException messages carry only positions and element names, never content (AD-13).
            return (ElementSpans.Text(body), new ToolWarning(
                ToolWarnings.ResultNotIndexed,
                $"The result is too large to return whole, and its XML couldn't be indexed by element ({ex.Message}), so its index is empty.",
                "Read it with read_result, ref / and offset, from 0 up to meta.result.totalChars."));
        }
    }

    /// <summary>By node order: the serialized size of the <c>elementHashes</c> members for the node's subtree.</summary>
    private int[] SubtreeHashChars(SpanTree tree, PageBasisResult? basis)
    {
        var sizes = new int[tree.Nodes.Count];
        if (basis?.ElementHashes is not { Count: > 0 } hashes)
        {
            return sizes;
        }

        // Descendants come after their ancestors in document order, so walking backwards sums each subtree first.
        for (var i = tree.Nodes.Count - 1; i >= 0; i--)
        {
            var node = tree.Nodes[i];
            foreach (var id in node.HashIds)
            {
                if (hashes.TryGetValue(id, out var hash))
                {
                    sizes[node.Order] += measure.Json(id) + 1 + measure.Json(hash) + 1; // "id":"hash",
                }
            }

            if (node.Parent is { } parent)
            {
                sizes[parent.Order] += sizes[node.Order];
            }
        }

        return sizes;
    }
}
