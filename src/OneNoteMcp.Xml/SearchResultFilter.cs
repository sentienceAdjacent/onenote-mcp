using System.Xml;

namespace OneNoteMcp.Xml;

/// <summary>
/// One <c>one:Page</c> of a <c>FindPages</c> or <c>FindMeta</c> result, in document order. <see cref="InRecycleBin"/> is
/// true when the page, or any <c>one:Section</c> or <c>one:SectionGroup</c> around it, has <c>isInRecycleBin</c> or
/// <c>isRecycleBin</c> set (AD-12; OneMore flags the group and its sections, our fixtures also flag the page).
/// <see cref="MetaNames"/> are the <c>name</c>s of the page's child <c>one:Meta</c> elements. Values are unchanged (AD-4).
/// <see cref="LastModifiedTime"/> is the page's <c>lastModifiedTime</c> read as an <c>xs:dateTime</c>, or null when it is
/// missing or unparsable; the search page-text cache keys on it (AD-12) and never caches a page without one.
/// <see cref="SectionId"/> is the <c>ID</c> of the nearest <c>one:Section</c> around the page, or empty when there is
/// none in the XML; protected-section withholding keys on it (AD-21).
/// </summary>
public sealed record SearchResultPage(int Index, string Id, string Name, bool InRecycleBin, IReadOnlyList<string> MetaNames, DateTimeOffset? LastModifiedTime, string SectionId = "");

/// <summary>The search XML with pages cut out, and the IDs of the pages cut, in document order.</summary>
public sealed record SearchResultCut(string Xml, IReadOnlyList<string> RemovedIds);

/// <summary>
/// AD-4's exceptions: search may remove whole <c>one:Page</c> elements, and so may AD-21's withholding, from search or
/// hierarchy XML alike; search also removes every notebook, section group and section left holding no page (#310).
/// The cut is by text span, so every byte outside a removed element is exactly what OneNote returned, and with nothing
/// removed the input string itself comes back. The XML is never re-serialised. Malformed XML throws
/// <see cref="OneNoteXmlException"/>.
/// </summary>
public static class SearchResultFilter
{
    /// <summary>Every outermost <c>one:Page</c> in <paramref name="xml"/>, in document order.</summary>
    public static IReadOnlyList<SearchResultPage> Pages(string xml) => [.. Scan(xml).Pages.Select(s => s.Page)];

    /// <summary>
    /// Returns <paramref name="xml"/> with each page that <paramref name="remove"/> picks cut out, start tag to end tag
    /// (or the whole self-closed tag), and nothing else changed.
    /// </summary>
    public static SearchResultCut Remove(string xml, Func<SearchResultPage, bool> remove)
    {
        ArgumentNullException.ThrowIfNull(remove);

        var spans = Scan(xml).Pages.Where(s => remove(s.Page)).ToList();
        return Cut(xml, [.. spans.Select(s => (s.Start, s.End))], [.. spans.Select(s => s.Page.Id)]);
    }

    /// <summary>
    /// Search's cut (AD-4, AD-12, #310): each page that <paramref name="remove"/> picks is cut as in
    /// <see cref="Remove"/>, and so is every <c>one:Notebook</c>, <c>one:SectionGroup</c>, <c>one:Section</c> and
    /// <c>one:OpenSections</c> or <c>one:UnfiledNotes</c> below the root that holds no kept page (an empty one included), whole, start tag to end tag.
    /// What is left is the kept pages and their chains of parents. The root element always stays, even with no page kept.
    /// <see cref="SearchResultCut.RemovedIds"/> lists only pages, every one picked, in document order. With nothing cut the
    /// input string itself comes back.
    /// </summary>
    public static SearchResultCut RemoveAndPrune(string xml, Func<SearchResultPage, bool> remove)
    {
        ArgumentNullException.ThrowIfNull(remove);

        var scan = Scan(xml);
        var removed = scan.Pages.Select(s => remove(s.Page)).ToArray();
        var spans = new List<(int Start, int End)>();
        spans.AddRange(scan.Pages.Where((_, i) => removed[i]).Select(s => (s.Start, s.End)));
        foreach (var container in scan.Containers)
        {
            var holdsKeptPage = false;
            for (var i = container.FirstPage; i < container.EndPage && !holdsKeptPage; i++)
            {
                holdsKeptPage = !removed[i];
            }

            if (!holdsKeptPage)
            {
                spans.Add((container.Start, container.End));
            }
        }

        // Outermost spans only: a span inside one already cut goes with it.
        spans.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        var outermost = new List<(int Start, int End)>(spans.Count);
        foreach (var span in spans)
        {
            if (outermost.Count == 0 || span.Start >= outermost[^1].End)
            {
                outermost.Add(span);
            }
        }

        return Cut(xml, outermost, [.. scan.Pages.Where((_, i) => removed[i]).Select(s => s.Page.Id)]);
    }

    /// <summary>
    /// AD-21's cut for hierarchy or search XML: every <c>one:Page</c> whose nearest <c>one:Section</c> is in
    /// <paramref name="sectionIds"/> is removed, and the <c>one:Section</c> elements themselves stay.
    /// </summary>
    public static SearchResultCut RemovePagesInSections(string xml, IReadOnlySet<string> sectionIds)
    {
        ArgumentNullException.ThrowIfNull(sectionIds);
        return sectionIds.Count == 0
            ? new SearchResultCut(xml, [])
            : Remove(xml, p => p.SectionId.Length > 0 && sectionIds.Contains(p.SectionId));
    }

