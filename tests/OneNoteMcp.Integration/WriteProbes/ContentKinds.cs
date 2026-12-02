using System.Text.RegularExpressions;
using System.Xml.Linq;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Integration.WriteProbes;

/// <summary>
/// Backlog 46's pure parts, unit-tested in <c>ContentKindsTests</c> without OneNote: what content kinds an OE holds
/// (<see cref="Features"/>), the normalised page the restore check compares (<see cref="Normalise"/>,
/// <see cref="ComparePages"/>), and the hash diff that sorts changed keys into expected and unexpected
/// (<see cref="Diff"/>, <see cref="Verdict"/>). Every value here names kinds, attribute names, element names and
/// objectIDs only, never page text, so the rows built from it carry no content.
/// </summary>
internal static partial class ContentKinds
{
    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    /// <summary>The verdicts of the matrix (plan, I/O and Edge-Case Matrix).</summary>
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string WrongWarning = "wrong-warning";
    public const string Changed = "changed";
    public const string Skipped = "skipped";
    public const string UnstableRead = "unstable-read";

    /// <summary>
    /// Attributes the restore compare drops: the IDs (<c>ID</c>, <c>objectID</c>, <c>callbackID</c>), <c>pathCache</c>,
    /// and the dates, authorship, selection and view state the AD-17 hash leaves out too
    /// (<see cref="ElementHash.ExcludedAttributes"/>). Nothing else.
    /// </summary>
    public static readonly IReadOnlySet<string> DroppedAttributes = new HashSet<string>(
        ["ID", "objectID", "callbackID", "pathCache", .. ElementHash.ExcludedAttributes],
        StringComparer.Ordinal);

