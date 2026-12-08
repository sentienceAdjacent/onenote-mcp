using System.Xml;
using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>A file path a page write names (AD-7 user-gated file paths): the value, and where it sits.</summary>
/// <param name="Value">The attribute's value, exactly as sent.</param>
/// <param name="OwnerObjectId">
/// The <c>objectID</c> of the element the path belongs to: the element carrying the attribute, or, for a
/// <c>one:File</c>, its parent object. Null when that element has none: such a path is always new.
/// </param>
/// <param name="Element">The local name of the element carrying the attribute.</param>
/// <param name="Attribute">The attribute's local name: <c>path</c>, <c>pathSource</c> or <c>pathCache</c>.</param>
public sealed record SentFilePath(string Value, string? OwnerObjectId, string Element, string Attribute);

/// <summary>What a link the HTML check allows points at (backlog 47).</summary>
public enum LinkTargetKind
{
    /// <summary>A <c>file:</c> link: a file or folder on a local drive or a network share.</summary>
    File,

    /// <summary>An <c>onenote:</c> link to a notebook, section or page on a local drive or a network share.</summary>
    OneNote,
}

/// <summary>
/// Why the HTML stopgap refused a <c>one:T</c>'s HTML (GitHub #265): the first cause its scan hit, in the order its checks
/// run. A cause names a kind of problem only, never anything from the text.
/// </summary>
public enum HtmlRefusalCause
{
    /// <summary>An entity reference that doesn't decode, or text that still changes after five rounds of decoding.</summary>
    Entity,

    /// <summary>An equation comment that isn't OneNote's form or holds more than MathML presentation markup.</summary>
    Equation,

    /// <summary>A comment, declaration, CDATA section or processing instruction (<c>&lt;!</c>, <c>&lt;?</c>).</summary>
    Comment,

    /// <summary>A <c>&lt;</c> or <c>&lt;/</c> before a non-ASCII letter.</summary>
    NonAsciiTagStart,

    /// <summary>An end tag that isn't exactly an allowed name and then <c>&gt;</c>.</summary>
    EndTag,

    /// <summary>A tag outside the allowed list.</summary>
    Tag,

    /// <summary>An attribute outside the allowed list, or on a tag that may not carry it.</summary>
    Attribute,

    /// <summary>An attribute value with a backtick.</summary>
    AttributeBacktick,

    /// <summary>A <c>file:</c> URL anywhere but as an <c>a</c> tag's href, such as a link's visible text.</summary>
    FileOutsideLink,

    /// <summary>A <c>file:</c> link with a backslash, as sent or percent-decoded.</summary>
    FileLinkBackslash,

    /// <summary>A <c>file:</c> link in any other form the check doesn't allow.</summary>
    FileLinkForm,

    /// <summary>An <c>onenote:</c> link in a form the check doesn't allow.</summary>
    OneNoteLinkForm,

    /// <summary>Any other link that isn't an absolute http, https or mailto URL.</summary>
    Link,

    /// <summary>A style with a CSS function but an rgb or hsl colour, a backslash escape or an at-rule.</summary>
    Css,

    /// <summary>The scan didn't finish in time.</summary>
    ScanTimedOut,
}

/// <summary>
/// The target of a <c>file:</c> link or an <c>onenote:</c> link to a local or network notebook in a <c>one:T</c>'s HTML
/// (backlog 47): its kind, and its path percent-decoded with backslashes, <c>X:\…</c> or <c>\\host\share\…</c> (for
/// OneNote's relative copied form, its <c>base-path</c> and then its relative path). Nothing here is followed or opened.
/// </summary>
public sealed record LinkTarget(LinkTargetKind Kind, string Path)
{
    /// <summary>True when the path names a network share (<c>\\host\…</c>). A mapped drive letter is not seen here.</summary>
    public bool IsUnc => Path.StartsWith(@"\", StringComparison.Ordinal);
}

/// <summary>
/// The parts of a page write's step 1 that read its XML before the page is read (story 2.9 security review; AD-7, AD-16,
/// AD-17): the DOCTYPE-safe parse, whether it sends any <c>objectID</c> or page-level item, and which file paths it names and
/// which of them are new. Every parse prohibits DTD processing and uses no resolver.
/// </summary>
public static class PageWriteScan
{
    private static readonly XName File = OneNoteXml.One + "File";

