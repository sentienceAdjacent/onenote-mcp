using System.Text.RegularExpressions;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Efficient page edits, line breaks inside tags and existing links (spine AD-7, change §4.4, Q7 and Q8): a text resent
/// with OneNote's line breaks inside its start tags put on one line is still unchanged, and an <c>onenote:</c> link
/// already in the same OE passes the link-form check, while every other check still applies.
/// </summary>
public sealed class HtmlUnchangedTextTests
{
    private const string Fixture = "synthetic/line-breaks-in-tags-Basic.xml";
    private const string Subject = "The XML for page P";
    private const string Id = "{5E900000-0000-4000-8000-000000000001}";
    private const string A = Id + "{21}{B0}";
    private const string B = Id + "{22}{B0}";

    /// <summary>The fixture as OneNote would return it: CRLF in the file, a line break after the tag name in each tag.</summary>
    private static string Read => FakeGateway.ReadFixture(Fixture);

    /// <summary>The fixture as a caller resends it, each tag on one line; nothing else changes.</summary>
    private static string OneLine(string xml) => Regex.Replace(xml, @"<(span|a)\r?\n", "<$1 ");

    /// <summary>The link in the fixture's first line, as written in the file.</summary>
    private static string LinkTag(string xml) => Regex.Match(xml, "<a\\r?\\nhref=\"onenote:[^\"]*\">Plan</a>").Value;

    private static string Page(params (string? Id, string Html)[] oes) =>
        "<one:Page xmlns:one=\"" + OneNoteXml.Namespace2013 + "\" ID=\"p\"><one:Outline><one:OEChildren>"
        + string.Concat(oes.Select(o => (o.Id is null ? "<one:OE>" : "<one:OE objectID=\"" + o.Id + "\">") + "<one:T><![CDATA[" + o.Html + "]]></one:T></one:OE>"))
        + "</one:OEChildren></one:Outline></one:Page>";

    private const string CloudLink =
        "onenote:#Plan&amp;section-id={5E9A0000-0000-4000-8000-000000000293}&amp;page-id={5E9B0000-0000-4000-8000-000000000293}&amp;end&amp;base-path=https://d.docs.live.net/0123456789abcdef/Documents/Notebook%20A/Section%20B.one";

    // --- The fixture --------------------------------------------------------------------------------------------------

