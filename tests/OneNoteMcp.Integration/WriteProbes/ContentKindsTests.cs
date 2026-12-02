using System.Xml.Linq;
using Xunit;

namespace OneNoteMcp.Integration.WriteProbes;

/// <summary>Backlog 46's verdict logic (<see cref="ContentKinds"/>), on small inline XML. These run without OneNote.</summary>
public sealed class ContentKindsTests
{
    private const string Ns = OneNoteMcp.Xml.OneNoteXml.Namespace2013;
    private static readonly XNamespace One = Ns;

    private static XElement Page(string body) => XElement.Parse($$"""<one:Page xmlns:one="{{Ns}}" ID="{P}" lastModifiedTime="2026-12-01T00:00:00.000Z">{{body}}</one:Page>""");

    private static XElement Oe(XElement page, string objectId) => ContentKinds.ByObjectId(page, objectId)!;

    [Fact]
    public void Features_TagsListsStylesAndAlignment()
    {
        var page = Page("""
            <one:TagDef index="0" type="0" symbol="3" name="To Do" />
            <one:TagDef index="1" type="13" symbol="13" name="Important" />
            <one:QuickStyleDef index="1" name="h2" />
            <one:Outline objectID="{O}"><one:OEChildren>
              <one:OE objectID="{A}" quickStyleIndex="1" alignment="center">
                <one:Tag index="0" completed="true" /><one:Tag index="1" />
                <one:List><one:Number numberSequence="0" numberFormat="##." text="5." /></one:List>
                <one:T><![CDATA[x]]></one:T>
              </one:OE>
            </one:OEChildren></one:Outline>
            """);

        Assert.Equal(
            ["align:center", "list:number:0:##.", "style:h2", "tag:i0/t0:done", "tag:i1/t13"],
            ContentKinds.Features(Oe(page, "{A}")));
    }

    [Fact]
    public void Features_TableTraits_AndNestedOesKeepTheirOwn()
    {
        var page = Page("""
            <one:Outline objectID="{O}"><one:OEChildren>
              <one:OE objectID="{A}">
                <one:Table bordersVisible="false" hasHeaderRow="true">
                  <one:Columns><one:Column index="0" width="50" isLocked="true" /></one:Columns>
                  <one:Row><one:Cell shadingColor="#FF0000"><one:OEChildren>
                    <one:OE objectID="{C}"><one:List><one:Bullet bullet="2" /></one:List><one:T><![CDATA[in cell]]></one:T></one:OE>
                  </one:OEChildren></one:Cell></one:Row>
                </one:Table>
              </one:OE>
            </one:OEChildren></one:Outline>
            """);

        Assert.Equal(
            ["table", "table:header-row", "table:locked-width", "table:no-borders", "table:shading"],
            ContentKinds.Features(Oe(page, "{A}")));
        Assert.Equal(["list:bullet:2"], ContentKinds.Features(Oe(page, "{C}")));
        Assert.Equal(["{C}"], ContentKinds.DescendantKeys(Oe(page, "{A}")));
        Assert.Equal(["{A}", "{O}"], ContentKinds.AncestorKeys(page, "{C}"));
    }

    [Fact]
    public void Features_ImagesInkFilesLinksAndUnknownElements()
    {
        var page = Page("""
            <one:Outline objectID="{O}"><one:OEChildren>
              <one:OE objectID="{A}"><one:Image alt="a"><one:OCRData><one:OCRText><![CDATA[t]]></one:OCRText></one:OCRData><one:CallbackID callbackID="{X}" /></one:Image></one:OE>
              <one:OE objectID="{B}"><one:InkWord /><one:InsertedFile pathCache="c:\x" /><one:MediaFile /><one:FutureObject /></one:OE>
              <one:OE objectID="{C}"><one:T><![CDATA[<a href="https://example.com/">w</a> <a href="mailto:a@example.com">m</a> <a href='onenote:#Page&amp;section-id={1}'>p</a> <a href="onenote:https://d.docs.live.net/x">s</a> <a href="file:///C:/x.txt">f</a> <span dir=rtl style='font-weight:bold;background:yellow;color:red'>r</span>]]></one:T></one:OE>
            </one:OEChildren></one:Outline>
            """);

        Assert.Equal(["image", "image:alt", "image:ocr"], ContentKinds.Features(Oe(page, "{A}")));
        Assert.Equal(["file", "ink:InkWord", "media", "other:FutureObject"], ContentKinds.Features(Oe(page, "{B}")));
        Assert.Equal(
            ["dir:rtl", "fmt:bold", "fmt:color", "fmt:highlight", "link:file", "link:mail", "link:onenote-local", "link:onenote-web", "link:web"],
            ContentKinds.Features(Oe(page, "{C}")));
        Assert.True(ContentKinds.IsPlain(["style:p"]));
        Assert.False(ContentKinds.IsPlain(["image"]));
    }

