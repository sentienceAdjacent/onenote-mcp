using System.Text.RegularExpressions;
using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Backlog 45: every <c>one:QuickStyleDef</c> and <c>one:TagDef</c> the sent content references and the sent XML lacks is
/// copied in from step 3's read, as the read's own text, by text span (AD-4), in schema order; a reference nothing defines
/// is reported and nothing is added. Over the synthetic page <c>synthetic/styled-tagged-page-Basic.xml</c>: TagDefs 0–4,
/// QuickStyleDefs 0–10, a title (OE 10), Outline 20 with OEs 21–29 in styles 1–9, and Outline 40 with tagged OEs 41 (tag 2),
/// 42 (tags 0 and 3), 43 (a list item, tag 4) and a table cell OE 48 (style 10, tag 1).
/// </summary>
public sealed class SentDefinitionsTests
{
    internal const string PageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000045}";
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    internal static string Read => FakeGateway.ReadFixture("synthetic/styled-tagged-page-Basic.xml");

    internal static string G(int n) => $"{{5E900000-0000-4000-8000-000000000001}}{{{n}}}{{B0}}";

    /// <summary>A partial page holding <paramref name="body"/>.</summary>
    internal static string Sent(string body) => $"<?xml version=\"1.0\"?><one:Page {Ns} ID=\"{PageId}\">{body}</one:Page>";

    /// <summary>The read's definition of <paramref name="kind"/> at <paramref name="index"/>, exactly as its text reads.</summary>
    internal static string ReadDef(string kind, int index) =>
        Regex.Match(Read, $"<one:{kind} index=\"{index}\"[^>]*/>").Value is { Length: > 0 } text ? text : throw new InvalidOperationException($"no {kind} {index}");

    /// <summary>Element <paramref name="n"/> of the read page as sent text, changed by <paramref name="edit"/>.</summary>
    internal static string AsRead(int n, Action<XElement>? edit = null)
    {
        var element = new XElement(XDocument.Parse(Read).Descendants().Single(e => (string?)e.Attribute("objectID") == G(n)));
        edit?.Invoke(element);
        return element.ToString(SaveOptions.DisableFormatting).Replace(" " + Ns, string.Empty, StringComparison.Ordinal);
    }

    private static SentDefinitionsResult Complete(string sent, string? read = null) => SentDefinitions.Complete(sent, read ?? Read);

    private static void AssertValid(string xml) => Assert.Empty(SchemaValidation.Problems(xml));

    // --- The I/O matrix ----------------------------------------------------------------------------------------------

    [Fact]
    public void AStyledBoxResent_GetsDefinitions1To9_AndNothingElseChanges()
    {
        var outline = AsRead(20);
        var sent = Sent(outline);

        var result = Complete(sent);

        var defs = string.Concat(Enumerable.Range(1, 9).Select(i => ReadDef("QuickStyleDef", i)));
        Assert.Equal(Sent(defs + outline), result.Xml);
        Assert.Empty(result.Undefined);
        Assert.Equal(Enumerable.Range(1, 9).Select(i => new DefinitionRef(DefinitionKind.QuickStyleDef, $"{i}")), result.Added);
        AssertValid(result.Xml);
    }

    [Fact]
    public void ATaggedLineEdited_GetsItsTagDef()
    {
        var oe = AsRead(41, e => e.Element(One + "T")!.Value = "edited");
        var body = $"<one:Outline objectID=\"{G(40)}\"><one:OEChildren>{oe}</one:OEChildren></one:Outline>";

        var result = Complete(Sent(body));

        Assert.Equal(Sent(ReadDef("TagDef", 2) + ReadDef("QuickStyleDef", 1) + body), result.Xml);
        AssertValid(result.Xml);
    }

    [Fact]
    public void ADefinitionTheCallerSends_IsKeptAsSent_AndTheOthersAreAddedAfterIt()
    {
        // The caller's def 3 differs from the page's (and is spelled its own way); the page's 5 is added after it.
        const string mine = "<one:QuickStyleDef  name='h2' index='3' font='Arial' fontSize='15' />";
        const string body = "<one:Outline><one:OEChildren><one:OE quickStyleIndex=\"3\"><one:T>a</one:T></one:OE><one:OE quickStyleIndex=\"5\"><one:T>b</one:T></one:OE></one:OEChildren></one:Outline>";

        var result = Complete(Sent(mine + body));

        Assert.Equal(Sent(mine + ReadDef("QuickStyleDef", 5) + body), result.Xml);
        Assert.Equal([new DefinitionRef(DefinitionKind.QuickStyleDef, "5")], result.Added);
    }

    [Fact]
    public void AnIndexNothingDefines_IsUndefined_AndNothingIsAdded()
    {
        var sent = Sent("<one:Outline><one:OEChildren><one:OE quickStyleIndex=\"1\"><one:Tag index=\"9\" /><one:T>a</one:T></one:OE><one:OE quickStyleIndex=\"12\"><one:T>b</one:T></one:OE></one:OEChildren></one:Outline>");

        var result = Complete(sent);

        Assert.Same(sent, result.Xml);
        Assert.Empty(result.Added);
        Assert.Equal([new DefinitionRef(DefinitionKind.TagDef, "9"), new DefinitionRef(DefinitionKind.QuickStyleDef, "12")], result.Undefined);
    }

    [Theory]
    [InlineData("<one:Outline><one:OEChildren><one:OE><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>")]
    [InlineData("<one:QuickStyleDef index=\"7\" name=\"h1\" font=\"Calibri\" fontSize=\"16.0\" /><one:Outline><one:OEChildren><one:OE quickStyleIndex=\"7\"><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>")]
    [InlineData("")]
    public void NothingMissing_TheSameStringComesBack(string body)
    {
        var sent = Sent(body);

        Assert.Same(sent, Complete(sent).Xml);
        Assert.Same(sent, SentDefinitions.Complete(sent, null).Xml);
    }

    [Fact]
    public void WithoutARead_NothingIsAdded_AndEveryMissingReferenceIsUndefined()
    {
        // A protected section without a read grant (Phill, 2026-12-02, Q1): the content must bring its own definitions.
        var sent = Sent("<one:TagDef index=\"0\" name=\"To Do\" type=\"0\" symbol=\"3\" /><one:Outline><one:OEChildren><one:OE quickStyleIndex=\"1\"><one:Tag index=\"0\" /><one:T>a</one:T></one:OE></one:OEChildren></one:Outline>");

        var result = SentDefinitions.Complete(sent, null);

        Assert.Same(sent, result.Xml);
        Assert.Equal([new DefinitionRef(DefinitionKind.QuickStyleDef, "1")], result.Undefined);
    }

    [Fact]
    public void ATitle_GetsPageTitle_BeforeIt()
    {
        var title = $"<one:Title>{AsRead(10)}</one:Title>";

        var result = Complete(Sent(title));

        Assert.Equal(Sent(ReadDef("QuickStyleDef", 0) + title), result.Xml);
        AssertValid(result.Xml);
    }

    // --- Schema order, tags in lists and tables, spellings -----------------------------------------------------------

    [Fact]
    public void TheTaggedBox_GetsEveryTagDef_TwoOnALine_InAListAndInACell_TagDefsFirst()
    {
        var outline = AsRead(40);

        var result = Complete(Sent(outline));

        var expected = string.Concat(Enumerable.Range(0, 5).Select(i => ReadDef("TagDef", i))) + ReadDef("QuickStyleDef", 1) + ReadDef("QuickStyleDef", 10);
        Assert.Equal(Sent(expected + outline), result.Xml);
        AssertValid(result.Xml);
    }

    [Fact]
    public void AddedDefinitions_FitAroundTheSentOnes_InSchemaOrder()
    {
        // Sent: TagDef 0, then QuickStyleDef 1, then Title and an Outline using tag 3, styles 0, 1 and 5. Each added
        // definition goes just before the next element of the root, so the caller's whitespace stays where it was.
        var tag0 = ReadDef("TagDef", 0);
        var style1 = ReadDef("QuickStyleDef", 1);
        const string settings = "<one:PageSettings RTL=\"false\" color=\"automatic\"><one:PageSize><one:Automatic /></one:PageSize><one:RuleLines visible=\"false\" /></one:PageSettings>";
        var title = $"<one:Title>{AsRead(10)}</one:Title>";
        const string outline = "<one:Outline><one:OEChildren><one:OE quickStyleIndex=\"5\"><one:Tag index=\"3\" /><one:Tag index=\"0\" /><one:T>a</one:T></one:OE><one:OE quickStyleIndex=\"1\"><one:T>b</one:T></one:OE></one:OEChildren></one:Outline>";

        var result = Complete(Sent(tag0 + "\n  " + style1 + "\n  " + settings + title + outline));

        Assert.Equal(
            Sent(tag0 + "\n  " + ReadDef("TagDef", 3) + style1 + "\n  " + ReadDef("QuickStyleDef", 0) + ReadDef("QuickStyleDef", 5) + settings + title + outline),
            result.Xml);
        AssertValid(result.Xml);
    }

    [Fact]
    public void AnOtherPrefix_IsUsedForTheAddedDefinitions()
    {
        var sent = $"<o:Page xmlns:o=\"{OneNoteXml.Namespace2013}\" ID=\"{PageId}\"><o:Outline><o:OEChildren><o:OE quickStyleIndex=\"2\"><o:Tag index=\"1\" /><o:T>a</o:T></o:OE></o:OEChildren></o:Outline></o:Page>";

        var result = Complete(sent);

        var tag = ReadDef("TagDef", 1).Replace("<one:", "<o:", StringComparison.Ordinal);
        var style = ReadDef("QuickStyleDef", 2).Replace("<one:", "<o:", StringComparison.Ordinal);
        Assert.Equal(sent.Replace("\"><o:Outline>", "\">" + tag + style + "<o:Outline>", StringComparison.Ordinal), result.Xml);
        AssertValid(result.Xml);
    }

    [Fact]
    public void TheDefaultNamespace_IsUsedForTheAddedDefinitions()
    {
        var sent = $"<Page xmlns=\"{OneNoteXml.Namespace2013}\" ID=\"{PageId}\"><Outline><OEChildren><OE quickStyleIndex=\"2\"><T>a</T></OE></OEChildren></Outline></Page>";

        var result = Complete(sent);

        var style = ReadDef("QuickStyleDef", 2).Replace("<one:", "<", StringComparison.Ordinal);
        Assert.Equal(sent.Replace("\"><Outline>", "\">" + style + "<Outline>", StringComparison.Ordinal), result.Xml);
        AssertValid(result.Xml);
    }

    [Fact]
    public void IndexesCompareAsNumbers()
    {
        var sent = Sent("<one:QuickStyleDef index=\"02\" name=\"h1\" font=\"Calibri\" fontSize=\"16.0\" /><one:Outline><one:OEChildren><one:OE quickStyleIndex=\"2\"><one:T>a</one:T></one:OE><one:OE quickStyleIndex=\"03\"><one:T>b</one:T></one:OE></one:OEChildren></one:Outline>");

        var result = Complete(sent);

        Assert.Equal([new DefinitionRef(DefinitionKind.QuickStyleDef, "3")], result.Added);
        Assert.Contains(ReadDef("QuickStyleDef", 3), result.Xml, StringComparison.Ordinal);
    }

    [Fact]
    public void LookAlikes_InTextOrAnotherNamespace_AreNotReferences()
    {
        var sent = Sent("<one:Outline><one:OEChildren><one:OE><one:T><![CDATA[<one:Tag index=\"4\"/> quickStyleIndex=\"3\"]]></one:T></one:OE></one:OEChildren></one:Outline>");

        var foreign = $"<one:Page {Ns} xmlns:f=\"urn:f\" ID=\"{PageId}\"><f:Tag index=\"4\" /></one:Page>";

        Assert.Same(sent, Complete(sent).Xml);
        Assert.Same(foreign, Complete(foreign).Xml);
    }

    [Fact]
    public void TheReadsFirstDefinitionOfAnIndex_Wins()
    {
        var read = $"<one:Page {Ns} ID=\"{PageId}\"><one:QuickStyleDef index=\"1\" name=\"p\" font=\"A\" fontSize=\"11\" /><one:QuickStyleDef index=\"1\" name=\"p\" font=\"B\" fontSize=\"11\" /></one:Page>";

        var result = SentDefinitions.Complete(Sent("<one:Outline><one:OEChildren><one:OE quickStyleIndex=\"1\"><one:T>a</one:T></one:OE></one:OEChildren></one:Outline>"), read);

        Assert.Contains("font=\"A\"", result.Xml, StringComparison.Ordinal);
        Assert.DoesNotContain("font=\"B\"", result.Xml, StringComparison.Ordinal);
    }

    [Fact]
    public void BrokenXml_ThrowsWithItsPositionOnly()
    {
        var error = Assert.Throws<OneNoteXmlException>(() => SentDefinitions.Complete("<one:Page " + Ns + "><one:OE quickStyleIndex=\"secret", Read));

        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }
}