    /// <summary>The input with each span cut out; the spans are in document order and don't overlap.</summary>
    private static SearchResultCut Cut(string xml, IReadOnlyList<(int Start, int End)> spans, IReadOnlyList<string> removedIds)
    {
        if (spans.Count == 0)
        {
            return new SearchResultCut(xml, removedIds);
        }

        var builder = new System.Text.StringBuilder(xml.Length);
        var next = 0;
        foreach (var (start, end) in spans)
        {
            builder.Append(xml, next, start - next);
            next = end;
        }

        builder.Append(xml, next, xml.Length - next);
        return new SearchResultCut(builder.ToString(), removedIds);
    }

    private static bool IsContainer(string local) => local is "Notebook" or "SectionGroup" or "Section" or "OpenSections" or "UnfiledNotes";

    private static ScanResult Scan(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);

        var positions = new XmlPositions(xml);
        var result = new List<PageSpan>();

        // Every container below the root, outside any page, with the range of page indices it holds.
        var containers = new List<ContainerSpan>();
        var openContainers = new Stack<(int Start, int Depth, int FirstPage)>();

        // One entry per open element: whether it, or an ancestor, is a recycle-bin Section or SectionGroup.
        var binStack = new Stack<bool>();

        // One entry per open element: the ID of the nearest Section that is it or around it ("" for none).
        var sectionStack = new Stack<string>();
        PageBuilder? page = null;
        var pageDepth = -1;

        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), XmlPositions.ReaderSettings);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        var depth = reader.Depth;
                        var isEmpty = reader.IsEmptyElement;
                        var parentInBin = binStack.Count > 0 && binStack.Peek();
                        var parentSection = sectionStack.Count > 0 ? sectionStack.Peek() : string.Empty;
                        var isOne = reader.NamespaceURI == OneNoteXml.Namespace2013;
                        var local = reader.LocalName;

                        if (page is null && isOne && local == "Page")
                        {
                            var start = positions.StartTagStart(reader);
                            page = new PageBuilder(
                                result.Count,
                                start,
                                reader.GetAttribute("ID") ?? string.Empty,
                                reader.GetAttribute("name") ?? string.Empty,
                                parentInBin || IsBinFlagged(reader),
                                ParseDateTime(reader.GetAttribute("lastModifiedTime")),
                                parentSection);
                            pageDepth = depth;
                            if (isEmpty)
                            {
                                result.Add(page.Build(positions.StartTagEnd(start)));
                                page = null;
                            }
                        }
                        else if (page is not null && isOne && local == "Meta" && depth == pageDepth + 1)
                        {
                            page.MetaNames.Add(reader.GetAttribute("name") ?? string.Empty);
                        }
                        else if (page is null && isOne && depth > 0 && IsContainer(local))
                        {
                            var start = positions.StartTagStart(reader);
                            if (isEmpty)
                            {
                                containers.Add(new ContainerSpan(start, positions.StartTagEnd(start), result.Count, result.Count));
                            }
                            else
                            {
                                openContainers.Push((start, depth, result.Count));
                            }
                        }

                        var inBin = parentInBin || (isOne && (local is "Section" or "SectionGroup") && IsBinFlagged(reader));
                        if (!isEmpty)
                        {
                            binStack.Push(inBin);
                            sectionStack.Push(isOne && local == "Section" ? reader.GetAttribute("ID") ?? string.Empty : parentSection);
                        }

                        break;
                    }

                    case XmlNodeType.EndElement:
                    {
                        binStack.Pop();
                        sectionStack.Pop();
                        if (page is not null && reader.Depth == pageDepth)
                        {
                            result.Add(page.Build(positions.EndTagEnd(reader)));
                            page = null;
                        }
                        else if (page is null && openContainers.Count > 0 && openContainers.Peek().Depth == reader.Depth)
                        {
                            var open = openContainers.Pop();
                            containers.Add(new ContainerSpan(open.Start, positions.EndTagEnd(reader), open.FirstPage, result.Count));
                        }

                        break;
                    }
                }
            }
        }
        catch (XmlException ex)
        {
            throw XmlPositions.NotWellFormed(ex);
        }

        return new ScanResult(result, containers);
    }

    private static bool IsBinFlagged(XmlReader reader) =>
        OneNoteXml.IsTrue(reader.GetAttribute("isInRecycleBin")) || OneNoteXml.IsTrue(reader.GetAttribute("isRecycleBin"));

    private static DateTimeOffset? ParseDateTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return XmlConvert.ToDateTimeOffset(value);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException)
        {
            // A well-formed xs:dateTime can still be out of DateTimeOffset's range (year 1 at +14:00, year 9999 at -14:00).
            return null;
        }
    }

    private sealed record PageSpan(SearchResultPage Page, int Start, int End);

    /// <summary>A container's span and the pages it holds, as the index range [FirstPage, EndPage).</summary>
    private sealed record ContainerSpan(int Start, int End, int FirstPage, int EndPage);

    private sealed record ScanResult(List<PageSpan> Pages, List<ContainerSpan> Containers);

    private sealed class PageBuilder(int index, int start, string id, string name, bool inRecycleBin, DateTimeOffset? lastModifiedTime, string sectionId)
    {
        public List<string> MetaNames { get; } = [];

        public PageSpan Build(int end) => new(new SearchResultPage(index, id, name, inRecycleBin, [.. MetaNames], lastModifiedTime, sectionId), start, end);
    }
}
