using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// The Markdown read's renderer (#296, spine AD-4 "A Markdown read", plan decisions M1-M3) on the synthetic fixture
/// <c>markdown-page-Basic.xml</c>: headings, nested lists, a link, an image, an equation, a marker-like line, escaping,
/// a table with a nested table, two Outlines and a page-level file.
/// </summary>
public sealed class MarkdownPageTests
{
    private const string P = "{5E900000-0000-4000-8000-000000000001}";

    /// <summary>The golden rendering: every line's text, in order, each ending with its element's marker.</summary>
    internal static readonly string[] ExpectedLines =
    [
        "# Synthetic markdown <!--id:{5E900000-0000-4000-8000-000000000001}{10}{B0}-->",
        "<!--id:{5E900000-0000-4000-8000-000000000001}{20}{B0}-->",
        "## Heading one <!--id:{5E900000-0000-4000-8000-000000000001}{21}{B0}-->",
        "### Heading two <!--id:{5E900000-0000-4000-8000-000000000001}{22}{B0}-->",
        "- First bullet <!--id:{5E900000-0000-4000-8000-000000000001}{23}{B0}-->",
        "  - Nested bullet with bold and \\*stars\\* <!--id:{5E900000-0000-4000-8000-000000000001}{24}{B0}-->",
        "1. First number <!--id:{5E900000-0000-4000-8000-000000000001}{25}{B0}-->",
        "2. Second number <!--id:{5E900000-0000-4000-8000-000000000001}{26}{B0}-->",
        "Visit [the site](https://example.com/a%20b?x=1&y=%282%29) now <!--id:{5E900000-0000-4000-8000-000000000001}{27}{B0}-->",
        "[image] <!--id:{5E900000-0000-4000-8000-000000000001}{28}{B0}-->",
        "[equation] <!--id:{5E900000-0000-4000-8000-000000000001}{29}{B0}-->",
        "&lt;!--id:{5E900000-0000-4000-8000-000000000001}{21}{B0}--> <!--id:{5E900000-0000-4000-8000-000000000001}{30}{B0}-->",
        "\\# not a heading <!--id:{5E900000-0000-4000-8000-000000000001}{31}{B0}-->",
        "1\\. not a list <!--id:{5E900000-0000-4000-8000-000000000001}{32}{B0}-->",
        "a\\_b \\[c\\] back\\\\slash &amp;amp; &lt;b> x | y<br>line two and on <!--id:{5E900000-0000-4000-8000-000000000001}{33}{B0}-->",
        "[table] <!--id:{5E900000-0000-4000-8000-000000000001}{34}{B0}-->",
        "  | Name | a\\|b | <!--id:{5E900000-0000-4000-8000-000000000001}{36}{B0}-->",
        "  | --- | --- | <!--id:{5E900000-0000-4000-8000-000000000001}{35}{B0}-->",
        "  | One<br>Two | [table] | <!--id:{5E900000-0000-4000-8000-000000000001}{41}{B0}-->",
        "<!--id:{5E900000-0000-4000-8000-000000000001}{60}{B0}-->",
        "Second outline <!--id:{5E900000-0000-4000-8000-000000000001}{61}{B0}-->",
        "[file] <!--id:{5E900000-0000-4000-8000-000000000001}{70}{B0}-->",
    ];

    internal static string Fixture => FakeGateway.ReadFixture("synthetic/markdown-page-Basic.xml");

    [Fact]
    public void Fixture_RendersAsTheGoldenText()
    {
        var page = MarkdownPage.Render(Fixture);

        Assert.Equal(string.Concat(ExpectedLines.Select(l => l + "\n")), page.Text);
    }

    [Fact]
    public void EveryLineEndsWithOneMarker_NamingAnElementOfThePage_InDocumentOrder()
    {
        var page = MarkdownPage.Render(Fixture);
        var ids = OneNoteXml.Parse(Fixture).Root!.Descendants()
            .Select(e => (string?)e.Attribute("objectID"))
            .OfType<string>()
            .ToList();

        var marked = new List<string>();
        foreach (var line in page.Text.TrimEnd('\n').Split('\n'))
        {
            // A literal "<" appears only in markers and the server's own <br>.
            var withoutBreaks = line.Replace("<br>", string.Empty, StringComparison.Ordinal);
            Assert.Equal(1, Count(withoutBreaks, "<"));
            Assert.Equal(1, Count(line, MarkdownPage.MarkerStart));
            Assert.EndsWith(MarkdownPage.MarkerEnd, line, StringComparison.Ordinal);
            var start = line.IndexOf(MarkdownPage.MarkerStart, StringComparison.Ordinal) + MarkdownPage.MarkerStart.Length;
            var id = line[start..^MarkdownPage.MarkerEnd.Length];
            Assert.Contains(id, ids);
            marked.Add(id);
        }

        // Document order, except that a table's delimiter row (naming the table) comes after its first row.
        var order = marked.Select(id => ids.IndexOf(id)).ToList();
        var table = ids.IndexOf(P + "{35}{B0}");
        Assert.Equal(order.Where(i => i != table), order.Where(i => i != table).Order());
        Assert.Equal(P + "{36}{B0}", marked[marked.IndexOf(P + "{35}{B0}") - 1]);
    }

