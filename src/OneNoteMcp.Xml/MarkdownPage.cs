using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>
/// A page rendered as Markdown for reading only (spine AD-4 "A Markdown read", #296), with its line tree for AD-20.
/// One line per element: each title OE (<c># </c> text), each Outline (a marker-only line that starts it), each OE, each
/// table row, a table's delimiter row (naming the <c>one:Table</c>), and each page-level object (a placeholder). Every line
/// ends with <c>\n</c>, and a line whose element has an <c>objectID</c> ends with one marker, <c> &lt;!--id:OBJECTID--&gt;</c>
/// (no space before it on a line with no content). Every <c>&lt;</c> of page text is written <c>&amp;lt;</c>, so a
/// literal <c>&lt;!--</c> in the text is always a marker (plan decisions M1, M2). Cells have no line of their own: a
/// cell's OEs are joined with <c>&lt;br&gt;</c> inside the row's line.
/// </summary>
public sealed partial class MarkdownPage
{
    /// <summary>The start of every marker; the text never holds it, because page text's <c>&lt;</c> is escaped.</summary>
    public const string MarkerStart = "<!--id:";

    /// <summary>The end of every marker.</summary>
    public const string MarkerEnd = "-->";

    private static readonly XName Title = OneNoteXml.One + "Title";
    private static readonly XName Outline = OneNoteXml.One + "Outline";
    private static readonly XName OEChildren = OneNoteXml.One + "OEChildren";
    private static readonly XName OE = OneNoteXml.One + "OE";
    private static readonly XName T = OneNoteXml.One + "T";
    private static readonly XName Table = OneNoteXml.One + "Table";
    private static readonly XName Columns = OneNoteXml.One + "Columns";
    private static readonly XName Column = OneNoteXml.One + "Column";
    private static readonly XName Row = OneNoteXml.One + "Row";
    private static readonly XName Cell = OneNoteXml.One + "Cell";
    private static readonly XName List = OneNoteXml.One + "List";
    private static readonly XName Bullet = OneNoteXml.One + "Bullet";
    private static readonly XName Number = OneNoteXml.One + "Number";
    private static readonly XName QuickStyleDef = OneNoteXml.One + "QuickStyleDef";

    /// <summary>The placeholder each object kind shows as (AD-4). A table in an OE gets its own lines; only in a cell is it a placeholder alone.</summary>
    private static readonly Dictionary<XName, string> Placeholders = new()
    {
        [OneNoteXml.One + "Image"] = "[image]",
        [OneNoteXml.One + "InsertedFile"] = "[file]",
        [OneNoteXml.One + "MediaFile"] = "[recording]",
        [OneNoteXml.One + "InkDrawing"] = "[ink]",
        [OneNoteXml.One + "InkParagraph"] = "[ink]",
        [OneNoteXml.One + "InkWord"] = "[ink]",
        [OneNoteXml.One + "HTMLBlock"] = "[html]",
        [OneNoteXml.One + "FutureObject"] = "[object]",
        [Table] = "[table]",
    };

    private readonly StringBuilder text = new();
    private readonly List<LineSpan> lines = [];
    private readonly Dictionary<string, int> headingLevels = new(StringComparer.Ordinal);

    private MarkdownPage()
    {
    }

    /// <summary>The Markdown text: every line ends with <c>\n</c>.</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>The line tree (<see cref="ElementSpans.Lines"/>): root <c>/</c>, one child per line, refs <c>/0</c>, <c>/1</c>, and so on.</summary>
    public SpanTree Tree { get; private set; } = null!;

