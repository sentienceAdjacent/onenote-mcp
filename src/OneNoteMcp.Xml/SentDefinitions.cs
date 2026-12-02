using System.Text;
using System.Xml;

namespace OneNoteMcp.Xml;

/// <summary>The kind of definition a sent reference points at.</summary>
public enum DefinitionKind
{
    /// <summary>A <c>one:QuickStyleDef</c>, named by a <c>quickStyleIndex</c> attribute.</summary>
    QuickStyleDef,

    /// <summary>A <c>one:TagDef</c>, named by a <c>one:Tag</c>'s <c>index</c>.</summary>
    TagDef,
}

/// <summary>One definition a sent reference needs: its kind and its <c>index</c>, as a plain decimal number.</summary>
public sealed record DefinitionRef(DefinitionKind Kind, string Index);

/// <summary>
/// What <see cref="SentDefinitions.Complete"/> found. When <see cref="Undefined"/> is empty, <see cref="Xml"/> is the text to
/// send, with <see cref="Added"/> inserted; otherwise nothing was added, <see cref="Xml"/> is the input unchanged, and the
/// write must be refused.
/// </summary>
public sealed record SentDefinitionsResult(string Xml, IReadOnlyList<DefinitionRef> Added, IReadOnlyList<DefinitionRef> Undefined);

/// <summary>
/// Backlog 45 (spike 46; live check 2026-12-02): OneNote reads a sent line's <c>quickStyleIndex</c> and a sent
/// <c>one:Tag</c>'s <c>index</c> against the definitions in the same XML, not the page's. A tag without its
/// <c>one:TagDef</c> is refused (<c>InvalidXml</c>) and a styled line without its <c>one:QuickStyleDef</c> is reset to
/// Normal. So every definition the sent content references and the sent XML lacks is copied in from step 3's read, as the
/// read's own text, by text span (AD-4): the caller's bytes stay, and a definition the caller sent is never touched. Added
/// definitions go where the 2013 schema puts them: <c>one:TagDef</c>s after the sent ones and before anything else,
/// <c>one:QuickStyleDef</c>s after the sent ones and before any other child of the root. A reference that neither the sent
/// XML nor the read defines is reported, and then nothing is added. Indexes are never renumbered (backlog 44 is separate).
/// Malformed XML throws <see cref="OneNoteXmlException"/> with its position only.
/// </summary>
public static class SentDefinitions
{
    /// <summary>
    /// <paramref name="sentXml"/> with each definition its content references, and doesn't hold itself, copied from
    /// <paramref name="readXml"/>; with no read (a protected section without a read grant), nothing is added and every such
    /// reference is undefined. With nothing to add, the input string itself comes back.
    /// </summary>
    public static SentDefinitionsResult Complete(string sentXml, string? readXml)
    {
        ArgumentNullException.ThrowIfNull(sentXml);

        var sent = ScanSent(sentXml);
        var missing = sent.References.Where(r => !sent.Defined.Contains(r)).ToList();
        if (missing.Count == 0)
        {
            return new SentDefinitionsResult(sentXml, [], []);
        }

        var available = readXml is null ? new Dictionary<DefinitionRef, ReadDefinition>() : ReadDefinitions(readXml);
        var undefined = missing.Where(r => !available.ContainsKey(r)).ToList();
        if (undefined.Count > 0)
        {
            return new SentDefinitionsResult(sentXml, [], undefined);
        }

        // In the read's document order, so the page's own order is kept.
        var wanted = missing.ToHashSet();
        var added = available.Where(pair => wanted.Contains(pair.Key)).OrderBy(pair => pair.Value.Order).ToList();
        var tagDefs = new StringBuilder();
        var styleDefs = new StringBuilder();
        foreach (var (reference, definition) in added)
        {
            var text = WithPrefix(definition, sent.Prefix);
            (reference.Kind == DefinitionKind.TagDef ? tagDefs : styleDefs).Append(text);
        }

        var builder = new StringBuilder(sentXml.Length + tagDefs.Length + styleDefs.Length);
        builder.Append(sentXml, 0, sent.TagDefAt);
        builder.Append(tagDefs);
        builder.Append(sentXml, sent.TagDefAt, sent.StyleDefAt - sent.TagDefAt);
        builder.Append(styleDefs);
        builder.Append(sentXml, sent.StyleDefAt, sentXml.Length - sent.StyleDefAt);
        return new SentDefinitionsResult(builder.ToString(), [.. added.Select(pair => pair.Key)], []);
    }

    private sealed record SentScan(
        string Prefix,
        IReadOnlyList<DefinitionRef> References,
        HashSet<DefinitionRef> Defined,
        int TagDefAt,
        int StyleDefAt);

    private sealed record ReadDefinition(int Order, string Text, string Prefix, string LocalName);

