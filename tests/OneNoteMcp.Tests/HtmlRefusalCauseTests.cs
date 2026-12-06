using System.Reflection;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// GitHub #265: a refused page write names the first cause the HTML stopgap found in each refused text, with its fix, in
/// fixed wording, and the rule itself is unchanged.
/// </summary>
public sealed class HtmlRefusalCauseTests
{
    private const string Subject = "The XML for page P";

    private static string Xml(params string[] texts) =>
        "<one:Page xmlns:one=\"" + OneNoteXml.Namespace2013 + "\" ID=\"p\"><one:Outline><one:OEChildren>"
        + string.Concat(texts.Select(t => "<one:OE><one:T><![CDATA[" + t + "]]></one:T></one:OE>"))
        + "</one:OEChildren></one:Outline></one:Page>";

    private const string BadEquation =
        "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mglyph/><mi>x</mi></math><![endif]-->";

    public static TheoryData<string, HtmlRefusalCause> Matrix => new()
    {
        { "<a href=\"file:///C:/a/b.txt\">file:///C:/a/b.txt</a>", HtmlRefusalCause.FileOutsideLink },
        { "<a href=\"file:///C:\\a\\b.txt\">x</a>", HtmlRefusalCause.FileLinkBackslash },
        { "<a href=\"file:///C:%5Ca%5Cb.txt\">x</a>", HtmlRefusalCause.FileLinkBackslash },
        { "<a href=\"file:///C:/a/b.txt?x\">x</a>", HtmlRefusalCause.FileLinkForm },
        { "<a href=\"onenote:///C:/a/../b.one\">x</a>", HtmlRefusalCause.OneNoteLinkForm },
        { "<a href=\"ftp://h/x\">x</a>", HtmlRefusalCause.Link },
        { "<img src=\"https://h/x.png\">", HtmlRefusalCause.Tag },
        { "<span class=\"x\">t</span>", HtmlRefusalCause.Attribute },
        { "<span style=\"color:`red`\">t</span>", HtmlRefusalCause.AttributeBacktick },
        { "<span style=\"background:url(https://h/x)\">t</span>", HtmlRefusalCause.Css },
        { "<!-- x -->t", HtmlRefusalCause.Comment },
        { BadEquation, HtmlRefusalCause.Equation },
        { "&bogus;", HtmlRefusalCause.Entity },
        { "a </x> b", HtmlRefusalCause.EndTag },
        { "<" + (char)0xE9, HtmlRefusalCause.NonAsciiTagStart },
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void ARefusedText_NamesItsCause_AndItsFix(string html, HtmlRefusalCause cause)
    {
        Assert.Equal(cause, PageWriteScan.RefusedHtmlCause(html));
        Assert.Equal([cause], PageWriteScan.RefusedHtmlCauses(Xml(html), null));

        var ex = UpdatePageContentWrite.HtmlRefusal(Xml(html), null, Subject);

        Assert.NotNull(ex);
        Assert.Equal(UpdatePageContentWrite.RefusedHtmlUserAction, ex.UserAction);
        Assert.Contains("1 new or changed text(s) whose HTML page writes don't accept yet", ex.Message, StringComparison.Ordinal);
        Assert.Contains(UpdatePageContentWrite.HtmlRefusalFix(cause), ex.Message, StringComparison.Ordinal);
        foreach (var other in Enum.GetValues<HtmlRefusalCause>().Where(c => c != cause))
        {
            Assert.DoesNotContain(UpdatePageContentWrite.HtmlRefusalFix(other), ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AFileUrlAsLinkText_SaysToShowThePathOrAName_NotThatAPathIsRefused()
    {
        var ex = UpdatePageContentWrite.HtmlRefusal(Xml("<a href=\"file:///C:/a/b.txt\">file:///C:/a/b.txt</a>"), null, Subject)!;

        Assert.Contains("file: URL outside a link's href", ex.Message, StringComparison.Ordinal);
        Assert.Contains("show the path itself (a full path is fine as text) or a name", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoTextsWithTwoCauses_NameBothCauses_OnceEach()
    {
        var file = "<a href=\"file:///C:/a/b.txt\">file:///C:/a/b.txt</a>";
        var xml = Xml(file, "<img src=\"https://h/x.png\">", file, "<img src=\"https://h/y.png\">");

        Assert.Equal([HtmlRefusalCause.FileOutsideLink, HtmlRefusalCause.Tag], PageWriteScan.RefusedHtmlCauses(xml, null));
        var ex = UpdatePageContentWrite.HtmlRefusal(xml, null, Subject)!;
        Assert.Contains("4 new or changed text(s)", ex.Message, StringComparison.Ordinal);
        foreach (var cause in new[] { HtmlRefusalCause.FileOutsideLink, HtmlRefusalCause.Tag })
        {
            var fix = UpdatePageContentWrite.HtmlRefusalFix(cause);
            var first = ex.Message.IndexOf(fix, StringComparison.Ordinal);
            Assert.True(first >= 0);
            Assert.Equal(-1, ex.Message.IndexOf(fix, first + 1, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AnAllowedText_IsNotRefused()
    {
        var html = "<a href=\"https://h\">C:\\a\\b.txt</a>";

        Assert.Null(PageWriteScan.RefusedHtmlCause(html));
        Assert.Empty(PageWriteScan.RefusedHtmlCauses(Xml(html), null));
        Assert.Null(UpdatePageContentWrite.HtmlRefusal(Xml(html), null, Subject));
    }

    [Fact]
    public void AnUnchangedTextOnTheSameElement_GivesNoCause_AsItIsNotCounted()
    {
        var page = "<one:Page xmlns:one=\"" + OneNoteXml.Namespace2013 + "\" ID=\"p\"><one:Outline><one:OEChildren>"
            + "<one:OE objectID=\"{5E900000-0000-4000-8000-000000000001}{95}{B0}\"><one:T><![CDATA[<img src=\"https://h/x.png\">]]></one:T></one:OE>"
            + "</one:OEChildren></one:Outline></one:Page>";

        Assert.Empty(PageWriteScan.RefusedHtmlCauses(page, page));
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(page, page));
        Assert.Equal([HtmlRefusalCause.Tag], PageWriteScan.RefusedHtmlCauses(page, null));
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void TheMessage_NeverEchoesTheText(string html, HtmlRefusalCause cause)
    {
        _ = cause;
        var marked = html.Replace("b.txt", "zqsecret.txt", StringComparison.Ordinal).Replace("h/x", "zqsecret/x", StringComparison.Ordinal)
            .Replace("class", "zqsecret", StringComparison.Ordinal).Replace("bogus", "zqsecret", StringComparison.Ordinal)
            .Replace("red", "zqsecret", StringComparison.Ordinal).Replace("</x>", "</zqsecret>", StringComparison.Ordinal)
            .Replace("mglyph", "zqsecret", StringComparison.Ordinal);
        Assert.NotNull(PageWriteScan.RefusedHtmlCause(marked));

        var ex = UpdatePageContentWrite.HtmlRefusal(Xml(marked), null, Subject)!;
        Assert.DoesNotContain("zqsecret", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("zqsecret", ex.UserAction, StringComparison.Ordinal);
    }

    /// <summary>Every string the existing HasRefusedHtml theories feed the scan, read from their InlineData.</summary>
    public static TheoryData<string> ExistingScanInputs() => [.. ScanInputs()];

    private static List<string> ScanInputs()
    {
        var data = new List<string>();
        foreach (var method in typeof(PageWriteSecurityTests).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name.StartsWith("HasRefusedHtml_", StringComparison.Ordinal)))
        {
            foreach (var attribute in method.GetCustomAttributesData().Where(a => a.AttributeType == typeof(InlineDataAttribute)))
            {
                var args = (IReadOnlyCollection<CustomAttributeTypedArgument>)attribute.ConstructorArguments[0].Value!;
                if (args.FirstOrDefault().Value is string text)
                {
                    data.Add(text);
                }
            }
        }

        return data;
    }

    [Fact]
    public void TheCrossCheck_ReadsTheExistingTheories()
    {
        var inputs = ScanInputs();
        Assert.True(inputs.Count > 100, $"only {inputs.Count} inputs found");
        Assert.Contains(inputs, PageWriteScan.HasRefusedHtml);
        Assert.Contains(inputs, t => !PageWriteScan.HasRefusedHtml(t));
    }

    [Theory]
    [MemberData(nameof(ExistingScanInputs))]
    public void ACause_IsGivenExactlyWhenTheScanRefuses(string text) =>
        Assert.Equal(PageWriteScan.HasRefusedHtml(text), PageWriteScan.RefusedHtmlCause(text) is not null);
}
