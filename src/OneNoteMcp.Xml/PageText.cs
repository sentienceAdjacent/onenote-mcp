using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>
/// The text check behind <c>find_pages</c> (story 9): with unindexed pages included, <c>FindPages</c> returns every page
/// under the start node, so the server checks each candidate's own text. The same text rule labels the entries of an
/// oversized page's index (AD-20).
/// </summary>
public static partial class PageText
{
    /// <summary>The mark a snippet carries where its text was cut (U+2026).</summary>
    public const char Ellipsis = (char)0x2026;

    /// <summary>The whitespace-separated terms of a query. An empty or all-whitespace query has none.</summary>
    public static IReadOnlyList<string> Terms(string query) =>
        (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The text of every <c>one:T</c> in page XML, markup stripped and entities decoded, one per line so a term never
    /// matches across two of them. Throws <see cref="OneNoteXmlException"/> when the XML isn't well-formed.
    /// </summary>
    public static string Of(string pageXml) =>
        string.Join('\n', OneNoteXml.Parse(pageXml)
            .Descendants(OneNoteXml.One + "T")
            .Select(t => Clean(t.Value)));

    /// <summary>True when every term appears, ignoring case, in <paramref name="name"/> or in <paramref name="text"/>.</summary>
    public static bool ContainsAll(IReadOnlyList<string> terms, string name, string text)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return terms.All(term =>
            (name ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase)
            || (text ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A short excerpt of <paramref name="text"/> around a match, for <c>find_pages</c>' <c>meta.snippets</c> (#323): every
    /// whitespace run collapsed to one space and the ends trimmed, then a window centred on the earliest occurrence, ordinal
    /// and ignoring case, of any of <paramref name="terms"/>. The whole excerpt is at most <paramref name="maxChars"/>
    /// characters, counting a leading and/or trailing <c>…</c> (U+2026) where the text was cut, and never splits a
    /// surrogate pair. Null when no term occurs in the text, or there are no terms.
    /// </summary>
    public static string? Snippet(string text, IReadOnlyList<string> terms, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 3);
        var collapsed = Whitespace().Replace(text ?? string.Empty, " ").Trim();

        int at = -1, length = 0;
        foreach (var term in terms)
        {
            if (term.Length == 0)
            {
                continue;
            }

            var i = collapsed.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (i >= 0 && (at < 0 || i < at))
            {
                at = i;
                length = term.Length;
            }
        }

        if (at < 0)
        {
            return null;
        }

        if (collapsed.Length <= maxChars)
        {
            return collapsed;
        }

        // Room for both ellipses first; a window that reaches an end gives that end's ellipsis back to the text.
        var centre = at + (length / 2);
        var content = maxChars - 2;
        var start = centre - (content / 2);
        if (start <= 0)
        {
            start = 0;
            content = maxChars - 1;
        }
        else if (start + content >= collapsed.Length)
        {
            content = maxChars - 1;
            start = collapsed.Length - content;
        }

        var end = start + content;

        // Never start or end on half a surrogate pair.
        if (start > 0 && char.IsLowSurrogate(collapsed[start]) && char.IsHighSurrogate(collapsed[start - 1]))
        {
            start++;
        }

        if (end < collapsed.Length && char.IsHighSurrogate(collapsed[end - 1]) && char.IsLowSurrogate(collapsed[end]))
        {
            end--;
        }

        var cutStart = start > 0;
        var cutEnd = end < collapsed.Length;
        var middle = collapsed[start..end];
        middle = cutStart ? middle.TrimStart() : middle;
        middle = cutEnd ? middle.TrimEnd() : middle;
        return (cutStart ? Ellipsis.ToString() : string.Empty) + middle + (cutEnd ? Ellipsis.ToString() : string.Empty);
    }

    /// <summary>
    /// The first <paramref name="maxChars"/> characters of <paramref name="element"/>'s text by <see cref="Of"/>'s rule:
    /// the <c>one:T</c> elements at or below it, markup stripped, entities decoded, one per line. Stops reading once it
    /// has enough, so a long element costs no more than its first few <c>one:T</c>s.
    /// </summary>
    internal static string Label(XElement element, int maxChars)
    {
        var builder = new StringBuilder();
        foreach (var t in element.DescendantsAndSelf(OneNoteXml.One + "T"))
        {
            if (builder.Length >= maxChars)
            {
                break;
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(Clean(t.Value));
        }

        if (builder.Length <= maxChars)
        {
            return builder.ToString();
        }

        // Never end on half a surrogate pair.
        var cut = char.IsHighSurrogate(builder[maxChars - 1]) ? maxChars - 1 : maxChars;
        return builder.ToString(0, cut);
    }

    // one:T holds an HTML fragment (spans, links); its tags are markup, not text.
    private static string Clean(string value) => WebUtility.HtmlDecode(Markup().Replace(value, string.Empty));

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Markup();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
