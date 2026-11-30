using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>
/// One open section or section group: its <c>ID</c> and <c>path</c>, unchanged (AD-4); whether it is a <c>one:Section</c>; whether it is protected
/// (always false for a group); whether it is live (not in the recycle bin); and <see cref="NameSegments"/>, the names of the
/// section groups around it and its own, outermost first.
/// </summary>
public sealed record OpenHierarchyNode(string Id, string Path, bool IsSection, bool IsProtected, bool IsLive, IReadOnlyList<string> NameSegments);

/// <summary>
/// One open notebook: its <c>ID</c> and <c>path</c>, unchanged (AD-4), and every section and section group in it, the recycle bin
/// included. The sections open outside any notebook (<c>one:OpenSections</c>) come as one with an empty <c>ID</c> and <c>path</c>.
/// </summary>
public sealed record OpenHierarchyNotebook(string Id, string Path, IReadOnlyList<OpenHierarchyNode> Nodes);

/// <summary>
/// What <c>list_journal</c>'s title check needs of the open notebooks (AD-21; backlog 27), from one <c>GetHierarchy</c> of all of
/// them at <c>sections</c> level.
/// </summary>
public static class OpenHierarchyNodes
{
    /// <summary>
    /// Every <c>one:Notebook</c> in <paramref name="hierarchyXml"/>, in document order, then the sections outside any. A section is protected as
    /// <see cref="EncryptedSections"/> decides, with the caller's <paramref name="underRoot"/> test. Throws
    /// <see cref="OneNoteXmlException"/> when the XML isn't well-formed.
    /// </summary>
    public static IReadOnlyList<OpenHierarchyNotebook> Find(string hierarchyXml, Func<string, bool> underRoot)
    {
        ArgumentNullException.ThrowIfNull(underRoot);
        var document = OneNoteXml.Parse(hierarchyXml);
        var notebooks = document.Descendants(OneNoteXml.One + "Notebook")
            .Select(notebook => new OpenHierarchyNotebook(
                (string?)notebook.Attribute("ID") ?? string.Empty,
                (string?)notebook.Attribute("path") ?? string.Empty,
                Nodes(notebook.Descendants(), underRoot)))
            .ToList();
        var loose = Nodes(document.Descendants().Where(e => !e.Ancestors(OneNoteXml.One + "Notebook").Any()), underRoot);
        if (loose.Count > 0)
        {
            notebooks.Add(new OpenHierarchyNotebook(string.Empty, string.Empty, loose));
        }

        return notebooks;
    }

    private static List<OpenHierarchyNode> Nodes(IEnumerable<XElement> elements, Func<string, bool> underRoot)
    {
        var nodes = new List<OpenHierarchyNode>();
        foreach (var element in elements)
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
                (string?)element.Attribute("path") ?? string.Empty,
                isSection,
                isSection && EncryptedSections.IsProtected(element, underRoot),
                !chain.Any(e => HierarchyElements.IsRecycleBin(e) || HierarchyElements.InRecycleBin(e)),
                [.. chain.Select(e => (string?)e.Attribute("name") ?? string.Empty)]));
        }

        return nodes;
    }
}
