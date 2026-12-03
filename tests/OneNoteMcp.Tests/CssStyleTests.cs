using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>Backlog 60: <see cref="CssStyle"/>, the parse and value compare behind the read-back's <c>style</c> compare (AD-7).</summary>
public sealed class CssStyleTests
{
    [Theory]
    [InlineData("#FF0000", 0xFF0000)]
    [InlineData("#ff0000", 0xFF0000)]
    [InlineData("#F00", 0xFF0000)]
    [InlineData("#abc", 0xAABBCC)]
    [InlineData("rgb(255, 0, 0)", 0xFF0000)]
    [InlineData("RGB(83,129,53)", 0x538135)]
    [InlineData("rgb(83 129 53)", 0x538135)]
    [InlineData("red", 0xFF0000)]
    [InlineData("Red", 0xFF0000)]
    [InlineData("rebeccapurple", 0x663399)]
    [InlineData("grey", 0x808080)]
    [InlineData(" white ", 0xFFFFFF)]
    [InlineData("rgb(100%, 0%, 0%)", 0xFF0000)]
    [InlineData("rgb(50%, 50%, 50%)", 0x808080)]
    [InlineData("rgba(255, 0, 0, 1)", 0xFF0000)]
    [InlineData("rgba(255 0 0 / 100%)", 0xFF0000)]
    [InlineData("hsl(0, 100%, 50%)", 0xFF0000)]
    [InlineData("hsl(120deg 100% 25%)", 0x008000)]
    [InlineData("hsl(240, 100%, 50%)", 0x0000FF)]
    [InlineData("hsl(0, 0%, 100%)", 0xFFFFFF)]
    [InlineData("HSLA(0, 100%, 50%, 1)", 0xFF0000)]
    public void Rgb_ReadsHexRgbAndNamedColours(string value, int expected)
    {
        Assert.Equal(expected, CssStyle.Rgb(value));
    }

    [Theory]
    [InlineData("automatic")]
    [InlineData("#FF00")]
    [InlineData("#GG0000")]
    [InlineData("#FF00000")]
    [InlineData("rgb(256, 0, 0)")]
    [InlineData("rgb(1, 2)")]
    [InlineData("rgb(101%, 0%, 0%)")]
    [InlineData("rgba(255, 0, 0, 0.5)")]
    [InlineData("hsla(0, 100%, 50%, 0.5)")]
    [InlineData("hsl(0, 100, 50)")]
    [InlineData("hsl(0, 120%, 50%)")]
    [InlineData("notacolour")]
    [InlineData("")]
    public void Rgb_IsNull_ForAnythingElse(string value)
    {
        Assert.Null(CssStyle.Rgb(value));
    }

    [Theory]
    [InlineData("#FF0000", "red", true)]
    [InlineData("#F00", "rgb(255,0,0)", true)]
    [InlineData("#538135", "#7BB955", false)]
    [InlineData("automatic", "Automatic", true)]
    [InlineData("automatic", "#000000", false)]
    [InlineData("hsl(0,100%,50%)", "red", true)]
    [InlineData("rgba(255, 0, 0, 0.5)", "red", false)]
    [InlineData("rgba(255, 0, 0, 0.5)", "RGBA(255, 0, 0, 0.5)", true)]
    public void SameColour_ComparesByValue_ElseAsTextIgnoringCase(string a, string b, bool same)
    {
        Assert.Equal(same, CssStyle.SameColour(a, b));
    }

    [Theory]
    [InlineData("11pt", "11.0pt", true)]
    [InlineData("11pt", "11px", false)]
    [InlineData("11pt", "12pt", false)]
    [InlineData("bold", "BOLD", true)]
    [InlineData("bold", "normal", false)]
    [InlineData("#000", "black", true)]
    public void SameValue_ColoursByValue_NumbersWithTheSameUnitByNumber_ElseTextIgnoringCase(string a, string b, bool same)
    {
        Assert.Equal(same, CssStyle.SameValue(a, b));
    }

    [Fact]
    public void Parse_LowerCasesProperties_TrimsValuesAndFontQuotes_AndTheLastOfARepeatWins()
    {
        var declarations = CssStyle.Parse(" Color : red ; font-family:'Calibri Light';color:#538135; ");

        Assert.Equal(
            [new("font-family", "Calibri Light"), new KeyValuePair<string, string>("color", "#538135")],
            declarations);
    }

    [Theory]
    [InlineData("color")]
    [InlineData(":red")]
    [InlineData("color:red;bold")]
    public void Parse_IsNull_WhenADeclarationHasNoPropertyOrColon(string style)
    {
        Assert.Null(CssStyle.Parse(style));
    }

    [Fact]
    public void Parse_AnEmptyStyle_HasNoDeclarations()
    {
        Assert.Empty(CssStyle.Parse(string.Empty)!);
    }
}