    /// <summary>
    /// Renders <paramref name="pageXml"/>, a piBasic read. Throws <see cref="OneNoteXmlException"/> when it isn't
    /// well-formed or its root isn't a 2013-namespace <c>one:Page</c>; its message carries no content (AD-13).
    /// </summary>
    public static MarkdownPage Render(string pageXml)
    {
        var root = OneNoteXml.RequireRoot(OneNoteXml.Parse(pageXml), "Page");
        var page = new MarkdownPage();
        page.ReadHeadings(root);
        foreach (var child in root.Elements())
        {
            if (child.Name == Title)
            {
                foreach (var oe in child.Elements(OE))
                {
                    page.Line(0, Join("# ", Content(oe, inCell: false)), oe, HashedSelf(oe));
                }
            }
            else if (child.Name == Outline)
            {
                page.Line(0, string.Empty, child, HashedSelf(child));
                foreach (var oe in child.Elements(OEChildren).Elements(OE))
                {
                    page.Oe(oe, 0);
                }
            }
            else if (child.Name == OE)
            {
                // Not in the 2013 schema directly under one:Page, but read as an OE if a page ever has one.
                page.Oe(child, 0);
            }
            else if (child.Name != Table && Placeholders.TryGetValue(child.Name, out var placeholder))
            {
                page.Line(0, placeholder, child, HashedSelf(child));
            }
        }

        page.Text = page.text.ToString();
        page.Tree = ElementSpans.Lines(page.Text, page.lines);
        return page;
    }

    /// <summary>The page's <c>hN</c> quick styles by index, so an OE in one reads as a heading.</summary>
    private void ReadHeadings(XElement root)
    {
        foreach (var def in root.Elements(QuickStyleDef))
        {
            if ((string?)def.Attribute("index") is { } index
                && (string?)def.Attribute("name") is { Length: 2 } name
                && name[0] == 'h'
                && name[1] is >= '1' and <= '6')
            {
                headingLevels[index] = name[1] - '0';
            }
        }
    }

    private void Oe(XElement oe, int level)
    {
        var prefix = new StringBuilder();
        if (oe.Element(List) is { } list)
        {
            if (list.Element(Bullet) is not null)
            {
                prefix.Append("- ");
            }
            else if (list.Element(Number) is { } number)
            {
                var mark = (string?)number.Attribute("text") is { } t && t.Trim().Length > 0 ? EscapeText(Decode(t).Trim(), inCell: false) : "1.";
                prefix.Append(mark).Append(' ');
            }
        }

        if ((string?)oe.Attribute("quickStyleIndex") is { } style && headingLevels.TryGetValue(style, out var heading))
        {
            prefix.Append('#', Math.Min(heading + 1, 6)).Append(' ');
        }

        Line(level, Join(prefix.ToString(), Content(oe, inCell: false)), oe, HashedSelf(oe));

        foreach (var table in oe.Elements(Table))
        {
            TableLines(table, level + 1);
        }

        foreach (var child in oe.Elements(OEChildren).Elements(OE))
        {
            Oe(child, level + 1);
        }
    }

    /// <summary>The first row, the delimiter row (naming the table, the target for a row append), then the other rows.</summary>
    private void TableLines(XElement table, int level)
    {
        var rows = table.Elements(Row).ToList();
        var columns = table.Elements(Columns).Elements(Column).Count();
        if (columns == 0)
        {
            columns = rows.Count == 0 ? 1 : Math.Max(1, rows[0].Elements(Cell).Count());
        }

        var delimiter = "|" + string.Concat(Enumerable.Repeat(" --- |", columns));
        if (rows.Count == 0)
        {
            Line(level, delimiter, table, []);
            return;
        }

        RowLine(rows[0], level);
        Line(level, delimiter, table, []);
        foreach (var row in rows.Skip(1))
        {
            RowLine(row, level);
        }
    }

    private void RowLine(XElement row, int level)
    {
        var sb = new StringBuilder("|");
        foreach (var cell in row.Elements(Cell))
        {
            var parts = new List<string>();
            foreach (var oe in cell.Elements(OEChildren).Elements(OE))
            {
                CellOe(oe, parts);
            }

            var content = string.Join("<br>", parts.Where(p => p.Length > 0));
            sb.Append(' ').Append(content).Append(content.Length > 0 ? " |" : "|");
        }

        // M3: a row's line carries the hashes of every hashed element inside it (the cells' OEs).
        var hashed = row.Descendants().Where(PageBasis.IsHashed).Select(ObjectId).OfType<string>().ToList();
        Line(level, sb.ToString(), row, hashed);
    }