    [Fact]
    public void PageObjects_ListsWhatSitsBesideTheOutlines()
    {
        var page = Page("""<one:PageSettings /><one:Title><one:OE><one:T><![CDATA[t]]></one:T></one:OE></one:Title><one:Outline /><one:Image /><one:Image /><one:InkDrawing />""");

        Assert.Equal(["page:Image", "page:InkDrawing", "page:PageSettings"], ContentKinds.PageObjects(page));
    }

    [Fact]
    public void Normalise_DropsOnlyIdsDatesCallbackIdsAndPathCache()
    {
        var page = Page("""
            <one:Outline objectID="{O}" lastModifiedTime="2026" author="a"><one:OEChildren>
              <one:OE objectID="{A}" creationTime="2026" lastModifiedTime="2026" alignment="right" selected="all"><one:T><![CDATA[x]]></one:T></one:OE>
              <one:OE objectID="{B}"><one:InsertedFile pathCache="c:\cache" pathSource="c:\x.pdf"><one:CallbackID callbackID="{X}" /></one:InsertedFile></one:OE>
            </one:OEChildren></one:Outline>
            """);

        var normal = ContentKinds.Normalise(page);
        var attributes = normal.DescendantsAndSelf().Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.LocalName).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["alignment", "author", "pathSource"], attributes);
        Assert.Equal("x", normal.Descendants(One + "T").Single().Value);
        Assert.NotNull(normal.Descendants(One + "CallbackID").SingleOrDefault()); // the element stays; only its ID goes
    }

    [Fact]
    public void Normalise_DropsAnUnlockedColumnWidth_KeepsALockedOne()
    {
        var page = Page("""<one:Outline objectID="{O}"><one:OEChildren><one:OE objectID="{A}"><one:Table><one:Columns><one:Column index="0" width="50" /><one:Column index="1" width="80" isLocked="true" /></one:Columns></one:Table></one:OE></one:OEChildren></one:Outline>""");

        var columns = ContentKinds.Normalise(page).Descendants(One + "Column").ToList();

        Assert.Null(columns[0].Attribute("width"));
        Assert.Equal("80", (string?)columns[1].Attribute("width"));
    }

    [Fact]
    public void ComparePages_IgnoresIds_AndNamesWhatDiffersWithoutText()
    {
        var a = Page("""<one:Outline objectID="{O}"><one:OEChildren><one:OE objectID="{A}"><one:T><![CDATA[secret one]]></one:T></one:OE><one:OE objectID="{B}" alignment="left"><one:T><![CDATA[two]]></one:T></one:OE></one:OEChildren></one:Outline>""");
        var sameButNewIds = Page("""<one:Outline objectID="{O2}"><one:OEChildren><one:OE objectID="{A2}"><one:T><![CDATA[secret one]]></one:T></one:OE><one:OE objectID="{B2}" alignment="left"><one:T><![CDATA[two]]></one:T></one:OE></one:OEChildren></one:Outline>""");
        var changed = Page("""<one:Outline objectID="{O2}"><one:OEChildren><one:OE objectID="{A2}"><one:T><![CDATA[secret 1]]></one:T></one:OE><one:OE objectID="{B2}"><one:T><![CDATA[two]]></one:T></one:OE></one:OEChildren></one:Outline>""");
        var shorter = Page("""<one:Outline objectID="{O2}"><one:OEChildren><one:OE objectID="{A2}"><one:T><![CDATA[secret one]]></one:T></one:OE></one:OEChildren></one:Outline>""");

        Assert.Empty(ContentKinds.ComparePages(a, sameButNewIds));
        var differences = ContentKinds.ComparePages(a, changed);
        Assert.Equal(["Page/Outline[0]/OEChildren[0]/OE[0]/T[0]: text", "Page/Outline[0]/OEChildren[0]/OE[1]: attributes alignment"], differences);
        Assert.DoesNotContain(differences, d => d.Contains("secret", StringComparison.Ordinal));
        Assert.Equal(["Page/Outline[0]/OEChildren[0]: children OEx2 vs OEx1"], ContentKinds.ComparePages(a, shorter));
    }

    [Fact]
    public void Diff_ExpectedChangesPass_AnUnexpectedOneIsCaught()
    {
        var before = new Dictionary<string, string> { ["{O}"] = "o1", ["{A}"] = "a1", ["{B}"] = "b1", ["{C}"] = "c1" };
        var after = new Dictionary<string, string> { ["{O}"] = "o2", ["{A}"] = "a2", ["{B}"] = "b1", ["{C}"] = "c2" };

        var diff = ContentKinds.Diff(before, after, mayChange: new HashSet<string> { "{O}", "{A}" });

        Assert.Equal(["{A}", "{C}", "{O}"], diff.Changed);
        Assert.Equal(["changed:{C}"], diff.Unexpected);
        Assert.Equal(ContentKinds.Changed, ContentKinds.Verdict(null, [], diff));

        var moving = ContentKinds.Diff(before, after, mayChange: new HashSet<string> { "{O}", "{A}" }, moving: new HashSet<string> { "{C}" });
        Assert.Empty(moving.Unexpected);
        Assert.Equal(ContentKinds.Pass, ContentKinds.Verdict(null, [], moving));
        Assert.Equal(ContentKinds.WrongWarning, ContentKinds.Verdict(null, ["readBackDiffers"], moving));
        Assert.Equal(ContentKinds.Fail, ContentKinds.Verdict("InvalidArgument", [], null));
        Assert.Equal(ContentKinds.Changed, ContentKinds.Verdict(null, [], moving, landed: false));
    }

    [Fact]
    public void Diff_AddsAndDeletes_CountAndKeptKeys()
    {
        var before = new Dictionary<string, string> { ["{O}"] = "o1", ["{A}"] = "a1", ["{B}"] = "b1" };
        var added = new Dictionary<string, string> { ["{O}"] = "o2", ["{A}"] = "a1", ["{B}"] = "b1", ["{N}"] = "n1", ["{M}"] = "m1" };
        var deleted = new Dictionary<string, string> { ["{O}"] = "o2", ["{B}"] = "b1" };

        Assert.Equal(["added:2 (expected 1)"], ContentKinds.Diff(before, added, new HashSet<string> { "{O}" }, added: 1).Unexpected);
        Assert.Empty(ContentKinds.Diff(before, added, new HashSet<string> { "{O}" }, added: 2).Unexpected);
        Assert.Empty(ContentKinds.Diff(before, deleted, new HashSet<string> { "{O}" }, mustGo: new HashSet<string> { "{A}" }).Unexpected);
        Assert.Equal(["removed:{A}"], ContentKinds.Diff(before, deleted, new HashSet<string> { "{O}" }).Unexpected);
        Assert.Equal(["kept:{B}"], ContentKinds.Diff(before, deleted, new HashSet<string> { "{O}" }, mustGo: new HashSet<string> { "{A}", "{B}" }).Unexpected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("MCP Test")]
    [InlineData("Work")]
    [InlineData("MCP Test Throwaway Cloud")]
    [InlineData(@"MCP Test Throwaway ..\x")]
    public void RequireThrowawayName_RefusesAnythingButAThrowawayName(string? name) =>
        Assert.Throws<InvalidOperationException>(() => ContentSurvivalProbes.RequireThrowawayName(name));

    [Fact]
    public void RequireThrowawayName_TakesTheContentNotebook() =>
        Assert.Equal("MCP Test Throwaway Content", ContentSurvivalProbes.RequireThrowawayName("MCP Test Throwaway Content"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData(@"..\x")]
    [InlineData("has space")]
    public void RequireSnapshotLabel_RefusesWhatIsNoFileName(string? label) =>
        Assert.Throws<InvalidOperationException>(() => ContentSurvivalProbes.RequireSnapshotLabel(label));

    [Fact]
    public void RequireSnapshotLabel_TakesAPlainLabel() =>
        Assert.Equal("haiku-t03-before", ContentSurvivalProbes.RequireSnapshotLabel("haiku-t03-before"));

    [Fact]
    public void PickTarget_PrefersAnOeWithMoreThanAStyle_ThenText()
    {
        var page = Page("""
            <one:Outline objectID="{O}"><one:OEChildren>
              <one:OE objectID="{A}"><one:T><![CDATA[]]></one:T></one:OE>
              <one:OE objectID="{B}"><one:T><![CDATA[plain]]></one:T></one:OE>
              <one:OE objectID="{C}"><one:List><one:Bullet bullet="2" /></one:List><one:T><![CDATA[b]]></one:T></one:OE>
            </one:OEChildren></one:Outline>
            <one:Outline objectID="{P}"><one:OEChildren>
              <one:OE objectID="{D}"><one:T><![CDATA[]]></one:T></one:OE>
              <one:OE objectID="{E}"><one:T><![CDATA[text]]></one:T></one:OE>
            </one:OEChildren></one:Outline>
            """);
        var outlines = page.Elements(One + "Outline").ToList();

        Assert.Equal("{C}", ProbeXml.ObjectId(ContentSurvivalProbes.PickTarget(outlines[0])));
        Assert.Equal("{E}", ProbeXml.ObjectId(ContentSurvivalProbes.PickTarget(outlines[1])));
        Assert.Equal(["list:bullet:2"], ContentSurvivalProbes.OutlineFeatures(outlines[0]));
    }

    [Fact]
    public void Moving_IsEveryKeyThatDiffersOrComesAndGoes()
    {
        var first = new Dictionary<string, string> { ["{A}"] = "a", ["{B}"] = "b", ["{C}"] = "c" };
        var second = new Dictionary<string, string> { ["{A}"] = "a", ["{B}"] = "b2", ["{D}"] = "d" };

        Assert.Equal(["{B}", "{C}", "{D}"], ContentKinds.Moving(first, second).Order(StringComparer.Ordinal));
    }
}