    /// <summary>The attributes that name a file OneNote reads into the page.</summary>
    private static readonly HashSet<string> PathAttributes = new(StringComparer.Ordinal) { "path", "pathSource" };

    /// <summary>On these elements <c>pathCache</c> names a file too, so it is gated like <c>pathSource</c>.</summary>
    private static readonly HashSet<string> FileElements = new(StringComparer.Ordinal) { "InsertedFile", "MediaFile" };

    /// <summary>
    /// What a page write without a read grant may hold directly under the root (backlog 37): new content, and the style
    /// and tag definitions new content uses (Phill, 2026-12-01, Q1).
    /// </summary>
    private static readonly HashSet<XName> NewContentElements =
    [
        .. new[] { "Outline", "Image", "InkDrawing", "InsertedFile", "MediaFile", "QuickStyleDef", "TagDef" }.Select(name => OneNoteXml.One + name),
    ];

    private const string PathCache = "pathCache";

    /// <summary>
    /// The first check of a page write's step 1 (AD-16): null when <paramref name="xml"/> parses with DTD processing
    /// prohibited; otherwise the problem, as the schema gate reports it: a DOCTYPE, or the position where the XML stops
    /// being well-formed.
    /// </summary>
    public static SchemaProblem? ParseProblem(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (OneNoteXml.HasDoctype(xml))
        {
            return new SchemaProblem(0, 0, null) { IsDoctype = true };
        }

        try
        {
            OneNoteXml.Load(xml, LoadOptions.None);
            return null;
        }
        catch (XmlException ex)
        {
            return new SchemaProblem(ex.LineNumber, ex.LinePosition, null);
        }
    }

    /// <summary>True when any element of <paramref name="xml"/> carries a non-empty <c>objectID</c>. Well-formed XML only.</summary>
    public static bool SendsObjectId(string xml) =>
        OneNoteXml.Parse(xml).Descendants().Any(e => !string.IsNullOrEmpty((string?)e.Attribute("objectID")));

    /// <summary>
    /// True when <paramref name="xml"/> sends a page-level item OneNote could match to what is already on the page without
    /// an <c>objectID</c> (AD-17; backlog 37: an ID-less <c>one:Title</c> replaced the user's): any attribute of the root but
    /// <c>ID</c>, or any element directly under it but <see cref="NewContentElements"/>. Looks only at what is sent, never at
    /// the page. False for a root that isn't a 2013 <c>one:Page</c>, which <see cref="PageWriteCheck.Validate"/> refuses.
    /// Well-formed XML only.
    /// </summary>
    public static bool SendsPageLevelItem(string xml)
    {
        var root = OneNoteXml.Parse(xml).Root!;
        return root.Name == OneNoteXml.One + "Page"
            && (root.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != "ID")
                || root.Elements().Any(e => !NewContentElements.Contains(e.Name)));
    }