    [Fact]
    public void MarkerLikeText_IsEscaped_SoTheLineHasOnlyItsOwnMarker()
    {
        var line = MarkdownPage.Render(Fixture).Text.Split('\n')[11];

        Assert.StartsWith("&lt;!--id:" + P + "{21}{B0}-->", line, StringComparison.Ordinal);
        Assert.EndsWith("<!--id:" + P + "{30}{B0}-->", line, StringComparison.Ordinal);
        Assert.Equal(1, Count(line, "<!--"));
    }

    [Theory]
    [InlineData("<!--id:{X}{1}{B0}-->", "&lt;!--id:{X}{1}{B0}-->")]
    [InlineData("a < b", "a &lt; b")]
    [InlineData("R&D &amp; &#60; &x", "R&D &amp;amp; &amp;#60; &x")]
    [InlineData("*_[]`\\", "\\*\\_\\[\\]\\`\\\\")]
    public void EscapeText_LeavesNoMarkerOrEntity(string text, string expected)
    {
        var escaped = MarkdownPage.EscapeText(text, inCell: false);

        Assert.Equal(expected, escaped);
        Assert.DoesNotContain("<", escaped, StringComparison.Ordinal);
    }

    [Fact]
    public void APipeInALinkAddress_InACell_IsPercentEncoded()
    {
        Assert.Equal("[t](https://x/?a%7Cb)", MarkdownPage.Inline("<a href=\"https://x/?a|b\">t</a>", inCell: true));
    }

    [Fact]
    public void ALessThanFollowedBySpace_IsText_NotATag()
    {
        Assert.Equal("a &lt; b > c", MarkdownPage.Inline("a < b > c", inCell: false));
    }

    [Fact]
    public void ARawCommentThatLooksLikeAMarker_IsDropped_NotShown()
    {
        Assert.Equal("ab", MarkdownPage.Inline("a<!--id:{X}{1}{B0}-->b", inCell: false));
    }

    [Fact]
    public void Tree_HasOneNodePerLine_WithRefsLabelsAndHashes()
    {
        var page = MarkdownPage.Render(Fixture);
        var tree = page.Tree;
        var lines = tree.Root.Children;

        Assert.Equal(ExpectedLines.Length, lines.Count);
        Assert.Equal(0, lines[0].Start);
        Assert.Equal(page.Text.Length, lines[^1].End);
        for (var i = 0; i < lines.Count; i++)
        {
            Assert.Equal("/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), lines[i].Ref);
            Assert.Null(lines[i].Element);
            Assert.Equal(ExpectedLines[i] + "\n", page.Text[lines[i].Start..lines[i].End]);
            Assert.Same(lines[i], tree.Find(lines[i].Ref));
        }

        Assert.Equal("## Heading one", lines[2].Label);
        Assert.Null(lines[1].Label); // an Outline's line holds only its marker

        Assert.Equal([P + "{10}{B0}"], lines[0].HashIds);
        Assert.Equal([P + "{20}{B0}"], lines[1].HashIds);
        Assert.Equal([P + "{34}{B0}"], lines[15].HashIds);
        Assert.Equal([P + "{38}{B0}", P + "{40}{B0}"], lines[16].HashIds); // a row: its cells' OEs
        Assert.Empty(lines[17].HashIds); // the delimiter row names the table, which isn't hashed
        Assert.Equal([P + "{43}{B0}", P + "{44}{B0}", P + "{46}{B0}", P + "{50}{B0}"], lines[18].HashIds);
        Assert.Equal([P + "{70}{B0}"], lines[21].HashIds);

        // Every hash a line names is one the page basis has.
        var basis = PageBasis.From(Fixture);
        Assert.All(lines.SelectMany(l => l.HashIds), id => Assert.True(basis.ElementHashes.ContainsKey(id), id));
    }

    [Fact]
    public void APageObjectWithoutAnId_IsAPlaceholderWithNoMarker()
    {
        var page = MarkdownPage.Render(FakeGateway.ReadFixture("synthetic/page-level-objects-Basic.xml"));
        var lines = page.Text.TrimEnd('\n').Split('\n');

        Assert.Equal("[image]", lines[^1]);
        Assert.Equal(["[image]", "[ink]", "[file]", "[recording]"], lines[^5..^1].Select(l => l[..l.IndexOf(' ', StringComparison.Ordinal)]));
    }

    [Fact]
    public void NotAPage_Throws_WithoutContent()
    {
        Assert.Throws<OneNoteXmlException>(() => MarkdownPage.Render("<one:Notebooks xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" />"));
        Assert.Throws<OneNoteXmlException>(() => MarkdownPage.Render("<one:Page"));
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
