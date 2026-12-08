using System.Globalization;
using System.Text.RegularExpressions;

namespace OneNoteMcp.Xml;

/// <summary>
/// The HTML stopgap's scan of one <c>one:T</c>'s HTML (Phill, 2026-11-12, until the <c>html-local-ref</c> probe shows
/// what OneNote fetches). An allowlist (Phill, 2026-11-12, after the bypass review of <c>e0ba25b</c>): an entity .NET can't decode left after the last stage refuses the text, and at every stage
/// of entity decoding, the text is refused for a <c>file:</c> URL anywhere but as the href of an <c>a</c> tag (backlog 47), a comment (but an equation, below), declaration or processing instruction
/// (<c>&lt;!</c>, <c>&lt;?</c>), or any tag or attribute outside the small set OneNote's own page text uses
/// (<see cref="AllowedTags"/>, <see cref="GlobalAttributes"/>, <c>href</c> on <c>a</c>, and <c>face</c>, <c>size</c>,
/// <c>color</c> on <c>font</c>). An attribute value is refused for a backtick (old IE quotes with it), an entity
/// reference .NET can't decode left after the last stage (such as <c>&amp;lpar;</c>), an <c>href</c> that isn't an
/// absolute http, https or mailto URL, an allowed <c>onenote:</c> link, or a <c>file:</c> link or <c>onenote:</c> link to
/// a local or network notebook in the forms <see cref="LocalLink"/> allows (backlog 47), or a <c>style</c> with any CSS function but
/// an rgb or hsl colour (so no <c>url()</c>), a backslash escape or an at-rule. Text that still changes after five
/// rounds of decoding is refused. Tags are found twice, by an HTML5-style tokenizer (quotes, <c>/</c> separators) and
/// by a plain regex scan, and both results count. Refusing too much is the safe failure here.
/// <para>
/// Backlog 48 (Phill, Inbox, 2026-12-02): the one comment allowed is OneNote's equation form,
/// <c>&lt;!--[if mathML]&gt;&lt;math …&gt;…&lt;/math&gt;&lt;![endif]--&gt;</c>, where an HTML5 tokenizer sees a comment in text
/// (never inside a tag), at any stage, when its inside passes <see cref="IsRefusedMathMl"/>: MathML 3 presentation
/// elements and attributes only, no URL, no comment, CDATA or declaration inside. The rest of the scan then sees the
/// equation's text in its place. The equation itself is never changed.
/// </para>
/// </summary>
internal static class HtmlStopgap
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>
    /// Every regex here stops after this long (review of backlog 48); a timeout refuses the text (<see cref="IsRefused(string)"/>)
    /// or names no read link target (<see cref="ReadLinkTargets"/>).
    /// </summary>
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>The tags OneNote's own page text uses: inline formatting, paragraphs, line breaks and links.</summary>
    private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "b", "br", "cite", "code", "del", "em", "font", "i", "ins", "p", "s", "small", "span", "strike", "strong",
        "sub", "sup", "u",
    };

    /// <summary>The attributes any allowed tag may carry.</summary>
    private static readonly HashSet<string> GlobalAttributes = new(StringComparer.OrdinalIgnoreCase) { "style", "lang", "dir" };

    /// <summary>The attributes only <c>font</c> may carry.</summary>
    private static readonly HashSet<string> FontAttributes = new(StringComparer.OrdinalIgnoreCase) { "face", "size", "color" };

    /// <summary>The only CSS functions a style attribute may call: colours, which never load anything.</summary>
    private static readonly HashSet<string> CssFunctions = new(StringComparer.OrdinalIgnoreCase) { "rgb", "rgba", "hsl", "hsla" };

    private static readonly Regex FileUrl = new("(?<![a-z0-9+.-])file:", Options, MatchTimeout);

    /// <summary>A comment, conditional comment, declaration, CDATA section or processing instruction.</summary>
    private static readonly Regex MarkupDeclaration = new("<[!?]", Options, MatchTimeout);

    /// <summary>
    /// A <c>&lt;</c> or <c>&lt;/</c> before a non-ASCII letter: neither scan sees a tag there, but a parser that upper-cases
    /// with Unicode rules may (dotless i makes <c>IMG</c>, long s makes <c>STYLE</c>).
    /// </summary>
    private static readonly Regex NonAsciiTagStart = new(@"</?(?![a-zA-Z])\p{L}", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>
    /// An end tag that isn't exactly an allowed name and then <c>&gt;</c>: HTML5 drops end-tag attributes, a legacy parser
    /// may not, and <c>&lt;/br …&gt;</c> becomes a start tag.
    /// </summary>
    private static readonly Regex DisallowedEndTag = new(
        @"</(?!(?:a|b|br|cite|code|del|em|font|i|ins|p|s|small|span|strike|strong|sub|sup|u)\s*>)", Options, MatchTimeout);

    /// <summary>The only <c>mailto:</c> query keys allowed: no <c>attach</c>, which some mail clients honour with local paths.</summary>
    private static readonly HashSet<string> MailtoKeys = new(StringComparer.OrdinalIgnoreCase) { "subject", "body", "cc", "bcc", "to" };

    /// <summary>A named reference left after the last decoding stage: one .NET doesn't know, which an HTML5 parser may.</summary>
    private static readonly Regex UnknownReference = new("&[a-z][a-z0-9]*;", Options, MatchTimeout);

    private static readonly Regex AllowedUrl = new("^(?:https?://|mailto:)", Options, MatchTimeout);

    /// <summary>An <c>onenote:</c> link: an optional web-notebook address (with a host), then an optional <c>#</c> part.</summary>
    private static readonly Regex OneNoteLink = new(
        @"^onenote:(?<web>https?://[a-z0-9-]+(?:\.[a-z0-9-]+)+(?::[0-9]+)?(?:[/?][^#]*)?)?(?:#(?<fragment>.*))?$", Options | RegexOptions.Singleline, MatchTimeout);

    /// <summary>The scheme and host at the start of a web-notebook address, so the path checks look only at what follows.</summary>
    private static readonly Regex WebAuthority = new("^https?://[^/?#]*", Options, MatchTimeout);

    /// <summary>What lets an onenote: link name a notebook file: base-path, a backslash, //, a .. segment, file: or a drive.</summary>
    private static readonly Regex OneNotePathMarker = new(
        @"base-path|\\|//|file:|(?:^|[/=&])\.\.(?:[/&?]|$)|(?<![a-z0-9])[a-z]:[\\/]", Options, MatchTimeout);

    /// <summary>The parameters OneNote's own page links carry after the title: GUID ids, a short hex index, and <c>end</c>.</summary>
    private static readonly Regex OneNoteParameter = new(
        @"^(?:(?:section-id|page-id|object-id)=\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}|[0-9a-f]{1,8}|end)$", Options, MatchTimeout);

    private static readonly Regex ParameterSeparator = new("&(?:amp;)?", Options, MatchTimeout);

    private static readonly Regex NaiveTag = new("<([a-zA-Z][^\\s/>]*)([^>]*)(?:>|$)", RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex NaiveAttribute = new(
        """([^\s"'=<>/]+)(?:\s*=\s*(?:"([^"]*)"?|'([^']*)'?|([^\s>]*)))?""", RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex NumericReference = new("&#(?:[xX]([0-9a-fA-F]+)|([0-9]+));?", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>
    /// The named references that change the markup, in any case (HTML5 has <c>&amp;LT;</c>, <c>&amp;GT;</c>,
    /// <c>&amp;AMP;</c>, <c>&amp;QUOT;</c>, which .NET doesn't decode), with a semicolon or, as legacy references,
    /// without one whatever follows (in text HTML5 decodes <c>&amp;ltimg</c> to <c>&lt;img</c>; in an attribute it
    /// wouldn't, but decoding more only shows the scan more).
    /// </summary>
    private static readonly Regex LegacyReference = new("&(lt|gt|quot|amp);?", Options, MatchTimeout);

    /// <summary>
    /// OneNote's equation form (backlog 48; live read 2026-12-02): a downlevel-hidden conditional comment holding MathML,
    /// matched exactly as OneNote writes it, ending at the first <c>&lt;![endif]--&gt;</c>.
    /// </summary>
    private static readonly Regex MathMlComment = new(
        @"<!--\[if mathML\]>(?>[ \t\r\n\f]*)(?<math><math.*?</math(?>[ \t\r\n\f]*)>)(?>[ \t\r\n\f]*)<!\[endif\]-->", RegexOptions.CultureInvariant | RegexOptions.Singleline, MatchTimeout);

    private const string MathMlNamespace = "http://www.w3.org/1998/Math/MathML";

    /// <summary>
    /// MathML 3 presentation elements, without <c>mglyph</c> (it loads an image), <c>maction</c> (it acts on events) and the
    /// annotation elements (<c>semantics</c>, <c>annotation</c>, <c>annotation-xml</c>, which can carry other markup).
    /// </summary>
    private static readonly HashSet<string> MathElements = new(StringComparer.Ordinal)
    {
        "math", "mi", "mn", "mo", "mtext", "mspace", "ms", "mrow", "mfrac", "msqrt", "mroot", "mstyle", "merror", "mpadded",
        "mphantom", "mfenced", "menclose", "msub", "msup", "msubsup", "munder", "mover", "munderover", "mmultiscripts",
        "mprescripts", "none", "mtable", "mtr", "mlabeledtr", "mtd", "maligngroup", "malignmark", "mstack", "mlongdiv",
        "msgroup", "msrow", "mscarries", "mscarry", "msline",
    };

    /// <summary>
    /// MathML 3 presentation attributes that only lay out or style the equation: none names a URL, a script, a class, an id
    /// or CSS. <c>xmlns</c> is allowed only on <c>math</c>, and only as the MathML namespace.
    /// </summary>
    private static readonly HashSet<string> MathAttributes = new(StringComparer.Ordinal)
    {
        "display", "mathvariant", "mathsize", "mathcolor", "mathbackground", "dir", "displaystyle", "scriptlevel",
        "stretchy", "fence", "separator", "form", "lspace", "rspace", "accent", "accentunder", "largeop", "movablelimits",
        "symmetric", "minsize", "maxsize", "linethickness", "numalign", "denomalign", "bevelled", "columnalign", "rowalign",
        "rowspacing", "columnspacing", "columnlines", "rowlines", "frame", "framespacing", "equalrows", "equalcolumns",
        "columnspan", "rowspan", "columnwidth", "width", "height", "depth", "voffset", "notation", "open", "close",
        "separators", "align", "side", "minlabelspacing", "subscriptshift", "superscriptshift", "lquote", "rquote",
        "linebreak", "groupalign", "alignmentscope", "charalign", "charspacing", "stackalign", "longdivstyle", "position",
        "shift", "location", "crossout", "scriptsizemultiplier", "scriptminsize", "infixlinebreakstyle", "decimalpoint",
    };

    /// <summary>An end tag in an equation that isn't exactly an allowed MathML name and then <c>&gt;</c>.</summary>
    private static readonly Regex DisallowedMathEndTag = new(
        @"</(?!(?:" + string.Join('|', MathElements.OrderByDescending(e => e.Length)) + @")[ \t\r\n\f]*>)", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>The <c>math</c> end tag closing an equation, ASCII whitespace allowed before its <c>&gt;</c>.</summary>
    private static readonly Regex MathEnd = new(@"</math[ \t\r\n\f]*>\z", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>Any tag, start or end, removed to leave an equation's text.</summary>
    private static readonly Regex AnyTag = new("<[^>]*>?", RegexOptions.CultureInvariant, MatchTimeout);

    private sealed record Tag(string Name, IReadOnlyList<(string Name, string? Value)> Attributes);

    public static bool IsRefused(string text) => Refusal(text) is not null;

    /// <summary>
    /// Why the scan refuses <paramref name="text"/>: the first cause it hits, in the order the checks run, or null when it
    /// passes (GitHub #265). <see cref="IsRefused(string)"/> is exactly this being non-null.
    /// </summary>
    public static HtmlRefusalCause? Refusal(string text) => Refusal(text, []);

    /// <summary>
    /// <see cref="Refusal(string)"/>, with the existing links of the text's OE (efficient page edits Q8, spine AD-7): the
    /// raw <c>onenote:</c> href values <see cref="ReadHrefs"/> found in the same OE on the page as read. At text decoding
    /// stage k, an href equal to one of them decoded k times (clamped to its last stage) skips the link-form part of the
    /// allowlist, but is still refused for a hidden character (<see cref="HasHidden"/>) at any stage, as sent after
    /// <see cref="TrimmedUrl"/> or fully percent-decoded, or for a value that doesn't stop percent-decoding. Every other
    /// check applies as before. An empty collection is exactly <see cref="Refusal(string)"/>.
    /// </summary>
    public static HtmlRefusalCause? Refusal(string text, IReadOnlyCollection<string> existingHrefs)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(existingHrefs);
        try
        {
            return RefusalOfText(text, existingHrefs);
        }
        catch (RegexMatchTimeoutException)
        {
            return HtmlRefusalCause.ScanTimedOut; // a scan that can't finish in time refuses the text (review of backlog 48)
        }
    }

    /// <summary>
    /// <paramref name="text"/> (a <c>one:T</c>'s HTML) in the form the unchanged-text rule compares (efficient page edits
    /// Q7, spine AD-7): inside each start tag, every run of whitespace (space, tab, CR, LF, form feed) outside a quoted
    /// attribute value becomes one space. Text outside start tags, end tags and quoted values stay exactly as they are.
    /// Null when the HTML5-style tokenizer and the plain tag scan don't find the same start tags at the same places (so a
    /// quoted <c>&amp;gt;</c>, a comment or an equation makes the text compare only exactly), or when a scan times out.
    /// For comparison only: the bytes sent are never changed.
    /// </summary>
    public static string? ComparableText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var tags = new List<(int Start, int End)>();
            var quoted = new List<(int Start, int End)>();
            Tokenize(text, startTags: tags, quotedValues: quoted);
            var naive = NaiveTag.Matches(text).Select(m => (m.Index, m.Index + m.Length));
            if (!tags.SequenceEqual(naive))
            {
                return null;
            }

            var collapsible = new bool[text.Length];
            foreach (var (start, end) in tags)
            {
                Array.Fill(collapsible, true, start, end - start);
            }

            foreach (var (start, end) in quoted)
            {
                Array.Fill(collapsible, false, start, end - start);
            }

            var result = new System.Text.StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (!collapsible[i] || !IsSpace(text[i]))
                {
                    result.Append(text[i]);
                    continue;
                }

                result.Append(' ');
                while (i + 1 < text.Length && collapsible[i + 1] && IsSpace(text[i + 1]))
                {
                    i++;
                }
            }

            return result.ToString();
        }
        catch (RegexMatchTimeoutException)
        {
            return null; // no normalised match: the text compares only exactly
        }
    }

    /// <summary>
    /// The raw <c>href</c> values of the real <c>onenote:</c> links in <paramref name="text"/> as OneNote returned it
    /// (efficient page edits Q8): each value of an <c>a</c> tag's href that, read as <see cref="TrimmedUrl"/> reads it,
    /// starts with <c>onenote:</c>, found by one parse with no extra round of decoding of the text, and only when both
    /// scans see it (as <see cref="ReadLinkTargets"/> does). Empty on a scan timeout: counting less only refuses more.
    /// </summary>
    public static IReadOnlyList<string> ReadHrefs(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var tokenized = OneNoteHrefs(Tokenize(text));
            var naive = OneNoteHrefs(NaiveTags(text));
            return [.. tokenized.Where(naive.Contains).Distinct(StringComparer.Ordinal)];
        }
        catch (RegexMatchTimeoutException)
        {
            return [];
        }

        static List<string> OneNoteHrefs(IEnumerable<Tag> tags) =>
            [.. tags.Where(t => t.Name.Equals("a", StringComparison.OrdinalIgnoreCase))
                .SelectMany(t => t.Attributes)
                .Where(a => a.Name.Equals("href", StringComparison.OrdinalIgnoreCase) && a.Value is not null && IsOneNoteHref(a.Value))
                .Select(a => a.Value!)];
    }

    private static bool IsOneNoteHref(string value) => TrimmedUrl(value).StartsWith("onenote:", StringComparison.OrdinalIgnoreCase);

    private static readonly IReadOnlySet<string> NoHrefs = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The existing hrefs as they read at text decoding stage <paramref name="stage"/>: each raw value decoded that many
    /// times, clamped to its last stage, kept only while it is still an <c>onenote:</c> link. A value that never stops
    /// changing counts as nothing.
    /// </summary>
    private static IReadOnlySet<string> ExistingAt(IReadOnlyCollection<string> hrefs, int stage)
    {
        if (hrefs.Count == 0)
        {
            return NoHrefs;
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var href in hrefs)
        {
            if (Stages(href) is { } stages && stages[Math.Min(stage, stages.Count - 1)] is var value && IsOneNoteHref(value))
            {
                set.Add(value);
            }
        }

        return set;
    }

    private static HtmlRefusalCause? RefusalOfText(string text, IReadOnlyCollection<string> existingHrefs)
    {
        // An entity left after the last stage is one .NET can't decode but an HTML5 parser may, into anything. Inside an
        // equation, MathML's invisible operators by name are read as their code points first (backlog 48).
        if (Stages(WithMathEntities(text)) is not { } stages || UnknownReference.IsMatch(stages[^1]))
        {
            return HtmlRefusalCause.Entity;
        }

        // Backlog 48: OneNote's equations, checked against the MathML allowlist, are then scanned with their text in their
        // place and again with nothing there, so no tag, declaration or file: can straddle one.
        for (var k = 0; k < stages.Count; k++)
        {
            var decoded = stages[k];
            if (WithoutEquations(decoded, keepText: true) is not { } withText)
            {
                return HtmlRefusalCause.Equation;
            }

            var existing = ExistingAt(existingHrefs, k);
            if ((RefusalOfStage(withText, existing) ?? RefusalOfStage(WithoutEquations(decoded, keepText: false)!, existing)) is { } cause)
            {
                return cause;
            }
        }

        return null;
    }

    /// <summary>The scan of one decoding stage, with its equations already checked and taken out.</summary>
    private static HtmlRefusalCause? RefusalOfStage(string stage, IReadOnlySet<string> existingHrefs)
    {
        if (MarkupDeclaration.IsMatch(stage))
        {
            return HtmlRefusalCause.Comment;
        }

        if (NonAsciiTagStart.IsMatch(stage))
        {
            return HtmlRefusalCause.NonAsciiTagStart;
        }

        if (DisallowedEndTag.IsMatch(stage))
        {
            return HtmlRefusalCause.EndTag;
        }

        var tokenized = Tokenize(stage);
        var naive = NaiveTags(stage).ToList();
        foreach (var tag in tokenized.Concat(naive))
        {
            if (Refusal(tag, existingHrefs) is { } cause)
            {
                return cause;
            }
        }

        // Backlog 47 (Phill, 2026-12-02): a file: URL may stand only as the href of an a tag, which Refusal(Tag) has
        // checked as a file link. Every file: in this stage must be inside such an href, as both scans see them.
        var files = FileUrl.Count(stage);
        return files > 0 && (files != FileUrlsInHrefs(tokenized) || files != FileUrlsInHrefs(naive))
            ? HtmlRefusalCause.FileOutsideLink
            : null;
    }

    /// <summary>
    /// MathML's invisible operators by name, which .NET doesn't decode (backlog 48): read as their code points, inside an
    /// equation only (<see cref="WithMathEntities"/>), and nothing else.
    /// </summary>
    private static readonly Regex MathEntity = new("&(InvisibleTimes|ApplyFunction|InvisibleComma|InvisiblePlus|it|af|ic);", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary><paramref name="text"/> with <see cref="MathEntity"/> references inside each equation comment as numeric references; for the scan only.</summary>
    private static string WithMathEntities(string text) =>
        MathMlComment.Replace(text, equation => MathEntity.Replace(equation.Value, m => m.Groups[1].Value switch
        {
            "InvisibleTimes" or "it" => "&#x2062;",
            "ApplyFunction" or "af" => "&#x2061;",
            "InvisibleComma" or "ic" => "&#x2063;",
            _ => "&#x2064;",
        }));

    /// <summary>
    /// The link targets that <paramref name="text"/>'s <c>a</c> tags name (backlog 47): each href that is a
    /// <c>file:</c> link or an <c>onenote:</c> link to a local or network notebook, at every stage of entity
    /// decoding and as both scans see the tags. Other hrefs add nothing; callers run <see cref="IsRefused(string)"/> first.
    /// </summary>
    public static IReadOnlyList<LinkTarget> LinkTargets(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var targets = new List<LinkTarget>();
        foreach (var stage in Stages(text) ?? [text])
        {
            foreach (var tag in Tokenize(stage).Concat(NaiveTags(stage)))
            {
                if (!tag.Name.Equals("a", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var (name, value) in tag.Attributes)
                {
                    if (!name.Equals("href", StringComparison.OrdinalIgnoreCase) || value is null)
                    {
                        continue;
                    }

                    foreach (var v in Stages(value) ?? [value])
                    {
                        if (LocalLink(v) is { } target && !targets.Contains(target))
                        {
                            targets.Add(target);
                        }
                    }
                }
            }
        }

        return targets;
    }

    /// <summary>
    /// The link targets that are really on a page read (backlog 47 review): the <c>href</c> values of the <c>a</c> tags in
    /// <paramref name="text"/> as OneNote returned it, found by one parse, with no extra round of decoding of the text (so
    /// escaped markup such as <c>&amp;lt;a href=…&amp;gt;</c> shown as text names nothing). An href counts only when every
    /// entity-decoding stage of the value itself names the same target, and only when both scans see it. The read side of
    /// <see cref="PageWriteScan.NewLinkTargets"/>: counting less here only means more dialogs.
    /// </summary>
    public static IReadOnlyList<LinkTarget> ReadLinkTargets(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var tokenized = HrefTargets(Tokenize(text));
            var naive = HrefTargets(NaiveTags(text));
            return [.. tokenized.Where(naive.Contains).Distinct()];
        }
        catch (RegexMatchTimeoutException)
        {
            return []; // counting less here only means more dialogs
        }

        static List<LinkTarget> HrefTargets(IEnumerable<Tag> tags)
        {
            var found = new List<LinkTarget>();
            foreach (var tag in tags.Where(t => t.Name.Equals("a", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var (name, value) in tag.Attributes)
                {
                    if (!name.Equals("href", StringComparison.OrdinalIgnoreCase) || value is null || Stages(value) is not { } stages)
                    {
                        continue;
                    }

                    var targets = stages.Select(LocalLink).ToList();
                    if (targets[0] is { } target && targets.All(t => t == target))
                    {
                        found.Add(target);
                    }
                }
            }

            return found;
        }
    }

    /// <summary>
    /// <paramref name="stage"/> with each of OneNote's equation comments (<see cref="MathMlComment"/>) replaced by the
    /// equation's text (tags and angle brackets removed), or null when one isn't a comment in text to an HTML5 tokenizer or
    /// its inside fails <see cref="IsRefusedMathMl"/>. With <paramref name="keepText"/> the text stays, so the rest of the
    /// scan still sees it in context; without it nothing stays, so the scan sees what the equation's two sides make.
    /// </summary>
    private static string? WithoutEquations(string stage, bool keepText)
    {
        var equations = MathMlComment.Matches(stage);
        if (equations.Count == 0)
        {
            return stage;
        }

        var comments = new List<(int Start, int End)>();
        Tokenize(stage, comments);
        var result = new System.Text.StringBuilder(stage.Length);
        var last = 0;
        foreach (Match equation in equations)
        {
            var math = equation.Groups["math"].Value;
            if (!comments.Contains((equation.Index, equation.Index + equation.Length)) || IsRefusedMathMl(math))
            {
                return null;
            }

            result.Append(stage, last, equation.Index - last);
            if (keepText)
            {
                result.Append(AnyTag.Replace(math, string.Empty).Replace("<", string.Empty, StringComparison.Ordinal).Replace(">", string.Empty, StringComparison.Ordinal));
            }

            last = equation.Index + equation.Length;
        }

        return result.Append(stage, last, stage.Length - last).ToString();
    }

    /// <summary>
    /// True unless <paramref name="math"/>, the inside of an equation comment at one decoding stage, is one <c>math</c>
    /// element of MathML 3 presentation markup (<see cref="MathElements"/>, <see cref="MathAttributes"/>) as both the
    /// tokenizer and the plain scan see it: no <c>--</c> (which could end the comment early), no comment, CDATA,
    /// declaration or processing instruction, no <c>file:</c>, no non-ASCII tag start, and no end tag but an allowed name.
    /// </summary>
    private static bool IsRefusedMathMl(string math)
    {
        if (!math.StartsWith("<math", StringComparison.Ordinal) || !MathEnd.IsMatch(math)
            || math.Contains("--", StringComparison.Ordinal) || MarkupDeclaration.IsMatch(math) || FileUrl.IsMatch(math)
            || NonAsciiTagStart.IsMatch(math) || DisallowedMathEndTag.IsMatch(math))
        {
            return true;
        }

        var tags = Tokenize(math).Concat(NaiveTags(math)).ToList();
        return tags.Count == 0 || !tags[0].Name.Equals("math", StringComparison.Ordinal) || tags.Any(IsRefusedMathTag);
    }

    private static bool IsRefusedMathTag(Tag tag)
    {
        if (!MathElements.Contains(tag.Name))
        {
            return true;
        }

        foreach (var (name, value) in tag.Attributes)
        {
            if (name == "xmlns")
            {
                if (tag.Name != "math" || value != MathMlNamespace)
                {
                    return true;
                }

                continue;
            }

            if (!MathAttributes.Contains(name) || Stages(value ?? string.Empty) is not { } stages || UnknownReference.IsMatch(stages[^1])
                || stages.Any(IsRefusedMathValue))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True for a MathML attribute value that could hold a URL, markup or CSS: a colon, slash, backslash, angle bracket,
    /// quote, backtick, equals or semicolon, <c>url(</c> or <c>expression</c>, or a hidden character (see <see cref="HasHidden"/>).
    /// </summary>
    private static bool IsRefusedMathValue(string value) =>
        value.IndexOfAny([':', '/', '\\', '<', '>', '"', '\'', '`', '=', ';']) >= 0
        || value.Contains("url(", StringComparison.OrdinalIgnoreCase) || value.Contains("expression", StringComparison.OrdinalIgnoreCase)
        || HasHidden(value);

    /// <summary>How many <c>file:</c> matches the <c>href</c> values of these <c>a</c> tags hold.</summary>
    private static int FileUrlsInHrefs(IEnumerable<Tag> tags) =>
        tags.Where(t => t.Name.Equals("a", StringComparison.OrdinalIgnoreCase))
            .SelectMany(t => t.Attributes)
            .Where(a => a.Name.Equals("href", StringComparison.OrdinalIgnoreCase) && a.Value is not null)
            .Sum(a => FileUrl.Count(a.Value!));

    private static HtmlRefusalCause? Refusal(Tag tag, IReadOnlySet<string> existingHrefs)
    {
        if (!AllowedTags.Contains(tag.Name))
        {
            return HtmlRefusalCause.Tag;
        }

        foreach (var (name, value) in tag.Attributes)
        {
            var isHref = name.Equals("href", StringComparison.OrdinalIgnoreCase);
            var allowed = GlobalAttributes.Contains(name)
                || (isHref && tag.Name.Equals("a", StringComparison.OrdinalIgnoreCase))
                || (FontAttributes.Contains(name) && tag.Name.Equals("font", StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                return HtmlRefusalCause.Attribute;
            }

            if (Stages(value ?? string.Empty) is not { } stages)
            {
                return HtmlRefusalCause.Entity;
            }

            if (stages.Any(v => v.Contains('`', StringComparison.Ordinal)))
            {
                return HtmlRefusalCause.AttributeBacktick;
            }

            if (UnknownReference.IsMatch(stages[^1]))
            {
                return HtmlRefusalCause.Entity;
            }

            if (isHref && value is not null && existingHrefs.Contains(value))
            {
                // Efficient page edits Q8: an existing link passes the link-form part, never the hidden-character rule.
                if (stages.Any(HasHiddenInLink))
                {
                    return HtmlRefusalCause.OneNoteLinkForm;
                }
            }
            else if (isHref && stages.FirstOrDefault(v => !IsAllowedUrl(v)) is { } refusedUrl)
            {
                return HrefRefusal(refusedUrl);
            }

            if (name.Equals("style", StringComparison.OrdinalIgnoreCase) && stages.Any(IsRefusedCss))
            {
                return HtmlRefusalCause.Css;
            }
        }

        return null;
    }

    /// <summary>
    /// Which kind of link an href the scan refused is (GitHub #265), from the value at the stage it was refused, trimmed as
    /// <see cref="IsAllowedUrl"/> trims it: a <c>file:</c> link with a backslash (as sent or fully percent-decoded), another
    /// <c>file:</c> link, an <c>onenote:</c> link, or any other link. Only the kind leaves here, never the value.
    /// </summary>
    private static HtmlRefusalCause HrefRefusal(string value)
    {
        var url = TrimmedUrl(value);
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return url.Contains('\\', StringComparison.Ordinal) || FullyDecoded(url)?.Contains('\\', StringComparison.Ordinal) == true
                ? HtmlRefusalCause.FileLinkBackslash
                : HtmlRefusalCause.FileLinkForm;
        }

        return url.StartsWith("onenote:", StringComparison.OrdinalIgnoreCase) ? HtmlRefusalCause.OneNoteLinkForm : HtmlRefusalCause.Link;
    }

    /// <summary>
    /// True for an existing link's value (one stage) with a hidden character (<see cref="HasHidden"/>) after
    /// <see cref="TrimmedUrl"/> or once fully percent-decoded, or that doesn't stop percent-decoding.
    /// </summary>
    private static bool HasHiddenInLink(string value)
    {
        var url = TrimmedUrl(value);
        return HasHidden(url) || FullyDecoded(url) is not { } decoded || HasHidden(decoded);
    }

    /// <summary>An href as a browser reads it: tabs and newlines anywhere, and controls and spaces at either end, removed.</summary>
    private static string TrimmedUrl(string value) =>
        value.Replace("\t", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Trim(Enumerable.Range(0, 0x21).Select(c => (char)c).ToArray());

    /// <summary>
    /// True for an absolute http, https or mailto URL, an allowed onenote link, or (backlog 47) a file: link or an onenote:
    /// link to a local or network notebook as <see cref="LocalLink"/> allows it, sent exactly. As a browser does, tabs and newlines
    /// anywhere, and controls and spaces at either end, are removed first; any other control character refuses the URL, and
    /// so does a backslash, as sent or percent-decoded. A <c>mailto:</c> query may hold only subject, body, cc, bcc and to.
    /// </summary>
    private static bool IsAllowedUrl(string value)
    {
        var url = TrimmedUrl(value);
        if (url.Length == 0 || url.Any(c => c < 0x20 || c is >= '\u007f' and <= '\u009f'))
        {
            return false;
        }

        // Backlog 47: a file: link, or an onenote: link to a local or network notebook, checked as sent (nothing stripped).
        if (LocalLink(value) is not null)
        {
            return true;
        }

        if (FullyDecoded(url) is not { } decoded || decoded.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            // Checked as sent and fully percent-decoded: a mail client may decode %3F, %26 and %3D into a query.
            return HasOnlyMailtoKeys(url) && HasOnlyMailtoKeys(decoded);
        }

        return AllowedUrl.IsMatch(url) || IsAllowedOneNoteLink(url);
    }

    /// <summary>True when every key in the <c>mailto:</c> URL's query (from its first <c>?</c>) is an allowed one.</summary>
    private static bool HasOnlyMailtoKeys(string url)
    {
        var query = url.IndexOf('?', StringComparison.Ordinal);
        return query < 0 || ParameterSeparator.Split(url[(query + 1)..]).Where(p => p.Length > 0)
            .All(p => MailtoKeys.Contains(p.Split('=')[0]));
    }

    /// <summary>
    /// An allowlist for <c>onenote:</c> links: optionally an http(s) web-notebook address with a host, then optionally a
    /// <c>#</c> part holding a page title and only the parameters OneNote's own links carry (<see cref="OneNoteParameter"/>).
    /// Each part must stop changing within four rounds of percent-decoding, and its decoded form must hold no backslash and
    /// no <c>base-path</c> (which OneNote's links to local notebooks carry); the decoded title must hold no <c>&amp;</c>,
    /// <c>=</c> or <c>#</c>, so no parameter hides in it. Links to local, relative or network notebooks are not taken here
    /// but by <see cref="LocalLink"/> (backlog 47), which allows only their own forms.
    /// </summary>
    private static bool IsAllowedOneNoteLink(string url)
    {
        var link = OneNoteLink.Match(url);
        var web = link.Groups["web"];
        var fragment = link.Groups["fragment"];
        if (!link.Success || (!web.Success && !fragment.Success))
        {
            return false;
        }

        if (web.Success && (FullyDecoded(web.Value) is not { } address || address.Contains('&', StringComparison.Ordinal)
            || OneNotePathMarker.IsMatch(WebAuthority.Replace(address, string.Empty))
            || !Uri.TryCreate(web.Value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.IsUnc
            || !IsOneDriveOrSharePoint(uri.Host)))
        {
            return false;
        }

        if (!fragment.Success)
        {
            return true;
        }

        // Split on & and on &amp;: the value is checked before entity decoding too, where the separators are still &amp;.
        var parts = ParameterSeparator.Split(fragment.Value);
        return FullyDecoded(parts[0]) is { } title && !OneNotePathMarker.IsMatch(title) && title.IndexOfAny(['&', '=', '#']) < 0
            && parts.Skip(1).All(OneNoteParameter.IsMatch);
    }

    /// <summary>
    /// Backlog 47 (Phill, 2026-12-02): the target of a <c>file:</c> link or of an <c>onenote:</c> link to a local or
    /// network notebook; null for any other URL, and for such a link in any form but these:
    /// <list type="bullet">
    /// <item><c>file:///X:/…</c> (a local drive) or <c>file://host/share/…</c> (a network share), with no backslash,
    /// <c>&amp;</c>, query or fragment;</item>
    /// <item><c>onenote:///X:\…</c> or <c>onenote:///\\host\share\…</c> (either separator), with no <c>&amp;</c> or
    /// <c>?</c> before an optional <c>#</c> part that holds a title or one of OneNote's own parameters, then only OneNote's
    /// own parameters (no <c>base-path</c>);</item>
    /// <item>the relative form OneNote's section Copy writes, <c>onenote:Section.one#…&amp;base-path=X:/…</c> (or a
    /// network share), with exactly one <c>base-path</c>.</item>
    /// </list>
    /// The value must be sent exactly: no control character and no space at either end. Each path part must decode in one
    /// round of percent-decoding (a second changes nothing) without changing its separators (no encoded <c>/</c> or
    /// <c>\</c>), and name a drive, or a plain host name and a share (so no device path, no <c>@</c> or port); no segment may
    /// be empty (but a trailing one), <c>.</c> or <c>..</c>, or hold <c>: ? # * " &lt; &gt; |</c> or a control character.
    /// Nothing is followed or opened.
    /// </summary>
    private static LinkTarget? LocalLink(string value)
    {
        if (value.Length == 0 || value.Any(char.IsControl) || value[0] == ' ' || value[^1] == ' ')
        {
            return null;
        }

        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return FileLink(value[5..]);
        }

        return value.StartsWith("onenote:", StringComparison.OrdinalIgnoreCase) ? LocalOneNoteLink(value[8..]) : null;
    }

    /// <summary>A <c>file:</c> link's target from what follows <c>file:</c>; see <see cref="LocalLink"/>.</summary>
    private static LinkTarget? FileLink(string body)
    {
        if (!body.StartsWith("//", StringComparison.Ordinal) || body.IndexOfAny(['\\', '&', '?', '#']) >= 0)
        {
            return null;
        }

        // file:///C:/… names a local drive and file://host/share/… a network share; file:////host/… and
        // file://localhost/C:/… (a share named "C:") are refused by WindowsPath.
        var rest = body[2..];
        var path = rest.StartsWith('/') ? rest[1..] : "//" + rest;
        return WindowsPath(path) is { } target ? new LinkTarget(LinkTargetKind.File, target) : null;
    }

    /// <summary>An <c>onenote:</c> link's local or network target from what follows <c>onenote:</c>; see <see cref="LocalLink"/>.</summary>
    private static LinkTarget? LocalOneNoteLink(string body)
    {
        var hash = body.IndexOf('#', StringComparison.Ordinal);
        var head = hash < 0 ? body : body[..hash];
        var fragment = hash < 0 ? null : body[(hash + 1)..];
        if (head.IndexOfAny(['&', '?']) >= 0)
        {
            return null;
        }

        if (head.StartsWith("///", StringComparison.Ordinal))
        {
            return WindowsPath(head[3..]) is { } target && (fragment is null || IsLocalFragment(fragment, basePathRequired: false, out _))
                ? new LinkTarget(LinkTargetKind.OneNote, target)
                : null;
        }

        // The relative form: a relative path, then a fragment naming the notebook's folder in base-path.
        if (fragment is null || RelativePath(head) is not { } relative || !IsLocalFragment(fragment, basePathRequired: true, out var basePath)
            || WindowsPath(basePath!) is not { } folder)
        {
            return null;
        }

        return new LinkTarget(LinkTargetKind.OneNote, folder.TrimEnd('\\') + "\\" + relative);
    }

    /// <summary>
    /// A local link's <c>#</c> part: a page title (checked as <see cref="IsAllowedOneNoteLink"/> checks one) or one of
    /// OneNote's own parameters (<see cref="OneNoteParameter"/>; a section link starts with its <c>section-id</c>), then
    /// only OneNote's own parameters, plus exactly one <c>base-path</c> when <paramref name="basePathRequired"/>, else none.
    /// <paramref name="basePath"/> is that parameter's value as sent.
    /// </summary>
    private static bool IsLocalFragment(string fragment, bool basePathRequired, out string? basePath)
    {
        basePath = null;
        var parts = ParameterSeparator.Split(fragment);
        if (!OneNoteParameter.IsMatch(parts[0])
            && (FullyDecoded(parts[0]) is not { } title || OneNotePathMarker.IsMatch(title) || title.IndexOfAny(['&', '=', '#']) >= 0))
        {
            return false;
        }

        foreach (var part in parts.Skip(1))
        {
            if (basePathRequired && basePath is null && part.StartsWith(BasePath, StringComparison.Ordinal))
            {
                basePath = part[BasePath.Length..];
                continue;
            }

            if (!OneNoteParameter.IsMatch(part))
            {
                return false;
            }
        }

        return !basePathRequired || basePath is not null;
    }

    private const string BasePath = "base-path=";

    /// <summary>The characters no segment of a link's path may hold, besides control characters.</summary>
    private static readonly char[] BadSegmentCharacters = [':', '?', '#', '*', '"', '<', '>', '|'];

    /// <summary>
    /// A link's path part as a Windows path with backslashes, <c>X:\…</c> or <c>\\host\share\…</c>, or null; see
    /// <see cref="LocalLink"/> for the rules.
    /// </summary>
    private static string? WindowsPath(string raw)
    {
        if (OnceDecoded(raw) is not { } decoded)
        {
            return null;
        }

        var path = decoded.Replace('/', '\\');
        string rest;
        var network = false;
        if (DriveRoot.IsMatch(path))
        {
            rest = path[3..];
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var end = path.IndexOf('\\', 2);
            if (end < 0 || !HostName.IsMatch(path[2..end]))
            {
                return null;
            }

            rest = path[(end + 1)..];
            network = true;
        }
        else
        {
            return null;
        }

        var segments = rest.Split('\\');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            var refused = segment.Length == 0
                ? i < segments.Length - 1 || (network && i == 0) // only a trailing separator; a share needs its name
                : segment is "." or ".." || IsBadSegment(segment);
            if (refused)
            {
                return null;
            }
        }

        return path;
    }

    /// <summary>The relative path of OneNote's copied link form (<c>Section.one</c>, with backslashes), or null; see <see cref="LocalLink"/>.</summary>
    private static string? RelativePath(string raw)
    {
        if (raw.Length == 0 || raw[0] is '/' or '\\' || OnceDecoded(raw) is not { } decoded)
        {
            return null;
        }

        var path = decoded.Replace('/', '\\');
        return path.Split('\\').All(s => s.Length > 0 && s is not "." and not ".." && !IsBadSegment(s)) ? path : null;
    }

    private static bool IsBadSegment(string segment) => segment.IndexOfAny(BadSegmentCharacters) >= 0 || HasHidden(segment);

    /// <summary>
    /// True for a control character, an invisible formatting or text-direction character (category Cf), a line or
    /// paragraph separator, or a lone surrogate: the rule Core's <c>ScreenText</c> applies, here for every link target.
    /// </summary>
    private static bool HasHidden(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (System.Text.Rune.DecodeFromUtf16(text.AsSpan(i), out var r, out var used) != System.Buffers.OperationStatus.Done
                || System.Text.Rune.IsControl(r)
                || System.Text.Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return true;
            }

            i += used;
        }

        return false;
    }

    /// <summary>
    /// <paramref name="raw"/> percent-decoded once, or null when a second round would change it again or decoding changed
    /// how many separators (<c>/</c>, <c>\</c>) it has.
    /// </summary>
    private static string? OnceDecoded(string raw)
    {
        var decoded = Uri.UnescapeDataString(raw);
        return Uri.UnescapeDataString(decoded) == decoded && Separators(decoded) == Separators(raw) ? decoded : null;

        static int Separators(string s) => s.Count(c => c is '/' or '\\');
    }

    /// <summary>An ASCII drive letter only: with IgnoreCase, the Kelvin sign (U+212A) would match <c>k</c>.</summary>
    private static readonly Regex DriveRoot = new(@"^[A-Za-z]:\\", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>A plain host name or IPv4 address: ASCII letters, digits and hyphens in dot-separated labels.</summary>
    private static readonly Regex HostName = new(@"^[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\z", RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>
    /// The web-notebook hosts an <c>onenote:</c> link may name (Phill, 2026-11-12): OneDrive (<c>d.docs.live.net</c>) and
    /// SharePoint (<c>*.sharepoint.com</c>). OneNote opens such a link as a notebook, and on an intranet host Windows may
    /// send the user's credentials.
    /// </summary>
    private static bool IsOneDriveOrSharePoint(string host) =>
        host.Equals("d.docs.live.net", StringComparison.OrdinalIgnoreCase)
        || (host.EndsWith(".sharepoint.com", StringComparison.OrdinalIgnoreCase) && host.Length > ".sharepoint.com".Length);

    /// <summary>The text percent-decoded until it stops changing, or null when it still changes after four rounds.</summary>
    private static string? FullyDecoded(string text)
    {
        for (var i = 0; i < 4; i++)
        {
            var next = Uri.UnescapeDataString(text);
            if (next == text)
            {
                return text;
            }

            text = next;
        }

        return null;
    }

    /// <summary>True when a style value has a backslash escape, an at-rule, expression(), or any function but a colour.</summary>
    private static bool IsRefusedCss(string css)
    {
        if (css.Contains('\\', StringComparison.Ordinal) || css.Contains('@', StringComparison.Ordinal)
            || css.Contains("expression", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (var i = css.IndexOf('(', StringComparison.Ordinal); i >= 0; i = css.IndexOf('(', i + 1))
        {
            var start = i;
            while (start > 0 && (char.IsAsciiLetterOrDigit(css[start - 1]) || css[start - 1] is '-' or '_'))
            {
                start--;
            }

            if (!CssFunctions.Contains(css[start..i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The text as sent, then decoded again and again until it stops changing (at most five stages); null when it still
    /// changes after that, which the scan refuses.
    /// </summary>
    private static List<string>? Stages(string text)
    {
        var stages = new List<string> { text };
        for (var i = 0; i < 5; i++)
        {
            var next = Decode(stages[^1]);
            if (next == stages[^1])
            {
                return stages;
            }

            stages.Add(next);
        }

        return null;
    }

    /// <summary>One round of HTML5-style character-reference decoding, including numeric and legacy references with no semicolon.</summary>
    private static string Decode(string text)
    {
        var numeric = NumericReference.Replace(text, m =>
        {
            var hex = m.Groups[1].Success;
            // HTML5 allows any number of leading zeros, so they don't count toward the length.
            var digits = (hex ? m.Groups[1].Value : m.Groups[2].Value).TrimStart('0');
            if (digits.Length == 0 || digits.Length > 8
                || !int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var cp)
                || cp == 0 || cp > 0x10FFFF || cp is >= 0xD800 and <= 0xDFFF)
            {
                return "\uFFFD";
            }

            return char.ConvertFromUtf32(cp);
        });
        var legacy = LegacyReference.Replace(numeric, m => "&" + m.Groups[1].Value.ToLowerInvariant() + ";");
        return System.Net.WebUtility.HtmlDecode(legacy);
    }

    private static IEnumerable<Tag> NaiveTags(string html)
    {
        foreach (Match tag in NaiveTag.Matches(html))
        {
            var attributes = new List<(string, string?)>();
            foreach (Match a in NaiveAttribute.Matches(tag.Groups[2].Value))
            {
                var value = a.Groups[2].Success ? a.Groups[2].Value
                    : a.Groups[3].Success ? a.Groups[3].Value
                    : a.Groups[4].Success ? a.Groups[4].Value
                    : null;
                attributes.Add((a.Groups[1].Value, value));
            }

            yield return new Tag(tag.Groups[1].Value, attributes);
        }
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    /// <summary>
    /// Start tags as an HTML5 tokenizer sees them: comments (<c>&lt;!--</c> to <c>--&gt;</c> or <c>--!&gt;</c>) and
    /// bogus comments (<c>&lt;!</c>, <c>&lt;?</c>, <c>&lt;/</c> not followed by a letter) are skipped, attribute values
    /// may be quoted, and <c>/</c> separates attributes. A tag cut off at the end of the text still counts. The comments
    /// skipped, as start and end indexes, go to <paramref name="comments"/> when it is given (backlog 48). Each start tag's
    /// span (from its <c>&amp;lt;</c> to after its <c>&amp;gt;</c>, or the end of the text) goes to <paramref name="startTags"/>,
    /// and each quoted attribute value's span (inside its quotes) to <paramref name="quotedValues"/>, when given
    /// (efficient page edits Q7).
    /// </summary>
    private static List<Tag> Tokenize(
        string s, List<(int Start, int End)>? comments = null, List<(int Start, int End)>? startTags = null, List<(int Start, int End)>? quotedValues = null)
    {
        var tags = new List<Tag>();
        var n = s.Length;
        var i = 0;
        while (i < n)
        {
            if (s[i] != '<' || i + 1 >= n)
            {
                i++;
                continue;
            }

            var c = s[i + 1];
            if (c == '!' && string.CompareOrdinal(s, i, "<!--", 0, 4) == 0)
            {
                var end = CommentEnd(s, i + 4);
                comments?.Add((i, end));
                i = end;
                continue;
            }

            if (c is '!' or '?' || (c == '/' && (i + 2 >= n || !char.IsAsciiLetter(s[i + 2]))))
            {
                var close = s.IndexOf('>', i + 1);
                i = close < 0 ? n : close + 1;
                continue;
            }

            var endTag = c == '/';
            var tagStart = i;
            var j = endTag ? i + 2 : i + 1;
            if (!char.IsAsciiLetter(s[j]))
            {
                i++;
                continue;
            }

            var nameStart = j;
            while (j < n && !IsSpace(s[j]) && s[j] is not '/' and not '>')
            {
                j++;
            }

            var name = s[nameStart..j];
            var attributes = new List<(string, string?)>();
            while (j < n)
            {
                while (j < n && (IsSpace(s[j]) || s[j] == '/'))
                {
                    j++;
                }

                if (j >= n || s[j] == '>')
                {
                    break;
                }

                var attributeStart = j++;
                while (j < n && !IsSpace(s[j]) && s[j] is not '/' and not '>' and not '=')
                {
                    j++;
                }

                var attributeName = s[attributeStart..j];
                var k = j;
                while (k < n && IsSpace(s[k]))
                {
                    k++;
                }

                string? value = null;
                if (k < n && s[k] == '=')
                {
                    j = k + 1;
                    while (j < n && IsSpace(s[j]))
                    {
                        j++;
                    }

                    if (j < n && s[j] is '"' or '\'')
                    {
                        var quote = s[j];
                        var close = s.IndexOf(quote, j + 1);
                        value = close < 0 ? s[(j + 1)..] : s[(j + 1)..close];
                        quotedValues?.Add((j + 1, close < 0 ? n : close));
                        j = close < 0 ? n : close + 1;
                    }
                    else
                    {
                        var valueStart = j;
                        while (j < n && !IsSpace(s[j]) && s[j] != '>')
                        {
                            j++;
                        }

                        value = s[valueStart..j];
                    }
                }

                attributes.Add((attributeName, value));
            }

            i = j < n ? j + 1 : n;
            if (!endTag)
            {
                tags.Add(new Tag(name, attributes));
                startTags?.Add((tagStart, i));
            }
        }

        return tags;
    }

    /// <summary>Where a comment whose text starts at <paramref name="start"/> ends: after <c>--&gt;</c> or <c>--!&gt;</c>; <c>&lt;!--&gt;</c> and <c>&lt;!---&gt;</c> end at once.</summary>
    private static int CommentEnd(string s, int start)
    {
        if (start < s.Length && s[start] == '>')
        {
            return start + 1;
        }

        if (start + 1 < s.Length && s[start] == '-' && s[start + 1] == '>')
        {
            return start + 2;
        }

        var plain = s.IndexOf("-->", start, StringComparison.Ordinal);
        var bang = s.IndexOf("--!>", start, StringComparison.Ordinal);
        return (plain, bang) switch
        {
            ( < 0, < 0) => s.Length,
            ( < 0, _) => bang + 4,
            (_, < 0) => plain + 3,
            _ => plain < bang ? plain + 3 : bang + 4,
        };
    }
}