    /// <summary>A cell's OE and its children, flattened: cells have no lines or markers of their own (M2).</summary>
    private static void CellOe(XElement oe, List<string> parts)
    {
        parts.Add(Content(oe, inCell: true));
        foreach (var child in oe.Elements(OEChildren).Elements(OE))
        {
            CellOe(child, parts);
        }
    }

    /// <summary>An OE's own content: its text and a placeholder for each object, in order; a table is <c>[table]</c>.</summary>
    private static string Content(XElement oe, bool inCell)
    {
        var sb = new StringBuilder();
        foreach (var child in oe.Elements())
        {
            if (child.Name == T)
            {
                sb.Append(Inline(child.Value, inCell));
            }
            else if (Placeholders.TryGetValue(child.Name, out var placeholder))
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }

                sb.Append(placeholder);
            }
        }

        return LeadingEscape(sb.ToString().Trim());
    }

    private static string Join(string prefix, string content) => (prefix + content).TrimEnd();

    private void Line(int level, string content, XElement element, IReadOnlyList<string> hashIds)
    {
        var start = text.Length;
        text.Append(' ', level * 2).Append(content);
        if (ObjectId(element) is { } id)
        {
            if (content.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(MarkerStart).Append(id).Append(MarkerEnd);
        }

        text.Append('\n');
        lines.Add(new LineSpan(start, text.Length, Label(content), hashIds));
    }

    private static string? Label(string content)
    {
        if (content.Length == 0)
        {
            return null;
        }

        if (content.Length <= ElementSpans.LabelChars)
        {
            return content;
        }

        var cut = char.IsHighSurrogate(content[ElementSpans.LabelChars - 1]) ? ElementSpans.LabelChars - 1 : ElementSpans.LabelChars;
        return content[..cut];
    }

    private static string? ObjectId(XElement element) => (string?)element.Attribute("objectID") is { Length: > 0 } id ? id : null;

    private static string[] HashedSelf(XElement element) =>
        PageBasis.IsHashed(element) && ObjectId(element) is { } id ? [id] : [];

    // --- one:T: its HTML fragment reduced to text ---------------------------------------------------------------------

    /// <summary>
    /// A <c>one:T</c>'s HTML as Markdown text: tags dropped, <c>&lt;a href&gt;</c> as <c>[text](url)</c>, <c>&lt;br&gt;</c>
    /// kept, a MathML comment as <c>[equation]</c>, other comments dropped, entities decoded and then escaped.
    /// </summary>
    internal static string Inline(string html, bool inCell)
    {
        var sb = new StringBuilder();
        StringBuilder? link = null;
        string? href = null;
        var i = 0;
        while (i < html.Length)
        {
            var target = link ?? sb;
            if (html[i] != '<')
            {
                var next = html.IndexOf('<', i);
                var end = next < 0 ? html.Length : next;
                target.Append(EscapeText(Decode(html[i..end]), inCell));
                i = end;
                continue;
            }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                var close = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                var comment = close < 0 ? html[i..] : html[i..(close + 3)];
                if (comment.StartsWith("<!--[if mathML]", StringComparison.OrdinalIgnoreCase))
                {
                    target.Append("[equation]");
                }

                i = close < 0 ? html.Length : close + 3;
                continue;
            }

            var gt = html.IndexOf('>', i + 1);
            var tag = gt < 0 ? null : TagName().Match(html, i + 1, gt - i - 1);
            if (tag is not { Success: true })
            {
                // A '<' that doesn't open a tag is text.
                target.Append("&lt;");
                i++;
                continue;
            }

            var name = tag.Groups[2].Value.ToLowerInvariant();
            var closing = tag.Groups[1].Value.Contains('/', StringComparison.Ordinal);
            if (name == "a" && !closing)
            {
                if (link is not null)
                {
                    sb.Append(LinkText(link.ToString(), href));
                }

                link = new StringBuilder();
                var h = Href().Match(html, i + 1, gt - i - 1);
                href = !h.Success ? null : Decode(h.Groups[1].Success ? h.Groups[1].Value : h.Groups[2].Success ? h.Groups[2].Value : h.Groups[3].Value);
            }
            else if (name == "a" && link is not null)
            {
                sb.Append(LinkText(link.ToString(), href));
                link = null;
                href = null;
            }
            else if (name == "br")
            {
                target.Append("<br>");
            }

            i = gt + 1;
        }

        if (link is not null)
        {
            sb.Append(LinkText(link.ToString(), href));
        }

        return sb.ToString();
    }

    private static string LinkText(string text, string? href) =>
        string.IsNullOrWhiteSpace(href) ? text : "[" + text + "](" + EscapeUrl(href.Trim()) + ")";

    /// <summary>A link's address, with the characters that would end it, break its line or a table row, or form a marker percent-encoded.</summary>
    private static string EscapeUrl(string url)
    {
        var sb = new StringBuilder(url.Length);
        foreach (var c in url)
        {
            _ = c switch
            {
                ' ' => sb.Append("%20"),
                '(' => sb.Append("%28"),
                ')' => sb.Append("%29"),
                '<' => sb.Append("%3C"),
                '>' => sb.Append("%3E"),
                '|' => sb.Append("%7C"),
                _ => sb.Append(c),
            };
        }

        return sb.ToString();
    }

    /// <summary>Entities decoded, and line breaks and tabs made spaces, so a line never breaks inside page text.</summary>
    private static string Decode(string html) =>
        WebUtility.HtmlDecode(html).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

    /// <summary>
    /// Decoded page text escaped for Markdown: a backslash, backtick, <c>*</c>, <c>_</c>, <c>[</c> or <c>]</c> gets a
    /// backslash, and so does <c>|</c> in a cell; an entity-like <c>&amp;</c> is written <c>&amp;amp;</c>, and every
    /// <c>&lt;</c> <c>&amp;lt;</c>, so no text forms a marker or reads as an entity.
    /// </summary>
    internal static string EscapeText(string text, bool inCell)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\\' or '\x60' or '*' or '_' or '[' or ']':
                    sb.Append('\\').Append(c);
                    break;
                case '|' when inCell:
                    sb.Append("\\|");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '&' when EntityLike().IsMatch(text, i):
                    sb.Append("&amp;");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Text that would start a Markdown block (<c># &gt; - + = ~</c>, or <c>1.</c>) gets a backslash.</summary>
    private static string LeadingEscape(string content)
    {
        if (content.Length == 0)
        {
            return content;
        }

        if (content[0] is '#' or '>' or '-' or '+' or '=' or '~')
        {
            return "\\" + content;
        }

        var digits = 0;
        while (digits < content.Length && char.IsAsciiDigit(content[digits]))
        {
            digits++;
        }

        return digits > 0 && digits < content.Length && content[digits] is '.' or ')'
            ? string.Concat(content.AsSpan(0, digits), "\\", content.AsSpan(digits))
            : content;
    }

    [GeneratedRegex(@"\G(/?)([A-Za-z][A-Za-z0-9:]*)", RegexOptions.CultureInvariant)]
    private static partial Regex TagName();

    [GeneratedRegex(@"\bhref\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>""']+))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(@"\G&(?:#[0-9]+|#[xX][0-9A-Fa-f]+|[A-Za-z][A-Za-z0-9]*);", RegexOptions.CultureInvariant)]
    private static partial Regex EntityLike();
}
