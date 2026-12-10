using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// #323: <see cref="PageText.Snippet"/>, the excerpt <c>find_pages</c> returns in <c>meta.snippets</c>, on text shaped as
/// <see cref="PageText.Of"/> gives it (an empty title line first, one line per <c>one:T</c>).
/// </summary>
public sealed class PageTextSnippetTests
{
    private const int Cap = 200;
    private static readonly string Ellipsis = PageText.Ellipsis.ToString();

    private static string? Snippet(string text, string query, int cap = Cap) => PageText.Snippet(text, PageText.Terms(query), cap);

    [Fact]
    public void ShortText_IsWholeWithWhitespaceCollapsed_NoEllipsis()
    {
        Assert.Equal("Trip plans Pack the tent", Snippet("Trip plans\nPack the tent", "tent"));
        Assert.Equal("Trip plans Pack the tent", Snippet("\n  Trip plans\n\n\tPack   the tent \n", "tent"));
    }

    [Fact]
    public void CapturedPageText_IsSnippetedLikeItsCollapsedText()
    {
        var xml = "<?xml version=\"1.0\"?>\n<one:Page xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" ID=\"{p}\" name=\"Trip plans\">"
            + "<one:Title><one:OE><one:T><![CDATA[Trip plans]]></one:T></one:OE></one:Title><one:Outline><one:OEChildren>"
            + "<one:OE><one:T><![CDATA[<span lang='en'>Pack</span> the &amp; tent]]></one:T></one:OE></one:OEChildren></one:Outline></one:Page>";

        Assert.Equal("Trip plans Pack the & tent", Snippet(PageText.Of(xml), "TENT"));
    }

    [Fact]
    public void LongText_MatchInTheMiddle_IsCappedCentredAndCutBothEnds()
    {
        var text = new string('a', 497) + " tent " + new string('b', 497);
        var at = text.IndexOf("tent", StringComparison.Ordinal);
        Assert.Equal(498, at);

        var snippet = Snippet(text, "tent")!;

        Assert.True(snippet.Length <= Cap, snippet.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.StartsWith(Ellipsis, snippet, StringComparison.Ordinal);
        Assert.EndsWith(Ellipsis, snippet, StringComparison.Ordinal);
        var centre = snippet.IndexOf("tent", StringComparison.Ordinal) + 2;
        Assert.InRange(centre, (snippet.Length / 2) - 3, (snippet.Length / 2) + 3);
    }

    [Fact]
    public void MatchNearTheStart_ClampsToTheStart_NoLeadingEllipsis()
    {
        var text = "tent " + new string('x', 995);

        var snippet = Snippet(text, "tent")!;

        Assert.Equal(Cap, snippet.Length);
        Assert.StartsWith("tent", snippet, StringComparison.Ordinal);
        Assert.EndsWith(Ellipsis, snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void MatchNearTheEnd_ClampsToTheEnd_NoTrailingEllipsis()
    {
        var text = new string('x', 995) + " tent";

        var snippet = Snippet(text, "tent")!;

        Assert.Equal(Cap, snippet.Length);
        Assert.StartsWith(Ellipsis, snippet, StringComparison.Ordinal);
        Assert.EndsWith("tent", snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void GoldenExample_CentredAsFarAsTheEndAllows()
    {
        var snippet = Snippet("\nDay 1\nDrive to the lake\nDay 2\nHike to the ridge and pitch the tent", "TENT", 30)!;

        Assert.True(snippet.Length <= 30);
        Assert.StartsWith(Ellipsis, snippet, StringComparison.Ordinal);
        Assert.EndsWith("the ridge and pitch the tent", snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void SeveralTerms_CentresOnTheEarliest()
    {
        var text = new string('a', 300) + " stove " + new string('b', 300) + " tent " + new string('c', 300);

        var snippet = Snippet(text, "tent stove")!;

        Assert.Contains("stove", snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("tent", snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void Case_IsIgnoredForTheMatch_AndKeptInTheSnippet()
    {
        Assert.Equal("Pack the TENT", Snippet("Pack the TENT", "tent"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ASurrogatePairAtEitherCut_IsNeverSplit(int shift)
    {
        // Emoji every few characters, so some cut point lands inside a pair for each shift.
        var unit = "ab\U0001F3D5c";
        var text = new string('z', shift) + string.Concat(Enumerable.Repeat(unit, 100)) + " tent " + string.Concat(Enumerable.Repeat(unit, 100));

        for (var cap = 10; cap < 60; cap++)
        {
            var snippet = Snippet(text, "tent", cap)!;

            Assert.True(snippet.Length <= cap);
            for (var i = 0; i < snippet.Length; i++)
            {
                if (char.IsHighSurrogate(snippet[i]))
                {
                    Assert.True(i + 1 < snippet.Length && char.IsLowSurrogate(snippet[i + 1]), "lone high surrogate");
                    i++;
                }
                else
                {
                    Assert.False(char.IsLowSurrogate(snippet[i]), "lone low surrogate");
                }
            }
        }
    }

    [Fact]
    public void NoTermInTheText_OrNoTerms_IsNull()
    {
        Assert.Null(Snippet("Pack the stove", "tent"));
        Assert.Null(Snippet("Pack the stove", string.Empty));
        Assert.Null(Snippet("Pack the stove", "   "));
        Assert.Null(Snippet(string.Empty, "tent"));
    }

    [Fact]
    public void OnlyOneTermInTheText_IsCentredOnIt()
    {
        // The other term is only in the title, as when a page is read because its name lacks one term.
        var text = new string('a', 400) + " tent " + new string('b', 400);

        var snippet = Snippet(text, "trip tent")!;

        Assert.Contains("tent", snippet, StringComparison.Ordinal);
        Assert.True(snippet.Length <= Cap);
    }
}
