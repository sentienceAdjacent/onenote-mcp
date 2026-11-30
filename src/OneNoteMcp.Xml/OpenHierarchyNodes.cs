namespace OneNoteMcp.Xml;

/// <summary>
/// One section or section group of an open notebook: its <c>ID</c>; whether it is a <c>one:Section</c>; whether it is protected
/// (always false for a group); whether it is live (not in the recycle bin); and <see cref="NameSegments"/>, the names of the
/// section groups around it and its own, outermost first.
/// </summary>
public sealed record OpenHierarchyNode(string Id, bool IsSection, bool IsProtected, bool IsLive, IReadOnlyList<string> NameSegments);

/// <summary>One open notebook: its <c>ID</c> and <c>path</c>, unchanged (AD-4), and every section and section group in it, the recycle bin included.</summary>
public sealed record OpenHierarchyNotebook(string Id, string Path, IReadOnlyList<OpenHierarchyNode> Nodes);

/// <summary>
/// What <c>list_journal</c>'s title check needs of the open notebooks (AD-21; backlog 27), from one <c>GetHierarchy</c> of all of
/// them at <c>sections</c> level.
/// </summary>
public static class OpenHierarchyNodes
{
    /// <summary>
    /// Every <c>one:Notebook</c> in <paramref name="hierarchyXml"/>, in document order. A section is protected as
    /// <see cref="EncryptedSections"/> decides, with the caller's <paramref name="underRoot"/> test. Throws
    /// <see cref="OneNoteXmlException"/> when the XML isn't well-formed.
    /// </summary>
    public static IReadOnlyList<OpenHierarchyNotebook> Find(string hierarchyXml, Func<string, bool> underRoot)
    {
        ArgumentNullException.ThrowIfNull(underRoot);
        var notebooks = new List<OpenHierarchyNotebook>();
        foreach (var notebook in OneNoteXml.Parse(hierarchyXml).Descendants(OneNoteXml.One + "Notebook"))
        {
            var nodes = new List<OpenHierarchyNode>();
            foreach (var element in notebook.Descendants())
            {
                var kind = HierarchyElements.KindOf(element);
                if (kind is not (HierarchyKind.Section or HierarchyKind.SectionGroup))
                {
                    continue;
                }

                // Itself and the groups around it, outermost first: names, and whether any is in the recycle bin.
                var chain = element.AncestorsAndSelf()
                    .Where(e => e == element || HierarchyElements.KindOf(e) == HierarchyKind.SectionGroup)
                    .Reverse()
                    .ToList();
                var isSection = kind == HierarchyKind.Section;
                nodes.Add(new OpenHierarchyNode(
                    (string?)element.Attribute("ID") ?? string.Empty,
                    isSection,
                    isSection && EncryptedSections.IsProtected(element, underRoot),
                    !chain.Any(e => HierarchyElements.IsRecycleBin(e) || HierarchyElements.InRecycleBin(e)),
                    [.. chain.Select(e => (string?)e.Attribute("name") ?? string.Empty)]));
            }

            notebooks.Add(new OpenHierarchyNotebook(
                (string?)notebook.Attribute("ID") ?? string.Empty,
                (string?)notebook.Attribute("path") ?? string.Empty,
                nodes));
        }

        return notebooks;
    }
}
