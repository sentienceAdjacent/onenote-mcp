using System.Xml;

namespace OneNoteMcp.Xml;

/// <summary>
/// The compact page read (spine AD-4, epic "efficient page edits" P1): below the page's root element, the 2013 XSD
/// <c>EditedByAttributes</c> group (<c>author</c>, <c>authorInitials</c>, <c>authorResolutionID</c>, <c>lastModifiedBy</c>,
/// <c>lastModifiedByInitials</c>, <c>lastModifiedByResolutionID</c>, <c>creationTime</c>) and <c>lastModifiedTime</c> are
/// cut. Like <see cref="SentPositions"/>'s <c>z</c> cut, only unprefixed attributes on elements in the 2013 namespace
/// are cut, each with the whitespace before it, by text span: every other byte stays (CDATA, entities, line breaks),
/// the root keeps every attribute, and with nothing to cut the input string itself comes back. Never hash the result:
/// <see cref="ElementHash"/> covers the author attributes, so a basis always comes from the full read. Malformed XML
/// throws <see cref="OneNoteXmlException"/> with its position only.
/// </summary>
public static class CompactPage
{
    /// <summary>The attributes the compact read cuts below the root.</summary>
    public static IReadOnlySet<string> CutAttributes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "author",
        "authorInitials",
        "authorResolutionID",
        "lastModifiedBy",
        "lastModifiedByInitials",
        "lastModifiedByResolutionID",
        "creationTime",
        "lastModifiedTime",
    };

    /// <summary><paramref name="pageXml"/> with <see cref="CutAttributes"/> removed below the root, and nothing else changed.</summary>
    public static string Cut(string pageXml)
    {
        ArgumentNullException.ThrowIfNull(pageXml);

        var positions = new XmlPositions(pageXml);
        var cuts = new List<(int Start, int End)>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(pageXml), XmlPositions.ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element
                    || reader.Depth == 0
                    || reader.NamespaceURI != OneNoteXml.Namespace2013
                    || !reader.HasAttributes)
                {
                    continue;
                }

                while (reader.MoveToNextAttribute())
                {
                    if (reader.Prefix.Length == 0
                        && reader.NamespaceURI.Length == 0
                        && CutAttributes.Contains(reader.LocalName))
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
            return pageXml;
        }

        var builder = new System.Text.StringBuilder(pageXml.Length);
        var next = 0;
        foreach (var (start, end) in cuts)
        {
            builder.Append(pageXml, next, start - next);
            next = end;
        }

        builder.Append(pageXml, next, pageXml.Length - next);
        return builder.ToString();
    }
}