    [Fact]
    public void Fixture_HoldsTheLineBreakFormSeenInNestedBasic_AndTheRefusedLinkForm()
    {
        Assert.Contains("<span\r\nstyle='font-weight:bold'>", Read, StringComparison.Ordinal);
        Assert.StartsWith("<a\r\nhref=\"onenote:#", LinkTag(Read), StringComparison.Ordinal);
        Assert.Equal(HtmlRefusalCause.OneNoteLinkForm, PageWriteScan.RefusedHtmlCause("<a href=\"" + CloudLink + "\">Plan</a>"));
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(Read, Read)); // exact equality: today's rule
    }

    [Fact]
    public void ResentOnOneLine_Passes()
    {
        var sent = OneLine(Read);

        Assert.NotEqual(Read, sent);
        Assert.DoesNotContain("<span\r\n", sent, StringComparison.Ordinal);
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(sent, Read));
        Assert.Empty(PageWriteScan.RefusedHtmlCauses(sent, Read));
        Assert.Null(UpdatePageContentWrite.HtmlRefusal(sent, Read, Subject)); // step 4's re-check is the same call
    }

    [Fact]
    public void LinkLineEdited_LinkKept_Passes()
    {
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(OneLine(Read).Replace("Friday", "Monday", StringComparison.Ordinal), Read));
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(Read.Replace("Friday", "Monday", StringComparison.Ordinal), Read));
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(Read.Replace(" first]]>", " first, then more]]>", StringComparison.Ordinal), Read));
    }

    [Fact]
    public void LinkMovedToAnotherOe_IsRefused()
    {
        var link = LinkTag(Read);
        var sent = Read.Replace(link, "Plan", StringComparison.Ordinal)
            .Replace(" &amp; more]]>", " &amp; more " + link + "]]>", StringComparison.Ordinal);

        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(sent, Read));
        Assert.Equal([HtmlRefusalCause.OneNoteLinkForm], PageWriteScan.RefusedHtmlCauses(sent, Read));
        Assert.NotNull(UpdatePageContentWrite.HtmlRefusal(sent, Read, Subject));
    }

    [Fact]
    public void NewDisallowedLinkInTheSameOe_IsRefused()
    {
        var link = LinkTag(Read);
        var other = link.Replace("{5E9B0000-0000-4000-8000-000000000293}", "{5E9C0000-0000-4000-8000-000000000293}", StringComparison.Ordinal);
        var changed = Read.Replace(link, other, StringComparison.Ordinal);
        var added = Read.Replace(" first]]>", " first " + other + "]]>", StringComparison.Ordinal);

        Assert.Equal([HtmlRefusalCause.OneNoteLinkForm], PageWriteScan.RefusedHtmlCauses(changed, Read));
        Assert.Equal([HtmlRefusalCause.OneNoteLinkForm], PageWriteScan.RefusedHtmlCauses(added, Read));
    }

    [Fact]
    public void NoReadGrant_EveryTextCountsAsNew()
    {
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Read, null));
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(OneLine(Read), null));
        Assert.Equal([HtmlRefusalCause.OneNoteLinkForm], PageWriteScan.RefusedHtmlCauses(OneLine(Read), null));
    }

    // --- Existing links ------------------------------------------------------------------------------------------------

    public static TheoryData<string> HiddenCharacters => new()
    {
        "&#1;", // U+0001 once the text is decoded (XML can't hold it raw)
        ((char)0x202E).ToString(), // right-to-left override, raw
        "%E2%80%AE", // the same, percent-encoded
        "&#x200B;", // zero-width space once decoded
    };

    [Theory]
    [MemberData(nameof(HiddenCharacters))]
    public void ExistingLinkWithAHiddenCharacter_IsRefused_WhenItsLineIsEdited(string hidden)
    {
        var link = "<a href=\"" + CloudLink.Replace("Plan&amp;", "Pl" + hidden + "an&amp;", StringComparison.Ordinal) + "\">Plan</a>";
        var read = Page((A, "Due " + link));

        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(read, read)); // unchanged: allowed as today
        Assert.Equal([HtmlRefusalCause.OneNoteLinkForm], PageWriteScan.RefusedHtmlCauses(Page((A, "Now due " + link)), read));
    }

    [Fact]
    public void ExistingLinkWithoutAHiddenCharacter_Passes_WhenItsLineIsEdited()
    {
        var link = "<a href=\"" + CloudLink + "\">Plan</a>";
        var read = Page((A, "Due " + link), (B, "Other"));

        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(Page((A, "Now due " + link), (B, "Other")), read));
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Page((A, "Now due"), (B, "Other " + link)), read)); // moved
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Page((null, "Now due " + link)), read)); // a new OE
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Page((A, "Now due <span>" + link + "</span>")), null));
    }

    [Fact]
    public void ExistingLink_EveryOtherCheckStillApplies()
    {
        var link = "<a href=\"" + CloudLink + "\">Plan</a>";
        var read = Page((A, "Due " + link));

        Assert.Equal([HtmlRefusalCause.Attribute], PageWriteScan.RefusedHtmlCauses(Page((A, "Due <a href=\"" + CloudLink + "\" title=\"x\">Plan</a>")), read));
        Assert.Equal([HtmlRefusalCause.Tag], PageWriteScan.RefusedHtmlCauses(Page((A, "Due " + link + "<img src=\"https://h/x.png\">")), read));
    }

    [Fact]
    public void ExistingLink_EscapedAsText_IsNotExisting()
    {
        // A link shown as text on the read (escaped markup) names no existing link.
        var read = Page((A, "Due &lt;a href=\"" + CloudLink + "\"&gt;Plan&lt;/a&gt;"));

        Assert.Equal([HtmlRefusalCause.OneNoteLinkForm], PageWriteScan.RefusedHtmlCauses(Page((A, "Due <a href=\"" + CloudLink + "\">Plan</a>")), read));
    }

    // --- Where the scans disagree, and equations -----------------------------------------------------------------------

    [Fact]
    public void ScansDisagree_QuotedGreaterThan_CountsAsChanged()
    {
        var read = Page((A, "<span\nclass='a>b'>x</span>"));

        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(read, read));
        Assert.Equal([HtmlRefusalCause.Attribute], PageWriteScan.RefusedHtmlCauses(Page((A, "<span class='a>b'>x</span>")), read));

        // Without the quoted '>', the scans agree and the same change is unchanged.
        var agreed = Page((A, "<span\nclass='ab'>x</span>"));
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(Page((A, "<span class='ab'>x</span>")), agreed));
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Page((B, "<span class='ab'>x</span>")), agreed)); // another OE
    }

    [Fact]
    public void EquationText_UnchangedExactly_Passes_ButNotNormalised()
    {
        const string Equation = "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi>x</mi></math><![endif]-->";
        var read = Page((A, "<span\nclass=x>a</span>" + Equation));

        Assert.Null(HtmlStopgap.ComparableText("<span\nclass=x>a</span>" + Equation));
        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(read, read));
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Page((A, "<span class=x>a</span>" + Equation)), read));
    }

    // --- ComparableText and ReadHrefs -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("plain text", "plain text")]
    [InlineData("<span\nstyle='a'>x</span>", "<span style='a'>x</span>")]
    [InlineData("<span\r\nstyle='a'>x</span>", "<span style='a'>x</span>")]
    [InlineData("<a \r\n\t href=\"h\"  >t\n  x</a>", "<a href=\"h\" >t\n  x</a>")] // text outside tags is exact
    [InlineData("<span style='a\n  b'>x</span>", "<span style='a\n  b'>x</span>")] // quoted values are exact
    [InlineData("<span style=\"a\"\nlang=\"en\">x</span\n>", "<span style=\"a\" lang=\"en\">x</span\n>")] // end tags are exact
    [InlineData("<span lang = en>x</span>", "<span lang = en>x</span>")]
    [InlineData("a <span\nstyle", "a <span style")] // a tag cut off at the end
    [InlineData("<b>\n</b>", "<b>\n</b>")]
    public void ComparableText_CollapsesWhitespaceInsideStartTagsOnly(string html, string expected) =>
        Assert.Equal(expected, HtmlStopgap.ComparableText(html));

    [Theory]
    [InlineData("<span style='a>b'>x</span>")] // a quoted '>'
    [InlineData("<!-- <b> -->x")] // a tag inside a comment
    [InlineData("<span title=\"<b>\">x</span>")] // a tag inside a quoted value
    [InlineData("<! x <b>y</b>")] // a bogus comment swallowing a tag
    public void ComparableText_IsNull_WhenTheScansDisagree(string html) =>
        Assert.Null(HtmlStopgap.ComparableText(html));

    [Fact]
    public void ReadHrefs_NamesOnlyRealOneNoteLinksBothScansSee()
    {
        Assert.Equal([CloudLink], HtmlStopgap.ReadHrefs("<a\nhref=\"" + CloudLink + "\">P</a> <a href=\"https://example.com/\">w</a>"));
        Assert.Empty(HtmlStopgap.ReadHrefs("&lt;a href=\"" + CloudLink + "\"&gt;P&lt;/a&gt;"));
        Assert.Empty(HtmlStopgap.ReadHrefs("<span title='<a href=\"" + CloudLink + "\">'>P</span>"));
    }
}