    /// <summary>
    /// Every file path <paramref name="xml"/> names, in document order: each <c>path</c> or <c>pathSource</c> attribute
    /// (no namespace) on any element, and <c>pathCache</c> on a <c>one:InsertedFile</c> or <c>one:MediaFile</c>. Empty
    /// values are skipped. Well-formed XML only.
    /// </summary>
    public static IReadOnlyList<SentFilePath> FilePaths(string xml)
    {
        var paths = new List<SentFilePath>();
        foreach (var element in OneNoteXml.Parse(xml).Descendants())
        {
            var fileElement = element.Name.Namespace == OneNoteXml.One && FileElements.Contains(element.Name.LocalName);
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration
                    || attribute.Name.Namespace != XNamespace.None
                    || attribute.Value.Length == 0
                    || !(PathAttributes.Contains(attribute.Name.LocalName) || (fileElement && attribute.Name.LocalName == PathCache)))
                {
                    continue;
                }

                paths.Add(new SentFilePath(attribute.Value, Owner(element), element.Name.LocalName, attribute.Name.LocalName));
            }
        }

        return paths;
    }

    /// <summary>
    /// The paths in <paramref name="sentXml"/> that are new (AD-7 as the 5.2 re-check words it): every path except one
    /// sent unchanged, with the same attribute, on the same existing element (the same owner <c>objectID</c>) as in
    /// <paramref name="readXml"/>. A path on an element without an <c>objectID</c> is always new, even when the same value
    /// is elsewhere on the page. With <paramref name="readXml"/> null (no read grant), every path is new.
    /// </summary>
    /// <param name="issued">
    /// True for a <c>pathCache</c> an earlier read by this server returned for that owner and element (Phill, 2026-11-12,
    /// after the live sitting's B3): OneNote names a new temp copy on every read, so the write's own read never matches
    /// what the caller read. Such a value isn't new while the same owner still holds the same kind of file element in
    /// <paramref name="readXml"/>. It is never asked about a <c>path</c> or <c>pathSource</c>.
    /// </param>
    public static IReadOnlyList<SentFilePath> NewFilePaths(string sentXml, string? readXml, Func<SentFilePath, bool>? issued = null)
    {
        var sent = FilePaths(sentXml);
        if (readXml is null)
        {
            return sent;
        }

        var read = FilePaths(readXml).Where(p => p.OwnerObjectId is not null).ToList();
        var onPage = read.Select(Key).ToHashSet(StringComparer.Ordinal);
        var cacheHolders = read.Where(p => p.Attribute == PathCache).Select(Holder).ToHashSet(StringComparer.Ordinal);
        return [.. sent.Where(p => p.OwnerObjectId is null || !(onPage.Contains(Key(p)) || IsIssuedCache(p)))];

        bool IsIssuedCache(SentFilePath p) =>
            issued is not null && p.Attribute == PathCache && cacheHolders.Contains(Holder(p)) && issued(p);
    }

    private static string Holder(SentFilePath path) => string.Join('\n', path.OwnerObjectId, path.Element);

    private static string Key(SentFilePath path) => string.Join('\n', path.OwnerObjectId, path.Element, path.Attribute, path.Value);

    // --- The HTML stopgap (Phill, 2026-11-12, until the html-local-ref probe runs) ---------------------------------------

    private static readonly XName HtmlBlock = OneNoteXml.One + "HTMLBlock";
    private static readonly XName T = OneNoteXml.One + "T";
    private static readonly XName OE = OneNoteXml.One + "OE";

    /// <summary>
    /// The HTML stopgap's findings in <paramref name="sentXml"/> (Phill, 2026-11-12): how many <c>one:HTMLBlock</c>
    /// elements it sends, and how many <c>one:T</c> texts hold HTML it refuses (<see cref="HasRefusedHtml"/>). An
    /// HTMLBlock or a text sent back unchanged on the same existing element (the same nearest owner <c>objectID</c>, the
    /// same content) as in <paramref name="readXml"/> doesn't count; with <paramref name="readXml"/> null (no read grant)
    /// everything counts. Counts only: the texts never leave this method. Well-formed XML only.
    /// </summary>
    public static (int HtmlBlocks, int RefusedTexts) HtmlProblems(string sentXml, string? readXml)
    {
        var (blocks, refused) = HtmlScan(sentXml, readXml);
        return (blocks, refused.Count);
    }

    /// <summary>
    /// Why the texts <see cref="HtmlProblems"/> counts as refused were refused (GitHub #265): each distinct
    /// <see cref="HtmlRefusalCause"/>, the first one the scan hit in each text, in document order. Causes only: the texts
    /// never leave this method. Well-formed XML only.
    /// </summary>
    public static IReadOnlyList<HtmlRefusalCause> RefusedHtmlCauses(string sentXml, string? readXml) =>
        [.. HtmlScan(sentXml, readXml).Refused.Distinct()];

    /// <summary>
    /// The one scan behind <see cref="HtmlProblems"/> and <see cref="RefusedHtmlCauses"/>, so they can't drift: the count of
    /// new or changed HTMLBlocks, and the cause for each new or changed refused text, in document order.
    /// <para>
    /// Efficient page edits (spine AD-7, Q7 and Q8): a text on an OE with the same <c>objectID</c> as on the read is
    /// unchanged when its HTML equals the read's exactly, or when both equal in <see cref="HtmlStopgap.ComparableText"/>'s
    /// form (whitespace inside start tags, where both tag scans agree). A changed text is scanned with its OE's existing
    /// <c>onenote:</c> links on the read (<see cref="HtmlStopgap.ReadHrefs"/>), which pass the link-form check only.
    /// Without a read there is nothing unchanged and nothing existing.
    /// </para>
    /// </summary>
    private static (int Blocks, List<HtmlRefusalCause> Refused) HtmlScan(string sentXml, string? readXml)
    {
        var sent = OneNoteXml.Parse(sentXml);
        var read = readXml is null ? null : OneNoteXml.Parse(readXml);

        var readBlocks = read?.Descendants(HtmlBlock).Select(BlockKey).OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
        var blocks = sent.Descendants(HtmlBlock).Count(b => BlockKey(b) is not { } key || !readBlocks.Contains(key));

        var readTexts = new HashSet<string>(StringComparer.Ordinal);
        var readComparable = new HashSet<string>(StringComparer.Ordinal);
        var readHrefs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var t in read?.Descendants(T) ?? [])
        {
            if (OeId(t) is not { } id)
            {
                continue;
            }

            readTexts.Add(id + "\n" + t.Value);
            if (HtmlStopgap.ComparableText(t.Value) is { } comparable)
            {
                readComparable.Add(id + "\n" + comparable);
            }

            if (HtmlStopgap.ReadHrefs(t.Value) is { Count: > 0 } hrefs)
            {
                if (!readHrefs.TryGetValue(id, out var set))
                {
                    readHrefs[id] = set = new HashSet<string>(StringComparer.Ordinal);
                }

                set.UnionWith(hrefs);
            }
        }

        var refused = new List<HtmlRefusalCause>();
        foreach (var t in sent.Descendants(T))
        {
            var id = OeId(t);
            if (id is not null && (readTexts.Contains(id + "\n" + t.Value)
                || (HtmlStopgap.ComparableText(t.Value) is { } comparable && readComparable.Contains(id + "\n" + comparable))))
            {
                continue; // unchanged on the same existing element
            }

            IReadOnlyCollection<string> existing = id is not null && readHrefs.TryGetValue(id, out var hrefs) ? hrefs : [];
            if (HtmlStopgap.Refusal(t.Value, existing) is { } cause)
            {
                refused.Add(cause);
            }
        }

        return (blocks, refused);
    }

    /// <summary>
    /// True when <paramref name="text"/> (a <c>one:T</c>'s HTML) is refused by the deny-by-default stopgap: a
    /// <c>file:</c> URL anywhere but as an allowed link's href, a resource-loading tag, a URL that isn't an absolute http,
    /// https, mailto or allowed onenote URL or a file: or onenote: link to a local or network target (backlog 47), or CSS
    /// that could load something, at any stage of entity decoding. The rules are on <see cref="HtmlStopgap"/>.
    /// </summary>
    public static bool HasRefusedHtml(string text) => HtmlStopgap.IsRefused(text);

    /// <summary>
    /// Why <see cref="HasRefusedHtml"/> refuses <paramref name="text"/> (GitHub #265): the first cause the scan hits, or null
    /// when it passes.
    /// </summary>
    public static HtmlRefusalCause? RefusedHtmlCause(string text) => HtmlStopgap.Refusal(text);

    /// <summary>
    /// Every link target the <c>one:T</c> texts of <paramref name="xml"/> name (backlog 47): each <c>file:</c> link and
    /// each <c>onenote:</c> link to a local or network notebook that the HTML check allows, once each by kind and path
    /// (ignoring case), in document order. Well-formed XML only.
    /// </summary>
    public static IReadOnlyList<LinkTarget> LinkTargets(string xml)
    {
        var targets = new List<LinkTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in OneNoteXml.Parse(xml).Descendants(T))
        {
            foreach (var target in HtmlStopgap.LinkTargets(text.Value))
            {
                if (seen.Add(LinkKey(target)))
                {
                    targets.Add(target);
                }
            }
        }

        return targets;
    }

    /// <summary>
    /// The link targets in <paramref name="sentXml"/> that are new (backlog 47, Phill, 2026-12-02, Q2): every one that no
    /// real link (an <c>a</c> tag's href, not escaped text) in any <c>one:T</c> of <paramref name="readXml"/> names, by
    /// kind and path, ignoring case. With
    /// <paramref name="readXml"/> null (no read grant), every one is new.
    /// </summary>
    public static IReadOnlyList<LinkTarget> NewLinkTargets(string sentXml, string? readXml)
    {
        var sent = LinkTargets(sentXml);
        if (readXml is null || sent.Count == 0)
        {
            return sent;
        }

        // The read side names only real links, found in the HTML as OneNote returned it (HtmlStopgap.ReadLinkTargets).
        var onPage = OneNoteXml.Parse(readXml).Descendants(T).SelectMany(t => HtmlStopgap.ReadLinkTargets(t.Value))
            .Select(LinkKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. sent.Where(t => !onPage.Contains(LinkKey(t)))];
    }

    private static string LinkKey(LinkTarget target) => target.Kind + "\n" + target.Path;

    /// <summary>An HTMLBlock's identity for the exemption: its nearest owner's <c>objectID</c> and its content; null without an owner.</summary>
    private static string? BlockKey(XElement block) =>
        NearestObjectId(block) is { } owner ? owner + "\n" + block.ToString(SaveOptions.DisableFormatting) : null;

    /// <summary>The <c>objectID</c> of the OE a text sits in, its identity for the exemption; null when the OE has none.</summary>
    private static string? OeId(XElement text) =>
        text.Parent is { } oe && oe.Name == OE && (string?)oe.Attribute("objectID") is { Length: > 0 } id ? id : null;

    private static string? NearestObjectId(XElement element) =>
        element.Ancestors().Select(a => (string?)a.Attribute("objectID")).FirstOrDefault(id => !string.IsNullOrEmpty(id));

    /// <summary>
    /// The element's own <c>objectID</c>; for a <c>one:File</c>, its parent object's. A <c>one:InsertedFile</c> or
    /// <c>one:MediaFile</c> without one (as OneNote writes them: live sitting, 2026-11-12) belongs to the OE holding it.
    /// </summary>
    private static string? Owner(XElement element)
    {
        if (element.Name == File)
        {
            return ObjectId(element.Parent);
        }

        return ObjectId(element)
            ?? (element.Name.Namespace == OneNoteXml.One && FileElements.Contains(element.Name.LocalName) && element.Parent?.Name == OneNoteXml.One + "OE"
                ? ObjectId(element.Parent)
                : null);
    }

    private static string? ObjectId(XElement? element) => (string?)element?.Attribute("objectID") is { Length: > 0 } id ? id : null;
}