    /// <summary>
    /// The sent root's prefix, every reference in first-seen order, the definitions the root holds, and where added
    /// definitions go: TagDefs before the root's first child that isn't a TagDef, QuickStyleDefs before its first child
    /// that is neither (else before the root's end tag).
    /// </summary>
    private static SentScan ScanSent(string xml)
    {
        var positions = new XmlPositions(xml);
        var references = new List<DefinitionRef>();
        var seen = new HashSet<DefinitionRef>();
        var defined = new HashSet<DefinitionRef>();
        string? prefix = null;
        int? tagDefAt = null;
        int? styleDefAt = null;
        var rootEnd = -1;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), XmlPositions.ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0)
                {
                    var end = positions.EndTagEnd(reader);
                    rootEnd = xml.LastIndexOf("</", end - 1, StringComparison.Ordinal);
                    continue;
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.Depth == 0)
                {
                    prefix = reader.Prefix;
                }

                var isOne = reader.NamespaceURI == OneNoteXml.Namespace2013;
                if (reader.Depth == 1)
                {
                    var definition = isOne ? KindOf(reader.LocalName) : null;
                    if (definition is { } kind)
                    {
                        if (Index(reader.GetAttribute("index")) is { } index)
                        {
                            defined.Add(new DefinitionRef(kind, index));
                        }
                    }

                    if (definition != DefinitionKind.TagDef)
                    {
                        tagDefAt ??= positions.StartTagStart(reader);
                    }

                    if (definition is null)
                    {
                        styleDefAt ??= positions.StartTagStart(reader);
                    }
                }

                if (reader.GetAttribute("quickStyleIndex") is { } style && Index(style) is { } styleIndex)
                {
                    Add(new DefinitionRef(DefinitionKind.QuickStyleDef, styleIndex));
                }

                if (isOne && reader.LocalName == "Tag" && Index(reader.GetAttribute("index")) is { } tagIndex)
                {
                    Add(new DefinitionRef(DefinitionKind.TagDef, tagIndex));
                }
            }
        }
        catch (XmlException ex)
        {
            throw XmlPositions.NotWellFormed(ex);
        }

        // A self-closing root holds nothing, so nothing references a definition and these offsets are never used.
        var fallback = rootEnd < 0 ? xml.Length : rootEnd;
        return new SentScan(prefix ?? string.Empty, references, defined, tagDefAt ?? fallback, styleDefAt ?? fallback);

        void Add(DefinitionRef reference)
        {
            if (seen.Add(reference))
            {
                references.Add(reference);
            }
        }
    }

    /// <summary>The read's root-level definitions by kind and index (the first of a repeated index wins), each as its own text.</summary>
    private static Dictionary<DefinitionRef, ReadDefinition> ReadDefinitions(string xml)
    {
        var positions = new XmlPositions(xml);
        var definitions = new Dictionary<DefinitionRef, ReadDefinition>();
        (DefinitionRef Ref, int Start, string Prefix, string LocalName)? open = null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), XmlPositions.ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1 && open is { } pending)
                {
                    Keep(pending.Ref, pending.Start, positions.EndTagEnd(reader), pending.Prefix, pending.LocalName);
                    open = null;
                    continue;
                }

                if (reader.NodeType != XmlNodeType.Element
                    || reader.Depth != 1
                    || reader.NamespaceURI != OneNoteXml.Namespace2013
                    || KindOf(reader.LocalName) is not { } kind
                    || Index(reader.GetAttribute("index")) is not { } index)
                {
                    continue;
                }

                var reference = new DefinitionRef(kind, index);
                var start = positions.StartTagStart(reader);
                if (reader.IsEmptyElement)
                {
                    Keep(reference, start, positions.StartTagEnd(start), reader.Prefix, reader.LocalName);
                }
                else
                {
                    open = (reference, start, reader.Prefix, reader.LocalName);
                }
            }
        }
        catch (XmlException ex)
        {
            throw XmlPositions.NotWellFormed(ex);
        }

        return definitions;

        void Keep(DefinitionRef reference, int start, int end, string prefix, string localName)
        {
            if (!definitions.ContainsKey(reference))
            {
                definitions.Add(reference, new ReadDefinition(definitions.Count, xml[start..end], prefix, localName));
            }
        }
    }

    /// <summary>
    /// The read definition's text, under the sent root's prefix for the 2013 namespace when the read used another one (a
    /// definition holds attributes only, so only its tag names change).
    /// </summary>
    private static string WithPrefix(ReadDefinition definition, string sentPrefix)
    {
        if (definition.Prefix == sentPrefix)
        {
            return definition.Text;
        }

        var readName = QName(definition.Prefix, definition.LocalName);
        var sentName = QName(sentPrefix, definition.LocalName);
        var text = "<" + sentName + definition.Text[(readName.Length + 1)..];
        var close = "</" + readName;
        var endTag = text.LastIndexOf(close, StringComparison.Ordinal);
        if (!text.EndsWith("/>", StringComparison.Ordinal) && endTag > 0)
        {
            text = string.Concat(text.AsSpan(0, endTag), "</", sentName, text.AsSpan(endTag + close.Length));
        }

        return text;

        static string QName(string prefix, string localName) => prefix.Length == 0 ? localName : prefix + ":" + localName;
    }

    private static DefinitionKind? KindOf(string localName) => localName switch
    {
        "QuickStyleDef" => DefinitionKind.QuickStyleDef,
        "TagDef" => DefinitionKind.TagDef,
        _ => null,
    };

    /// <summary>An <c>xsd:nonNegativeInteger</c> as plain decimal digits (<c>"007"</c> and <c>"+7"</c> are <c>"7"</c>); null if it isn't one.</summary>
    private static string? Index(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var digits = value.Trim();
        if (digits.StartsWith('+'))
        {
            digits = digits[1..];
        }

        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        digits = digits.TrimStart('0');
        return digits.Length == 0 ? "0" : digits;
    }
}