    // Elements inside an OE that the features below already cover, or that hold no content kind of their own.
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "T", "Tag", "List", "Bullet", "Number", "Table", "Columns", "Column", "Row", "Cell", "OEChildren", "Image", "Size",
        "Position", "CallbackID", "Data", "OCRData", "OCRText", "OCRToken", "InkDrawing", "InkWord", "InkParagraph",
        "InsertedFile", "MediaFile", "Meta", "MediaPlaylist", "MediaReference",
    };

    // --- Features -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The content kinds of <paramref name="oe"/>'s own content (nested OEs, in its OEChildren or in a table's cells,
    /// have their own), sorted and distinct: <c>tag:i{index}/t{type}</c> (with <c>:done</c> when ticked), <c>list:bullet:{n}</c>
    /// or <c>list:number:{sequence}:{format}</c>, <c>table</c> and its traits, <c>image</c> (<c>:alt</c>, <c>:ocr</c>),
    /// <c>ink:{element}</c>, <c>file</c>, <c>media</c>, <c>link:{kind}</c>, <c>dir:rtl</c>, <c>math</c>, <c>fmt:{kind}</c>,
    /// <c>align:{value}</c>, <c>style:{QuickStyleDef name}</c>, and <c>other:{element}</c> for any element not covered.
    /// TagDef and QuickStyleDef are looked up in <paramref name="oe"/>'s page.
    /// </summary>
    public static IReadOnlyList<string> Features(XElement oe)
    {
        ArgumentNullException.ThrowIfNull(oe);
        var page = oe.AncestorsAndSelf(One + "Page").FirstOrDefault();
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        var own = Own(oe).ToList();

        foreach (var tag in own.Where(e => e.Name == One + "Tag"))
        {
            var index = (string?)tag.Attribute("index") ?? "?";
            var type = page?.Elements(One + "TagDef").FirstOrDefault(d => (string?)d.Attribute("index") == index)?.Attribute("type")?.Value ?? "?";
            kinds.Add($"tag:i{index}/t{type}" + (IsTrue((string?)tag.Attribute("completed")) ? ":done" : string.Empty));
        }

        foreach (var bullet in own.Where(e => e.Name == One + "Bullet"))
        {
            kinds.Add($"list:bullet:{(string?)bullet.Attribute("bullet") ?? "?"}");
        }

        foreach (var number in own.Where(e => e.Name == One + "Number"))
        {
            kinds.Add($"list:number:{(string?)number.Attribute("numberSequence") ?? "?"}:{(string?)number.Attribute("numberFormat") ?? "?"}");
        }

        foreach (var table in own.Where(e => e.Name == One + "Table"))
        {
            kinds.Add("table");
            if (table.Descendants(One + "Cell").Any(c => c.Attribute("rowSpan") is not null || c.Attribute("colSpan") is not null))
            {
                kinds.Add("table:merged");
            }

            if (table.Descendants(One + "Table").Any())
            {
                kinds.Add("table:nested");
            }

            if (table.Elements(One + "Columns").Elements(One + "Column").Any(c => IsTrue((string?)c.Attribute("isLocked"))))
            {
                kinds.Add("table:locked-width");
            }

            if (string.Equals((string?)table.Attribute("bordersVisible"), "false", StringComparison.OrdinalIgnoreCase))
            {
                kinds.Add("table:no-borders");
            }

            if (IsTrue((string?)table.Attribute("hasHeaderRow")))
            {
                kinds.Add("table:header-row");
            }

            if (table.Descendants(One + "Cell").Any(c => c.Attribute("shadingColor") is not null))
            {
                kinds.Add("table:shading");
            }
        }

        foreach (var image in own.Where(e => e.Name == One + "Image"))
        {
            kinds.Add("image");
            if (image.Attribute("alt") is not null)
            {
                kinds.Add("image:alt");
            }

            if (image.Element(One + "OCRData") is not null)
            {
                kinds.Add("image:ocr");
            }
        }

        foreach (var ink in own.Where(e => e.Name == One + "InkDrawing" || e.Name == One + "InkWord" || e.Name == One + "InkParagraph"))
        {
            kinds.Add($"ink:{ink.Name.LocalName}");
        }

        if (own.Any(e => e.Name == One + "InsertedFile"))
        {
            kinds.Add("file");
        }

        if (own.Any(e => e.Name == One + "MediaFile"))
        {
            kinds.Add("media");
        }

        foreach (var text in own.Where(e => e.Name == One + "T").Select(t => t.Value))
        {
            foreach (Match link in Href().Matches(text))
            {
                kinds.Add($"link:{LinkKind(link.Groups["v"].Value)}");
            }

            if (Rtl().IsMatch(text))
            {
                kinds.Add("dir:rtl");
            }

            if (MathMarkup().IsMatch(text))
            {
                kinds.Add("math");
            }

            foreach (var (pattern, kind) in Formats)
            {
                if (pattern.IsMatch(text))
                {
                    kinds.Add($"fmt:{kind}");
                }
            }
        }

        if (oe.Attributes().Any(a => a.Name.LocalName.Equals("rtl", StringComparison.OrdinalIgnoreCase) && IsTrue(a.Value))
            || string.Equals((string?)oe.Attribute("dir"), "rtl", StringComparison.OrdinalIgnoreCase))
        {
            kinds.Add("dir:rtl");
        }

        if ((string?)oe.Attribute("alignment") is { Length: > 0 } alignment)
        {
            kinds.Add($"align:{alignment}");
        }

        if ((string?)oe.Attribute("quickStyleIndex") is { } styleIndex)
        {
            var name = page?.Elements(One + "QuickStyleDef").FirstOrDefault(d => (string?)d.Attribute("index") == styleIndex)?.Attribute("name")?.Value;
            kinds.Add($"style:{name ?? "i" + styleIndex}");
        }

        foreach (var other in own.Where(e => e.Name.Namespace != One || !Known.Contains(e.Name.LocalName)))
        {
            kinds.Add($"other:{other.Name.LocalName}");
        }

        return [.. kinds];
    }

    /// <summary>True when <paramref name="features"/> name nothing but a paragraph style: a plain text OE.</summary>
    public static bool IsPlain(IReadOnlyList<string> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        return features.All(f => f.StartsWith("style:", StringComparison.Ordinal));
    }

    /// <summary>The kinds of the objects placed directly on <paramref name="page"/> beside its Outlines (<c>page:Image</c>, <c>page:InkDrawing</c>…).</summary>
    public static IReadOnlyList<string> PageObjects(XElement page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return [.. page.Elements()
            .Where(e => e.Name != One + "Outline" && e.Name != One + "Title" && e.Name != One + "TagDef" && e.Name != One + "QuickStyleDef")
            .Select(e => $"page:{e.Name.LocalName}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>A link target's kind: <c>web</c>, <c>mail</c>, <c>onenote-web</c>, <c>onenote-local</c>, <c>file</c> or <c>other</c>.</summary>
    public static string LinkKind(string href)
    {
        ArgumentNullException.ThrowIfNull(href);
        var h = href.Trim();
        if (h.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || h.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "web";
        }

        if (h.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return "mail";
        }

        if (h.StartsWith("onenote:http", StringComparison.OrdinalIgnoreCase))
        {
            return "onenote-web";
        }

        if (h.StartsWith("onenote:", StringComparison.OrdinalIgnoreCase))
        {
            return "onenote-local";
        }

        if (h.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || (h.Length > 2 && h[1] == ':') || h.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "file";
        }

        return "other";
    }

    /// <summary>The descendants of <paramref name="oe"/> that are its own content: none inside a nested OE.</summary>
    private static IEnumerable<XElement> Own(XElement oe) =>
        oe.Descendants().Where(d => !d.AncestorsAndSelf().TakeWhile(a => a != oe).Any(a => a.Name == One + "OE"));

    private static readonly (Regex Pattern, string Kind)[] Formats =
    [
        (new Regex(@"font-weight:\s*bold", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "bold"),
        (new Regex(@"font-style:\s*italic", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "italic"),
        (new Regex(@"text-decoration:[^;'""]*underline", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "underline"),
        (new Regex(@"text-decoration:[^;'""]*line-through", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "strikethrough"),
        (new Regex(@"vertical-align:\s*super", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "superscript"),
        (new Regex(@"vertical-align:\s*sub", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "subscript"),
        (new Regex(@"background(-color)?:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "highlight"),
        (new Regex(@"(?<![-\w])color:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "color"),
        (new Regex(@"font-family:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "font"),
        (new Regex(@"font-size:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "size"),
    ];

    [GeneratedRegex(@"href\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Href();

    [GeneratedRegex(@"dir\s*=\s*[""']?rtl", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rtl();

    [GeneratedRegex(@"<(?:mml|m):\w", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MathMarkup();

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    // --- Keys -----------------------------------------------------------------------------------------------------

    /// <summary>The objectIDs of the hashed elements (OE, Outline) that hold the element with <paramref name="objectId"/>, nearest first.</summary>
    public static IReadOnlyList<string> AncestorKeys(XElement page, string objectId)
    {
        ArgumentNullException.ThrowIfNull(page);
        var element = ByObjectId(page, objectId) ?? throw new InvalidOperationException($"No element has objectID {objectId}.");
        return [.. element.Ancestors()
            .Where(a => a.Name == One + "OE" || a.Name == One + "Outline")
            .Select(a => (string?)a.Attribute("objectID"))
            .OfType<string>()];
    }

    /// <summary>The objectIDs of the OEs nested inside <paramref name="element"/> (its OEChildren and table cells).</summary>
    public static IReadOnlyList<string> DescendantKeys(XElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [.. element.Descendants(One + "OE").Select(e => (string?)e.Attribute("objectID")).OfType<string>()];
    }

    public static XElement? ByObjectId(XElement root, string objectId)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.DescendantsAndSelf().FirstOrDefault(e => (string?)e.Attribute("objectID") == objectId);
    }

    // --- Hash diff ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Compares two element-hash maps. <paramref name="mayChange"/> may change, <paramref name="mustGo"/> must be gone
    /// afterwards, exactly <paramref name="added"/> new keys are expected, and <paramref name="moving"/> (keys whose hash
    /// moved between two reads with no write, the stable-read step) are left out of the "unchanged" check. Every other
    /// changed, new, removed or kept key is unexpected.
    /// </summary>
    public static HashDiff Diff(
        IReadOnlyDictionary<string, string> before,
        IReadOnlyDictionary<string, string> after,
        IReadOnlySet<string>? mayChange = null,
        IReadOnlySet<string>? mustGo = null,
        int added = 0,
        IReadOnlySet<string>? moving = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        mayChange ??= new HashSet<string>();
        mustGo ??= new HashSet<string>();
        moving ??= new HashSet<string>();

        var changed = before.Keys.Where(k => after.TryGetValue(k, out var h) && h != before[k]).Order(StringComparer.Ordinal).ToList();
        var newKeys = after.Keys.Where(k => !before.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();
        var removed = before.Keys.Where(k => !after.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();

        var unexpected = new List<string>();
        unexpected.AddRange(changed.Where(k => !mayChange.Contains(k) && !moving.Contains(k)).Select(k => $"changed:{k}"));
        unexpected.AddRange(removed.Where(k => !mustGo.Contains(k)).Select(k => $"removed:{k}"));
        unexpected.AddRange(mustGo.Where(after.ContainsKey).Order(StringComparer.Ordinal).Select(k => $"kept:{k}"));
        if (newKeys.Count != added)
        {
            unexpected.Add($"added:{newKeys.Count} (expected {added})");
        }

        return new HashDiff(changed, newKeys, removed, unexpected);
    }

    /// <summary>
    /// One cell's verdict: <see cref="Fail"/> when the call failed (<paramref name="errorCode"/>), <see cref="Changed"/>
    /// when the diff found an unexpected change or the asked-for change didn't land, <see cref="WrongWarning"/> when it
    /// warned, else <see cref="Pass"/>.
    /// </summary>
    public static string Verdict(string? errorCode, IReadOnlyCollection<string> warningCodes, HashDiff? diff, bool landed = true)
    {
        ArgumentNullException.ThrowIfNull(warningCodes);
        if (errorCode is not null)
        {
            return Fail;
        }

        if (!landed || diff is { Unexpected.Count: > 0 })
        {
            return Changed;
        }

        return warningCodes.Count > 0 ? WrongWarning : Pass;
    }

    /// <summary>The keys whose hash differs between two reads made with no write between them.</summary>
    public static IReadOnlySet<string> Moving(IReadOnlyDictionary<string, string> first, IReadOnlyDictionary<string, string> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return first.Keys.Union(second.Keys)
            .Where(k => !first.TryGetValue(k, out var a) || !second.TryGetValue(k, out var b) || a != b)
            .ToHashSet(StringComparer.Ordinal);
    }

    // --- Restore compare -----------------------------------------------------------------------------------------

    /// <summary>
    /// A copy of <paramref name="page"/> without the <see cref="DroppedAttributes"/>, or any attribute AD-17's hash leaves out
    /// (<see cref="ElementHash.IsExcluded"/>, such as an unlocked column's <c>width</c>, which OneNote sizes itself), anywhere in it.
    /// </summary>
    public static XElement Normalise(XElement page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var copy = new XElement(page);
        foreach (var attribute in copy.DescendantsAndSelf().Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None && (DroppedAttributes.Contains(a.Name.LocalName) || ElementHash.IsExcluded(a))).ToList())
        {
            attribute.Remove();
        }

        return copy;
    }

    /// <summary>
    /// What differs between two pages once normalised (<see cref="Normalise"/>), as paths and reasons with no text:
    /// <c>Outline[1]/OEChildren[0]/OE[2]/T[0]: text</c>, <c>…: attributes alignment</c>, <c>…: children OE×3 vs OE×2</c>.
    /// Empty when they match. At most <paramref name="max"/> entries.
    /// </summary>
    public static IReadOnlyList<string> ComparePages(XElement expected, XElement actual, int max = 50)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        var differences = new List<string>();
        CompareElement(Normalise(expected), Normalise(actual), "Page", differences, max);
        return differences;
    }

    private static void CompareElement(XElement a, XElement b, string path, List<string> differences, int max)
    {
        if (differences.Count >= max)
        {
            return;
        }

        if (a.Name != b.Name)
        {
            differences.Add($"{path}: element {a.Name.LocalName} vs {b.Name.LocalName}");
            return;
        }

        var names = a.Attributes().Concat(b.Attributes()).Where(x => !x.IsNamespaceDeclaration).Select(x => x.Name).Distinct()
            .Where(n => (string?)a.Attribute(n) != (string?)b.Attribute(n))
            .Select(n => n.LocalName)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (names.Count > 0)
        {
            differences.Add($"{path}: attributes {string.Join(",", names)}");
        }

        var ca = a.Elements().ToList();
        var cb = b.Elements().ToList();
        if (ca.Count == 0 && cb.Count == 0)
        {
            if (a.Value != b.Value)
            {
                differences.Add($"{path}: text");
            }

            return;
        }

        if (!ca.Select(e => e.Name).SequenceEqual(cb.Select(e => e.Name)))
        {
            differences.Add($"{path}: children {Counts(ca)} vs {Counts(cb)}");
            return;
        }

        var seen = new Dictionary<XName, int>();
        for (var i = 0; i < ca.Count; i++)
        {
            var n = seen.TryGetValue(ca[i].Name, out var c) ? c : 0;
            seen[ca[i].Name] = n + 1;
            CompareElement(ca[i], cb[i], $"{path}/{ca[i].Name.LocalName}[{n}]", differences, max);
        }
    }

    private static string Counts(IEnumerable<XElement> elements) =>
        string.Join(",", elements.GroupBy(e => e.Name.LocalName).Select(g => $"{g.Key}x{g.Count()}"));
}

/// <summary>
/// <see cref="ContentKinds.Diff"/>'s result: the keys whose hash changed, the new keys, the removed keys, and the
/// unexpected ones (<c>changed:{id}</c>, <c>removed:{id}</c>, <c>kept:{id}</c>, <c>added:{n} (expected {m})</c>).
/// </summary>
internal sealed record HashDiff(IReadOnlyList<string> Changed, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Unexpected);
