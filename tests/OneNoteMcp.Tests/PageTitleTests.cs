using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>Backlog 43: <see cref="PageTitle"/>, the title <c>create_page</c> checks, escapes, sends and reads back.</summary>
public sealed class PageTitleTests
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string PageId = "{C4EA7E00-0000-4000-8000-000000000001}{1}{E1}";

    [Theory]
    [InlineData("Plan")]
    [InlineData("Plan <b>A</b> & B > C")]
    [InlineData("Déjà vu 日本 \uD83D\uDE00")] // a surrogate pair is one character, not half of one
    public void Problem_AcceptsOneLineOfText(string text) =>
        Assert.Equal((PageTitleProblem.None, -1), PageTitle.Problem(text));

    [Theory]
    [InlineData("a\n", 1)]
    [InlineData("a\rb", 1)]
    [InlineData("\tb", 0)]
    [InlineData("ab\u0000", 2)]
    [InlineData("a\u0085", 1)] // NEL, a C1 control
    [InlineData("a\u2028b", 1)] // line separator (Zl)
    [InlineData("a\u2029", 1)] // paragraph separator (Zp)
    [InlineData("a\u200B", 1)] // zero-width space (Cf)
    [InlineData("a\u202E", 1)] // right-to-left override (Cf)
    [InlineData("a\uFEFF", 1)] // byte-order mark (Cf)
    [InlineData("a\uFFFE", 1)]
    [InlineData("a\uFFFF", 1)]
    public void Problem_RefusesControlAndFormatCharacters_AtTheirPosition(string text, int index) =>
        Assert.Equal((PageTitleProblem.ControlCharacter, index), PageTitle.Problem(text));

    [Fact]
    public void Problem_RefusesHalfASurrogatePair()
    {
        // Built here: xUnit can't carry a lone surrogate in InlineData.
        Assert.Equal((PageTitleProblem.ControlCharacter, 1), PageTitle.Problem("a" + (char)0xD800));
        Assert.Equal((PageTitleProblem.ControlCharacter, 1), PageTitle.Problem("a" + (char)0xDC00 + "b"));
        Assert.Equal((PageTitleProblem.ControlCharacter, 2), PageTitle.Problem("ab" + (char)0xD800 + "c"));
    }

    [Fact]
    public void Problem_AllowsMaxLength_RefusesOneMore()
    {
        Assert.Equal(PageTitleProblem.None, PageTitle.Problem(new string('a', PageTitle.MaxLength)).Problem);
        Assert.Equal((PageTitleProblem.TooLong, PageTitle.MaxLength + 1), PageTitle.Problem(new string('a', PageTitle.MaxLength + 1)));
    }

    [Fact]
    public void Escape_EscapesOnlyAmpersandAndAngleBrackets()
    {
        Assert.Equal("a &lt;b&gt; &amp;amp; \"c\" 'd' é", PageTitle.Escape("a <b> &amp; \"c\" 'd' é"));
    }

    [Fact]
    public void Build_IsAPageIdAndAnIdLessTitle_SchemaValid_WithTheEscapedTextAsCData()
    {
        var xml = PageTitle.Build(PageId, "x ]]> <i>y</i> & z");

        Assert.Empty(SchemaValidation.Problems(xml));
        var page = XElement.Parse(xml);
        Assert.Equal(OneNoteXml.One + "Page", page.Name);
        Assert.Equal(["ID"], page.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.LocalName));
        Assert.Equal(PageId, (string?)page.Attribute("ID"));
        var title = Assert.Single(page.Elements());
        Assert.Equal(OneNoteXml.One + "Title", title.Name);
        Assert.Empty(title.DescendantsAndSelf().SelectMany(e => e.Attributes()));
        var oe = Assert.Single(title.Elements());
        Assert.Equal(OneNoteXml.One + "OE", oe.Name);
        var t = Assert.Single(oe.Elements());
        Assert.Equal(OneNoteXml.One + "T", t.Name);
        Assert.IsType<XCData>(Assert.Single(t.Nodes()));
        Assert.Equal("x ]]&gt; &lt;i&gt;y&lt;/i&gt; &amp; z", t.Value);
    }

    [Fact]
    public void Build_RefusesATitleWithAProblem_WithoutNamingIt()
    {
        var ex = Assert.Throws<ArgumentException>(() => PageTitle.Build(PageId, "Secret\nline"));
        Assert.DoesNotContain("Secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_ReadsBackWhatBuildSent()
    {
        const string sent = "Plan <b>A</b> & B";
        Assert.Equal(sent, PageTitle.Text(PageTitle.Build(PageId, sent)));
        Assert.True(PageTitle.Matches(PageTitle.Text(PageTitle.Build(PageId, sent)), sent));
    }

    [Fact]
    public void Text_StripsMarkup_DecodesEntities_JoinsOEsByLine()
    {
        var xml = $"<one:Page {Ns} ID=\"{PageId}\"><one:Title><one:OE><one:T><![CDATA[<span style='font-weight:bold'>A</span> &amp; B]]></one:T></one:OE><one:OE><one:T><![CDATA[C]]></one:T></one:OE></one:Title></one:Page>";

        Assert.Equal("A & B\nC", PageTitle.Text(xml));
    }

    [Fact]
    public void Text_IsNullWithoutATitle_EmptyForAnEmptyOne()
    {
        Assert.Null(PageTitle.Text($"<one:Page {Ns} ID=\"{PageId}\" />"));
        Assert.Equal(string.Empty, PageTitle.Text($"<one:Page {Ns} ID=\"{PageId}\"><one:Title><one:OE><one:T><![CDATA[]]></one:T></one:OE></one:Title></one:Page>"));
    }

    [Fact]
    public void Text_ThrowsOneNoteXmlException_ForSomethingElse()
    {
        Assert.Throws<OneNoteXmlException>(() => PageTitle.Text("<x/>"));
        Assert.Throws<OneNoteXmlException>(() => PageTitle.Text("<not xml"));
    }

    [Theory]
    [InlineData("Plan", "Plan", true)]
    [InlineData(" Plan ", "Plan", true)]
    [InlineData("a\u00A0b", "a b", true)]
    [InlineData("a  b", "a b", true)] // interior runs collapse
    [InlineData("a \u00A0\tb", "a b", true)]
    [InlineData("Caf\u00E9", "Cafe\u0301", true)] // NFC on both sides
    [InlineData("ab", "a b", false)]
    [InlineData("Plan", "plan", false)]
    [InlineData("", "Plan", false)]
    [InlineData(null, "Plan", false)]
    public void Matches_NormalisesToNfc_CollapsesWhitespaceRuns_IgnoresOuterWhitespace_Only(string? readBack, string sent, bool expected) =>
        Assert.Equal(expected, PageTitle.Matches(readBack, sent));
}
