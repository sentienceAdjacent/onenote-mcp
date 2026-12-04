using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>The first problem <see cref="PageTitle.Problem"/> finds in a caller's title (backlog 43).</summary>
public enum PageTitleProblem
{
    /// <summary>The title can be sent.</summary>
    None,

    /// <summary>Longer than <see cref="PageTitle.MaxLength"/> UTF-16 characters.</summary>
    TooLong,

    /// <summary>
    /// A line break (the line and paragraph separators Zl and Zp included), another control character (Unicode Cc), a format character (Cf, such as a zero-width space or a
    /// direction mark), half a surrogate pair, or U+FFFE or U+FFFF, which XML can't carry.
    /// </summary>
    ControlCharacter,
}

/// <summary>
/// Backlog 43: <c>create_page</c>'s optional title. The caller's text is plain text: it is checked
/// (<see cref="Problem"/>), HTML-escaped (<see cref="Escape"/>) and sent as an ID-less <c>one:Title</c>, the only child of a
/// <c>one:Page</c> that carries just its <c>ID</c> (<see cref="Build"/>). <see cref="Text"/> reads a page's title back,
/// by <see cref="PageText"/>'s text rule. Pure, so it is unit-tested against XML (CLAUDE.md testing note). Nothing here
/// ever puts the title's text in an exception message (AD-13).
/// </summary>
public static partial class PageTitle
{
    /// <summary>The longest title, in UTF-16 characters (Phill, 2026-12-03, backlog 43 Q2 a).</summary>
    public const int MaxLength = 1000;

    /// <summary>
    /// The first problem with <paramref name="text"/> as a title, and the 0-based index of the character at fault
    /// (the length, for <see cref="PageTitleProblem.TooLong"/>); <see cref="PageTitleProblem.None"/> and -1 when it can be sent.
    /// </summary>
    public static (PageTitleProblem Problem, int Index) Problem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength)
        {
            return (PageTitleProblem.TooLong, text.Length);
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF' || char.IsControl(c)
                || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return (PageTitleProblem.ControlCharacter, i);
            }
        }

        return (PageTitleProblem.None, -1);
    }

    /// <summary>
    /// <paramref name="text"/> as the HTML fragment a <c>one:T</c> holds: <c>&amp;</c>, <c>&lt;</c> and <c>&gt;</c>
    /// escaped, nothing else changed, so markup in the caller's text stays text.
    /// </summary>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>UpdatePageContent</c> XML that sets page <paramref name="pageId"/>'s title to <paramref name="text"/>:
    /// <c>one:Page ID</c> with one ID-less <c>one:Title</c>, one <c>one:OE</c>, one <c>one:T</c> holding the escaped text as
    /// CDATA. Throws <see cref="ArgumentException"/> when <see cref="Problem"/> finds one (never naming the text).
    /// </summary>
    public static string Build(string pageId, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(pageId);
        ArgumentNullException.ThrowIfNull(text);
        if (Problem(text).Problem != PageTitleProblem.None)
        {
            throw new ArgumentException("The title can't be sent as it is; check it with PageTitle.Problem first.", nameof(text));
        }

        // Escaped, the text has no '>', so it can never close the CDATA section.
        var page = new XElement(
            OneNoteXml.One + "Page",
            new XAttribute(XNamespace.Xmlns + "one", OneNoteXml.Namespace2013),
            new XAttribute("ID", pageId),
            new XElement(
                OneNoteXml.One + "Title",
                new XElement(OneNoteXml.One + "OE", new XElement(OneNoteXml.One + "T", new XCData(Escape(text))))));
        return page.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// The text of page XML's <c>one:Title</c>: each of its <c>one:T</c>, markup stripped and entities decoded, joined by
    /// line breaks; null when the page has no <c>one:Title</c>, empty when it has one without text. Throws
    /// <see cref="OneNoteXmlException"/> when it isn't a well-formed 2013 <c>one:Page</c>.
    /// </summary>
    public static string? Text(string pageXml)
    {
        var title = OneNoteXml.RequireRoot(OneNoteXml.Parse(pageXml), "Page").Element(OneNoteXml.One + "Title");
        if (title is null)
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var t in title.Descendants(OneNoteXml.One + "T"))
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(WebUtility.HtmlDecode(Markup().Replace(t.Value, string.Empty)));
        }

        return text.ToString();
    }

    /// <summary>
    /// True when a title read back by <see cref="Text"/> is the one sent: the same text once both are normalised to NFC,
    /// every run of whitespace (no-break spaces included; OneNote may store runs of spaces as <c>&amp;nbsp;</c>) read as one
    /// space, and leading and trailing whitespace ignored.
    /// </summary>
    public static bool Matches(string? readBack, string sent)
    {
        ArgumentNullException.ThrowIfNull(sent);
        return readBack is not null && string.Equals(Normal(readBack), Normal(sent), StringComparison.Ordinal);
    }

    private static string Normal(string text) =>
        Whitespace().Replace(text.Normalize(NormalizationForm.FormC), " ").Trim();

    // .NET's \s includes the Unicode separators, the no-break space among them.
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    // one:T holds an HTML fragment (spans, links); its tags are markup, not text (PageText's rule).
    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Markup();
}
