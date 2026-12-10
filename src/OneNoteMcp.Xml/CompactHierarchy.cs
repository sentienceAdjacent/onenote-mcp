using System.Xml;

namespace OneNoteMcp.Xml;

/// <summary>
/// The compact hierarchy listing (spine AD-4, #324): on every <c>one:Notebook</c>, <c>one:SectionGroup</c>,
/// <c>one:Section</c> and <c>one:Page</c> in the 2013 namespace, the root included, only <see cref="KeptAttributes"/>
/// stay; every other unprefixed attribute (<c>path</c>, <c>lastModifiedTime</c>, <c>dateTime</c>, <c>color</c>, and any
/// OneNote adds later) is cut with the whitespace before it, by text span, as <see cref="CompactPage"/> cuts. Every other
/// byte stays as OneNote returned it: namespace declarations, prefixed or namespaced attributes, other elements
/// (<c>one:Notebooks</c>, <c>one:OpenSections</c>, <c>one:UnfiledNotes</c>, <c>one:Meta</c>) and text. With nothing to
/// cut the input string itself comes back. Malformed XML throws <see cref="OneNoteXmlException"/> with its position only.
/// </summary>
public static class CompactHierarchy
{
    /// <summary>
    /// The attributes a compact listing keeps: identity (<c>ID</c>, <c>name</c>, <c>nickname</c>) and the flags that change
    /// what an item is (a subpage, a recycle-bin item, a locked or password-protected section, a read-only notebook).
    /// </summary>
    public static IReadOnlySet<string> KeptAttributes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "ID",
        "name",
        "nickname",
        "pageLevel",
        "isInRecycleBin",
        "isRecycleBin",
        "isDeletedPages",
        "locked",
        "encrypted",
        "readOnly",
    };

    /// <summary>The hierarchy elements the cut applies to; everything else is left alone.</summary>
    private static readonly HashSet<string> NodeElements = new(StringComparer.Ordinal)
    {
        "Notebook",
        "SectionGroup",
        "Section",
        "Page",
    };

    /// <summary><paramref name="hierarchyXml"/> with every attribute but <see cref="KeptAttributes"/> removed from its hierarchy nodes, and nothing else changed.</summary>
    public static string Cut(string hierarchyXml)
    {
        ArgumentNullException.ThrowIfNull(hierarchyXml);

        var positions = new XmlPositions(hierarchyXml);
        var cuts = new List<(int Start, int End)>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(hierarchyXml), XmlPositions.ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element
                    || reader.NamespaceURI != OneNoteXml.Namespace2013
                    || !NodeElements.Contains(reader.LocalName)
                    || !reader.HasAttributes)
                {
                    continue;
                }

                while (reader.MoveToNextAttribute())
                {
                    // A namespace declaration is prefixed (xmlns:one) or has the xmlns namespace (a default xmlns).
                    if (reader.Prefix.Length == 0
                        && reader.NamespaceURI.Length == 0
                        && !KeptAttributes.Contains(reader.LocalName))
                    {
                        cuts.Add(positions.AttributeSpan(reader));
                    }
                }

                reader.MoveToElement();
            }
        }
        catch (XmlException ex)
        {
            throw XmlPositions.NotWellFormed(ex);
        }

        if (cuts.Count == 0)
        {
            return hierarchyXml;
        }

        var builder = new System.Text.StringBuilder(hierarchyXml.Length);
        var next = 0;
        foreach (var (start, end) in cuts)
        {
            builder.Append(hierarchyXml, next, start - next);
            next = end;
        }

        builder.Append(hierarchyXml, next, hierarchyXml.Length - next);
        return builder.ToString();
    }
}
