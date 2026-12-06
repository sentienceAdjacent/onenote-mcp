using System.Diagnostics;
using System.Xml.Linq;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 2.9's security-review rules (Phill, 2026-11-12; AD-7, AD-16, AD-17 as amended by 5.2), the pure parts: the
/// DOCTYPE refusal and DTD-free parsing, the file-path scan and what counts as a new path, and path canonicalisation.
/// </summary>
public sealed class PageWriteSecurityTests : IDisposable
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private const string X = "{5E900000-0000-4000-8000-000000000001}{95}{B0}";
    private const string Y = "{5E900000-0000-4000-8000-000000000001}{97}{B0}";

    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    // --- Page-level items without an ID (AD-17; backlog 37) ---------------------------------------------------------------

    /// <summary>What a write without a read grant may hold directly under the root, by name: new content and definitions.</summary>
    private static readonly string[] AllowedChildren = ["TagDef", "QuickStyleDef", "Outline", "Image", "InkDrawing", "InsertedFile", "MediaFile"];

    private static readonly string[] RefusedChildren = ["XPSFile", "Meta", "MediaPlaylist", "MeetingInfo", "PageSettings", "Title", "FutureObject"];

    private static readonly string[] RefusedRootAttributes =
    [
        "dateTime", "selected", "isSubPage", "pageLevel", "isCollapsed", "isUnread", "isIndexed", "hasFutureContent", "stationeryName",
        "name", "lastModifiedTime", "isCurrentlyViewed", "isInRecycleBin", "style", "quickStyleIndex", "lang",
    ];

    [Fact]
    public void SendsPageLevelItem_EveryChildOfTheSchemasPage_IsAllowedOrRefusedByName()
    {
        var (children, _) = SchemaPage();

        Assert.Equal(children.Order(StringComparer.Ordinal), AllowedChildren.Concat(RefusedChildren).Order(StringComparer.Ordinal));
        Assert.All(AllowedChildren, name => Assert.False(PageWriteScan.SendsPageLevelItem(WithChild(name)), name));
        Assert.All(RefusedChildren, name => Assert.True(PageWriteScan.SendsPageLevelItem(WithChild(name)), name));
    }

    [Fact]
    public void SendsPageLevelItem_EveryAttributeOfTheSchemasPage_ButId_IsRefused()
    {
        var (_, attributes) = SchemaPage();

        Assert.Equal(attributes.Order(StringComparer.Ordinal), RefusedRootAttributes.Append("ID").Order(StringComparer.Ordinal));
        Assert.All(RefusedRootAttributes, name => Assert.True(PageWriteScan.SendsPageLevelItem($"<one:Page {Ns} ID=\"p\" {name}=\"1\" />"), name));
    }

    [Theory]
    [InlineData("<one:Page {0} ID=\"p\" />", false)] // an empty page: accepted as before (backlog 28, L3)
    [InlineData("<one:Page {0} xmlns:x=\"urn:x\" ID=\"p\" />", false)]
    [InlineData("<Page xmlns=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" ID=\"p\"><Title /></Page>", true)] // no prefix
    [InlineData("<one:Page {0} ID=\"p\"><!-- c --><one:Outline /><one:Title /></one:Page>", true)] // any position
    [InlineData("<one:Page {0} ID=\"p\"><one:title /></one:Page>", true)]
    [InlineData("<one:Page {0} ID=\"p\"><Outline /></one:Page>", true)] // no namespace: not OneNote's Outline
    [InlineData("<one:Page {0} ID=\"p\"><x:Outline xmlns:x=\"urn:x\" /></one:Page>", true)]
    [InlineData("<one:Page {0} ID=\"p\" xml:lang=\"en-US\" />", true)]
    [InlineData("<one:Page {0} xmlns:x=\"urn:x\" x:ID=\"p\" />", true)]
    [InlineData("<one:Page {0} ID=\"p\"><one:Outline><one:OEChildren><one:OE><one:Meta name=\"m\" content=\"c\" /></one:OE></one:OEChildren></one:Outline></one:Page>", false)] // inside new content
    [InlineData("<one:Section {0} name=\"s\"><one:Title /></one:Section>", false)] // not a one:Page: Validate refuses it
    [InlineData("<one:Page xmlns:one=\"http://schemas.microsoft.com/office/onenote/2010/onenote\"><one:Title /></one:Page>", false)] // likewise
    public void SendsPageLevelItem_LooksAtTheRootAndItsChildrenOnly(string format, bool sends) =>
        Assert.Equal(sends, PageWriteScan.SendsPageLevelItem(format.Replace("{0}", Ns, StringComparison.Ordinal)));

    private static string WithChild(string name) => $"<one:Page {Ns} ID=\"p\"><one:{name} /></one:Page>";

    /// <summary>The child elements and the attributes the vendored 2013 schema gives <c>one:Page</c>, attribute groups included.</summary>
    private static (IReadOnlyList<string> Children, IReadOnlyList<string> Attributes) SchemaPage()
    {
        XNamespace xsd = "http://www.w3.org/2001/XMLSchema";
        var schema = XDocument.Load(RepoPaths.Combine("src", "OneNoteMcp.Xml", "Schema", "OneNoteApplication_2013.xsd")).Root!;
        var page = schema.Elements(xsd + "complexType").Single(t => (string?)t.Attribute("name") == "Page");
        var groups = page.Elements(xsd + "attributeGroup").Select(g => (string?)g.Attribute("ref"))
            .Select(name => schema.Elements(xsd + "attributeGroup").Single(g => (string?)g.Attribute("name") == name));
        return (
            [.. page.Descendants(xsd + "element").Select(e => (string)e.Attribute("name")!)],
            [.. groups.Prepend(page).SelectMany(g => g.Elements(xsd + "attribute")).Select(a => (string)a.Attribute("name")!)]);
    }

    // --- DOCTYPE ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("<!DOCTYPE p><p/>")]
    [InlineData("\uFEFF<?xml version=\"1.0\"?>\n<!-- c -->\n<?pi x?>\n<!DOCTYPE p SYSTEM \"file:///c:/x\"><p/>")]
    [InlineData("  <!DOCTYPE p [<!ENTITY a \"aaaa\">]><p>&a;</p>")]
    public void HasDoctype_FindsADoctypeInTheProlog(string xml) => Assert.True(OneNoteXml.HasDoctype(xml));

    [Theory]
    [InlineData("<p/>")]
    [InlineData("<?xml version=\"1.0\"?><!-- <!DOCTYPE p> --><p/>")]
    [InlineData("<p><![CDATA[<!DOCTYPE p>]]></p>")]
    [InlineData("")]
    public void HasDoctype_IgnoresEverythingElse(string xml) => Assert.False(OneNoteXml.HasDoctype(xml));

    [Fact]
    public void SchemaProblems_ADoctype_IsTheOnlyProblem_AndIsNeverParsed()
    {
        var xml = $"<!DOCTYPE one:Page [<!ENTITY x SYSTEM \"file:///c:/windows/win.ini\">]><one:Page {Ns} ID=\"p\">&x;</one:Page>";

        var problem = Assert.Single(SchemaValidation.Problems(xml));

        Assert.True(problem.IsDoctype);
        Assert.True(PageWriteScan.ParseProblem(xml)!.IsDoctype);
    }

    [Fact]
    public void ElementHash_RefusesADoctype_InsteadOfExpandingIt()
    {
        var xml = $"<!DOCTYPE one:Page [<!ENTITY x \"expanded\">]><one:Page {Ns} ID=\"p\"><one:Title><one:OE><one:T>&x;</one:T></one:OE></one:Title></one:Page>";

        Assert.Throws<OneNoteXmlException>(() => ElementHash.Compute(xml));
    }

    [Fact]
    public void ParseProblem_BrokenXml_GivesItsPositionOnly()
    {
        var problem = PageWriteScan.ParseProblem($"<one:Page {Ns}><x>secret");

        Assert.NotNull(problem);
        Assert.False(problem.IsDoctype);
        Assert.Null(problem.Element);
        Assert.True(problem.Line > 0);
    }

    // --- The file-path scan (AD-7 as the 5.2 re-check words it) --------------------------------------------------------

    private static string Page(string body) => $"<one:Page {Ns} ID=\"p\">{body}</one:Page>";

    private static string File(string? objectId, string attribute, string value) =>
        $"<one:InsertedFile {(objectId is null ? string.Empty : $"objectID=\"{objectId}\" ")}{attribute}=\"{value}\" />";

    [Fact]
    public void FilePaths_FindsPathPathSourceAndTheFileElementsPathCache()
    {
        var xml = Page(
            File(X, "pathSource", @"C:\a.txt")
            + $"<one:InsertedFile objectID=\"{Y}\" pathCache=\"C:\\cache.bin\" />"
            + $"<one:Image objectID=\"{Y}\"><one:File path=\"C:\\b.png\" /></one:Image>"
            + "<one:Image pathCache=\"C:\\notgated.bin\"><one:Data>AA==</one:Data></one:Image>");

        var paths = PageWriteScan.FilePaths(xml);

        Assert.Equal(
            [new SentFilePath(@"C:\a.txt", X, "InsertedFile", "pathSource"), new SentFilePath(@"C:\cache.bin", Y, "InsertedFile", "pathCache"), new SentFilePath(@"C:\b.png", Y, "File", "path")],
            paths);
    }

    [Fact]
    public void NewFilePaths_OnlyAPathUnchangedOnTheSameExistingElement_IsExempt()
    {
        var read = Page(File(X, "pathSource", @"C:\a.txt"));

        Assert.Empty(PageWriteScan.NewFilePaths(Page(File(X, "pathSource", @"C:\a.txt")), read));
        Assert.Single(PageWriteScan.NewFilePaths(Page(File(null, "pathSource", @"C:\a.txt")), read)); // same value, no objectID
        Assert.Single(PageWriteScan.NewFilePaths(Page(File(Y, "pathSource", @"C:\a.txt")), read)); // same value, another element
        Assert.Single(PageWriteScan.NewFilePaths(Page(File(X, "pathSource", @"C:\b.txt")), read)); // same element, changed
        Assert.Single(PageWriteScan.NewFilePaths(Page(File(X, "pathCache", @"C:\a.txt")), read)); // same value, another attribute
        Assert.Single(PageWriteScan.NewFilePaths(Page(File(X, "pathSource", @"C:\a.txt")), null)); // no read grant: always new
    }

    /// <summary>An attachment as OneNote writes it (live sitting, 2026-11-12): no objectID of its own, held by an OE.</summary>
    private static string InOe(string? oeId, string fileElement, string attributes) =>
        Page($"<one:OE{(oeId is null ? string.Empty : $" objectID=\"{oeId}\"")}><one:{fileElement} {attributes} /></one:OE>");

    [Theory]
    [InlineData("InsertedFile")]
    [InlineData("MediaFile")]
    public void AFileElementWithoutObjectId_BelongsToTheOeHoldingIt(string element)
    {
        var read = InOe(X, element, "pathSource=\"C:\\a.txt\" pathCache=\"C:\\t\\{1}.bin\"");

        Assert.Equal(
            [new SentFilePath(@"C:\a.txt", X, element, "pathSource"), new SentFilePath(@"C:\t\{1}.bin", X, element, "pathCache")],
            PageWriteScan.FilePaths(read));
        Assert.Empty(PageWriteScan.NewFilePaths(read, read)); // sent unchanged on the same OE
        Assert.Single(PageWriteScan.NewFilePaths(InOe(Y, element, "pathSource=\"C:\\a.txt\""), read)); // another OE
        Assert.Single(PageWriteScan.NewFilePaths(InOe(null, element, "pathSource=\"C:\\a.txt\""), read)); // a new OE
        Assert.Single(PageWriteScan.NewFilePaths(InOe(X, element, "pathSource=\"C:\\b.txt\""), read)); // changed
    }

    [Fact]
    public void APathCacheTheServerIssued_IsNotNew_OnlyOnTheSameOeThatStillHoldsTheFile()
    {
        // OneNote names a new temp copy on every read (live sitting B3), so the read the write makes never matches.
        var read = InOe(X, "InsertedFile", "pathSource=\"C:\\a.txt\" pathCache=\"C:\\t\\{2}.bin\"");
        var sent = InOe(X, "InsertedFile", "pathSource=\"C:\\a.txt\" pathCache=\"C:\\t\\{1}.bin\"");
        bool Issued(SentFilePath p) => p is { Value: @"C:\t\{1}.bin", OwnerObjectId: X, Element: "InsertedFile", Attribute: "pathCache" };

        Assert.Single(PageWriteScan.NewFilePaths(sent, read)); // without the memory: new
        Assert.Empty(PageWriteScan.NewFilePaths(sent, read, Issued));

        int NewCaches(string? against) => PageWriteScan.NewFilePaths(sent, against, Issued).Count(p => p.Attribute == "pathCache");
        Assert.Equal(1, NewCaches(Page(string.Empty))); // the OE no longer holds a file
        Assert.Equal(1, NewCaches(InOe(X, "MediaFile", "pathCache=\"C:\\t\\{2}.bin\""))); // another kind of file
        Assert.Equal(1, NewCaches(null)); // no read grant: always new
        Assert.Single(PageWriteScan.NewFilePaths(InOe(X, "InsertedFile", "pathSource=\"C:\\t\\{1}.bin\""), read, p => true)); // only pathCache is remembered
    }

    /// <summary>Every parent the 2013 XSD gives <c>one:File</c> (xsd lines 337, 441, 805, 1034, 1096).</summary>
    public static TheoryData<string> FileParents => ["Image", "InkDrawing", "InkWord", "XPSFile", "HTMLBlock"];

    [Theory]
    [MemberData(nameof(FileParents))]
    public void AOneFilePath_IsGatedUnderEveryParent_AndBelongsToItsParentsObjectId(string parent)
    {
        string Under(string? objectId, string value) =>
            Page($"<one:{parent}{(objectId is null ? string.Empty : $" objectID=\"{objectId}\"")}><one:File path=\"{value}\" /></one:{parent}>");

        Assert.Equal([new SentFilePath(@"C:\p.bin", X, "File", "path")], PageWriteScan.FilePaths(Under(X, @"C:\p.bin")));
        Assert.Empty(PageWriteScan.NewFilePaths(Under(X, @"C:\p.bin"), Under(X, @"C:\p.bin"))); // unchanged on the same object
        Assert.Single(PageWriteScan.NewFilePaths(Under(X, @"C:\q.bin"), Under(X, @"C:\p.bin"))); // changed
        Assert.Single(PageWriteScan.NewFilePaths(Under(null, @"C:\p.bin"), Under(null, @"C:\p.bin"))); // parent without objectID: always new
        Assert.Single(PageWriteScan.NewFilePaths(Under(X, @"C:\p.bin"), null)); // no read grant: always new
    }

    // --- The HTML stopgap -----------------------------------------------------------------------------------------------

    [Theory]
    // file: URLs, and local or network paths in src/href
    [InlineData("<img src=\"file:///C:/a.png\">")]
    [InlineData("FILE://server/share/a.png")]
    [InlineData("<a href=\"C:\\x\\a.txt\">a</a>")]
    [InlineData("<a href=\"c:/x/a.txt\">a</a>")]
    [InlineData("<a href='\\\\server\\share'>s</a>")]
    [InlineData("<img src=//host/a.png>")]
    [InlineData("<img SRC = \"\\\\?\\C:\\a.png\">")]
    [InlineData("&#102;ile:///C:/a")]
    [InlineData("&lt;img src=&quot;C:\\a.png&quot;&gt;")]
    [InlineData("&amp;#102;ile:///C:/a")]
    // deny by default: a URL must be absolute http, https, mailto or onenote
    [InlineData("<a href=\"page.html\">p</a>")]
    [InlineData("<a href=\"#x\">p</a>")]
    [InlineData("<a href=\"/x/a.txt\">p</a>")]
    [InlineData("<a href=\"//host/a\">p</a>")]
    [InlineData("<a href=\"ftp://host/a\">p</a>")]
    [InlineData("<a href=\"\">p</a>")]
    [InlineData("<a href>p</a>")]
    [InlineData("<a/href=\"C:\\x\">p</a>")]
    [InlineData("<a href=C:&#92;x>p</a>")]
    [InlineData("<a href=\"C:\\x")] // never closed
    [InlineData("<a\nhref=\"C:\\x\">p</a>")]
    [InlineData("<a xlink:href=\"C:\\x\">p</a>")]
    // other URL-bearing attributes
    [InlineData("<table background=\"C:\\a.png\"><tr><td>x</td></tr></table>")]
    [InlineData("<button formaction=\"C:\\x\">b</button>")]
    [InlineData("<q cite=\"\\\\server\\a\">q</q>")]
    [InlineData("<a href=\"https://example.invalid/\" ping=\"\\\\server\\a\">p</a>")]
    [InlineData("<td data=\"C:\\a\">x</td>")]
    [InlineData("<td lowsrc=\"C:\\a\">x</td>")]
    [InlineData("<td dynsrc=\"C:\\a\">x</td>")]
    [InlineData("<td poster=\"C:\\a\">x</td>")]
    [InlineData("<td srcset=\"https://example.invalid/a 1x, C:\\b 2x\">x</td>")]
    [InlineData("<td action=\"C:\\a\">x</td>")]
    // normalisation: entities without semicolons, tabs, newlines and control characters
    [InlineData("<a href=\"jav&#x09;ascript:x\">p</a>")]
    [InlineData("<a href=\"&#102ile:///C:/a\">p</a>")]
    [InlineData("<a href=\"&#x66ile:///C:/a\">p</a>")]
    [InlineData("<a href=\"fi\tle:///C:/a\">p</a>")]
    [InlineData("<a href=\"fi\nle:///C:/a\">p</a>")]
    [InlineData("<a href=\"\u0001file:///C:/a\">p</a>")]
    [InlineData("<a href=\"&#104;ttps://example.invalid/\">p</a>")] // a value is checked at every decoding, not only the last
    [InlineData("<a href=\"https&colon;//example.invalid/\">p</a>")]
    // onenote: only within the page (#...), to a web notebook (http/https), or in the local forms backlog 47 allows (tested below)
    [InlineData("<a href=\"onenote:C:\\x\\s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:\\\\server\\share\\s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote://server/share/s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:..\\s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:file:///C:/x/s.one\">p</a>")]
    [InlineData("<a href=\"onenote:\">p</a>")]
    [InlineData("<a href=\"onenote:&#9;\\\\server\\s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;base-path=\\\\server\\s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;base-path=C:\\x\\s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;BASE-PATH=x.one\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/n.one#p&amp;base-path=C:\\x\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=C:\\s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=c:/s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=//server/s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=..%5Cs.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=%5C%5Cserver%5Cs.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=file:///C:/s.one\">p</a>")]
    [InlineData("<a href=\"onenote:#p&amp;x=1\">p</a>")] // an unknown parameter
    [InlineData("<a href=\"onenote:#p&amp;section-id=C:\\x\">p</a>")] // a known parameter without a GUID
    [InlineData("<a href=\"onenote:#p&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;base-path=x\">p</a>")]
    [InlineData("<a href=\"onenote:#p%26base-path%3DC:%5Cx\">p</a>")] // a parameter hidden in the title
    [InlineData("<a href=\"onenote:#p%2526base-path%253Dx\">p</a>")]
    [InlineData("<a href=\"onenote:#%2525252525252541\">p</a>")] // still changing after every decoding round
    [InlineData("<a href=\"onenote:#p\\x\">p</a>")]
    [InlineData("<a href=\"onenote:https://\\\\server\\s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https:///s.one#p\">p</a>")] // no host
    [InlineData("<a href=\"onenote:https://example.invalid/n.one%5C..%5Cx#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/n.one?base-path=x#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid:/n.one#p\">p</a>")] // an empty port
    [InlineData("<a href=\"onenote:https://user@example.invalid/n.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/a//b.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/a/../b.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/a/%2E%2E/b.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/C:/x.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://example.invalid/file:x.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:#..%2F..%2Fx.one\">p</a>")]
    [InlineData("<a href=\"onenote:#x%2F%2Fserver%2Fs.one\">p</a>")]
    [InlineData("<a href=\"onenote:#C:%2Fx.one\">p</a>")]
    [InlineData("<a href=\"onenote:#file:x.one\">p</a>")]
    // tags a parser could read differently: both the tokenizer and the plain scan count
    [InlineData("<a title=\"a>b\" href=\"C:\\x\">p</a>")] // a > inside quotes: only the tokenizer sees the href
    [InlineData("<!-- <a title=\" --> <a href=\"C:\\x\">p</a>")] // a comment ends before the quote closes
    [InlineData("<!--<a href=\"C:\\x\">-->")] // inert to an HTML5 parser, not necessarily to OneNote's: only the plain scan sees it
    [InlineData("<a title='x\"' href=\"C:\\x\">p</a>")]
    [InlineData("<a href=\"https://example.invalid/\" href=\"C:\\x\">p</a>")]
    [InlineData("<svg:image href=\"https://example.invalid/a.png\"/>")]
    // resource-loading tags, whatever their URL
    [InlineData("<img src=\"https://example.invalid/a.png\">")]
    [InlineData("<object data=\"https://example.invalid/a\"></object>")]
    [InlineData("<embed src=\"https://example.invalid/a\">")]
    [InlineData("<link rel=stylesheet href=\"https://example.invalid/a.css\">")]
    [InlineData("<iframe src=\"https://example.invalid/\"></iframe>")]
    [InlineData("<IFRAME>")]
    [InlineData("<style>p{}</style>")]
    [InlineData("<svg><image href=\"https://example.invalid/a.png\"/></svg>")]
    [InlineData("<video poster=\"https://example.invalid/a.png\"></video>")]
    [InlineData("<audio src=\"https://example.invalid/a.mp3\"></audio>")]
    [InlineData("<script>x</script>")]
    [InlineData("<base href=\"https://example.invalid/\">")]
    [InlineData("<meta http-equiv=refresh>")]
    [InlineData("<form action=\"https://example.invalid/\"></form>")]
    // CSS in style attributes
    [InlineData("<span style=\"background:url(C:\\a.png)\">x</span>")]
    [InlineData("<span style=\"background:url('//host/a.png')\">x</span>")]
    [InlineData("<span style=\"background:url(https://example.invalid/a.png)\">x</span>")] // url() fetches, whatever the URL
    [InlineData("<span style=\"background:u\\72l(x)\">x</span>")]
    [InlineData("<span style=\"background-image:image-set('a.png' 1x)\">x</span>")]
    [InlineData("<span style=\"behavior:expression(x)\">x</span>")]
    [InlineData("<span style=\"@import 'a.css'\">x</span>")]
    [InlineData("<span style=\"background:url&#40;C:\\a.png)\">x</span>")]
    // the bypass review of e0ba25b: tags and attributes are an allowlist (Phill, 2026-11-12)
    [InlineData("<textarea><!--</textarea><table title=\">\" background=\"//evil/s/x.png\">-->")]
    [InlineData("<xmp><!--</xmp><a title=\">\" href=\"\\\\evil\\s\\x\">x</a>-->")]
    [InlineData("<div style=\"background:url&lpar;//evil/s/x.png)\">x</div>")]
    [InlineData("<span style=\"background-image&colon;url&lpar;&quot;//evil/s/x.png&quot;&rpar;\">x</span>")]
    [InlineData("<span style=\"background:url&#0000000040;//evil/s/x.png)\">x</span>")]
    [InlineData("<span style=\"background:url&#x0000000028;//evil/s/x.png)\">x</span>")]
    [InlineData("<table title=`x`/background=\\\\evil\\s\\x.png>")]
    [InlineData("<span lang=`x`/style=background:url(//evil/s/x.png)>x</span>")]
    [InlineData("<?import namespace=\"t\" implementation=\"\\\\evil\\s\\x.htc\">")]
    [InlineData("<!--[if IE]><a title=\">\" href=\"\\\\evil\\s\\x\">x</a><![endif]-->")]
    [InlineData("<!-- x -- ><span>x</span><!-- -->")]
    [InlineData("<b>x</b><!---->")]
    [InlineData("<a href=\"https://example.invalid/\" onmouseover=\"x\">a</a>")]
    [InlineData("<span title=\"x\">x</span>")]
    [InlineData("<span content=\"\\\\evil\">x</span>")]
    [InlineData("<div>x</div>")]
    [InlineData("<span href=\"https://example.invalid/\">x</span>")] // href only on a
    [InlineData("<font face=\"Calibri\" src=\"https://example.invalid/\">x</font>")]
    [InlineData("<a href=\"https://example.invalid/&lpar;\">a</a>")] // an entity .NET doesn't know, left in a value
    [InlineData("<span lang=\"en&NewLine;\">x</span>")]
    [InlineData("&amp;amp;amp;amp;amp;amp;amp;lt;b&gt;")] // still changing after five rounds of decoding
    [InlineData("&LT;img src=\"https://example.invalid/a.png\"&GT;")] // HTML5's uppercase names, which .NET doesn't decode
    [InlineData("&LT;img src=\"https://example.invalid/a.png\"&GT")]
    [InlineData("&lt;img src=x&GT;")]
    [InlineData("&lt;div&gt; &AMP;lt;img&AMP;gt;")]
    [InlineData("a &lpar;b&rpar; c")] // any entity left undecoded after the last stage, in text too
    // the bypass review of 36fd882: code-level gaps
    [InlineData("<a href=\"mailto:x@example.invalid?attach=C:/Users/me/.ssh/id_rsa\">m</a>")]
    [InlineData("<a href=\"mailto:x@example.invalid?subject=hi&amp;attachment=/etc/passwd\">m</a>")]
    [InlineData("<a href=\"mailto:x@example.invalid?Attach=%5C%5Cevil%5Cs%5Cx\">m</a>")]
    [InlineData("<a href=\"mailto:x@example.invalid?subject=a&amp;&amp;attach=x\">m</a>")]
    [InlineData("<a href=\"mailto:x@example.invalid%3Fattach=C:/x\">m</a>")] // a query only after percent-decoding
    [InlineData("<a href=\"mailto:x@example.invalid?subject=a%26attach%3DC:/x\">m</a>")]
    [InlineData("<a href=\"mailto:x@example.invalid%253Fattach%253DC:/x\">m</a>")]
    [InlineData("<a href=\"http://\\\\evil\\s\\x\">h</a>")]
    [InlineData("<a href=\"https://example.invalid/a%5Cb\">h</a>")]
    [InlineData("<\u0131mg src=\\\\evil\\x.png>")] // dotless i: IMG to a parser that upper-cases with Unicode rules
    [InlineData("<\u017Ftyle>")] // long s: STYLE
    [InlineData("</\u0131mg>")]
    [InlineData("</img src=\"\\\\evil\\x.png\">")]
    [InlineData("</br style=\"x\" src=\"\\\\evil\\x.png\">")]
    [InlineData("</ img src=\"\\\\evil\\x.png\">")]
    [InlineData("<b>x</b src=\"\\\\evil\\x.png\">")]
    [InlineData("<b>x</textarea>")]
    [InlineData("&ltimg src=\"https://example.invalid/a.png\"&gt")] // in text HTML5 decodes &lt before a letter too
    [InlineData("&LTiframe&GT")]
    // onenote: web-notebook links only to OneDrive and SharePoint (Phill, 2026-11-12)
    [InlineData("<a href=\"onenote:https://example.invalid/n.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://sharepoint.com/n.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://contoso.sharepoint.com.example.invalid/n.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://evilsharepoint.com/n.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:https://x.docs.live.net/n.one#p\">p</a>")]
    public void HasRefusedHtml_RefusesLocalReferencesResourceTagsAndAnyUrlNotAbsoluteWebMailOrOneNote(string text) =>
        Assert.True(PageWriteScan.HasRefusedHtml(text));

    [Theory]
    [InlineData("<a href=\"https://example.invalid/a\">web</a>")]
    [InlineData("<a href=\"HTTP://example.invalid/a\">web</a>")]
    [InlineData("<a href=\" https://example.invalid/a \">web</a>")]
    [InlineData("<a href=https://example.invalid/?a=1&amp;b=2>web</a>")]
    [InlineData("<a href=\"mailto:someone@example.invalid\">mail</a>")]
    [InlineData("<a href=\"onenote:#page\">p</a>")]
    [InlineData("<a href=\"onenote:https://d.docs.live.net/n.one#p\">p</a>")]
    [InlineData("<a href=\"ONENOTE:HTTPS://D.DOCS.LIVE.NET/n.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:#Page&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end\">p</a>")]
    [InlineData("<a href=\"onenote:#My%20Page&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;object-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;end\">p</a>")]
    [InlineData("<a href=\"onenote:https://contoso.sharepoint.com/Docs/My%20Notebook/S.one#P&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end\">p</a>")]
    [InlineData("<a href=\"onenote:https://d.docs.live.net/Docs/My%20Notebook/S.one\">p</a>")] // a section, no page
    [InlineData("<a href=\"onenote:https://contoso-my.sharepoint.com:8443/Docs/S.one#Q1/Q2%20plan...\">p</a>")]
    [InlineData("my profile: settings")]
    [InlineData("the share is \\\\server\\share")]
    [InlineData("C:\\temp is a folder")]
    [InlineData("data-src=\"x\" srcset")]
    [InlineData("x < y and y > z")]
    [InlineData("a<b>bold</b><i>i</i><u>u</u><br><br/>")]
    [InlineData("<span lang=en-US>x</span>")]
    [InlineData("<span style='font-family:Calibri;font-size:11.0pt;color:#595959'>x</span>")]
    [InlineData("<span style=\"color:rgb(1, 2, 3);background:rgba(0,0,0,0.5)\">x</span>")]
    [InlineData("<span style=\"font-weight:bold;text-decoration:underline\">x</span>")]
    [InlineData("see url(x) in the CSS docs")]
    [InlineData("an image of a cat")]
    [InlineData("<font face=\"Calibri\" size=3 color=\"#ff0000\">x</font>")]
    [InlineData("<p dir=rtl lang=he>x</p>")]
    [InlineData("<a href=\"https://example.invalid/\" style=\"color:#0563C1\">a</a>")]
    [InlineData("<span style=\"mso-highlight:yellow\">x</span>")]
    [InlineData("<B>x</B><SPAN LANG=en-US>y</SPAN><Br>")]
    [InlineData("<em>a</em><strong>b</strong><s>c</s><strike>d</strike><sup>1</sup><sub>2</sub><del>e</del><ins>f</ins><cite>g</cite><code>h</code><small>i</small>")]
    [InlineData("`code` in backticks, as in markdown")]
    [InlineData("&copy; 2026 &amp; more")]
    [InlineData("x&nbsp;y &eacute; &LT;b&GT;bold&LT;/b&GT;")]
    [InlineData("R&D notes, AT&T and Q&A")]
    [InlineData("<a href=\"mailto:someone@example.invalid?subject=Hi%20there&amp;body=See%20you&amp;cc=a@example.invalid&amp;bcc=b@example.invalid\">m</a>")]
    [InlineData("<B>x</B ><span>y</span><br></br>")]
    [InlineData("café &lt; naïve, x < été")]
    public void HasRefusedHtml_AllowsOrdinaryTextFormattingAndWebMailOrOneNoteLinks(string text) =>
        Assert.False(PageWriteScan.HasRefusedHtml(text));

    [Theory]
    [InlineData("<a href=\"onenote:///C:\\x\\s.one#p\">p</a>")] // was refused before backlog 47: a local notebook
    [InlineData("<a href=\"onenote:///C:/Users/me/Notebook/Section.one#Page&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end\">p</a>")] // a page in a local notebook, as the spike read it
    [InlineData("<a href=\"onenote:///C:\\Users\\me\\Notebook%20A\\Fixtures.one#Fixture%20Image&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end\">p</a>")] // as GetHyperlinkToObject writes it
    [InlineData("<a href=\"onenote:///C:\\Users\\me\\Notebook\\S.one#section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;end\">s</a>")] // a section link
    [InlineData("<a href=\"onenote:///C:\\Users\\me\\Notebook\\S.one#P&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;object-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;22\">o</a>")] // a paragraph link
    [InlineData("<a href=\"onenote:///C:/Users/me/Notebook/\">n</a>")] // a notebook folder
    [InlineData("<a href=\"ONENOTE:///c:/n/S.one#P&page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}\">p</a>")] // separators as sent, not entity-encoded
    [InlineData("<a href=\"onenote:Section.one#Page&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;end&amp;base-path=C:/Users/me/Notebook\">p</a>")] // the relative form OneNote's section Copy writes
    [InlineData("<a href=\"onenote:My%20Section.one#My%20Page&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}&amp;base-path=C:/Users/me/My%20Notebook\">p</a>")]
    [InlineData("<a href=\"onenote:Group/S.one#P&amp;base-path=C:\\n\">p</a>")] // a section in a section group
    [InlineData("<a href=\"onenote:///\\\\host\\share\\Notebook\\S.one#P&amp;section-id={0f6e7c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b}&amp;end\">p</a>")] // a network share (Q1)
    [InlineData("<a href=\"onenote:S.one#P&amp;base-path=\\\\host.example.invalid\\share\\Notebook\">p</a>")]
    [InlineData("<a href=\"file:///C:/x/a.docx\">a</a>")]
    [InlineData("<a href=\"FILE:///c:/My%20Docs/a%20b.docx\">a</a>")]
    [InlineData("<a href=\"file:///C:/x/R%26D.docx\">a</a>")] // an encoded & is part of the name
    [InlineData("<a href=\"file://host/share/a.docx\">a</a>")] // a network share (Q1)
    [InlineData("<a href=\"file:///D:/folder/\">f</a>")] // a folder
    [InlineData("<b>see</b> <a href=\"file:///C:/x/a.docx\" style=\"color:#0563C1\">a</a> and <a href=\"file:///C:/x/b.docx\">b</a>")]
    public void HasRefusedHtml_AllowsFileLinksAndOneNoteLinksToLocalOrNetworkNotebooks(string text) =>
        Assert.False(PageWriteScan.HasRefusedHtml(text));

    // --- Equations (backlog 48; Phill, Inbox, 2026-12-02) --------------------------------------------------------------

    /// <summary>An equation exactly as OneNote returned it in a one:T (live read, 2026-12-02).</summary>
    private const string Equation = "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\" display=\"block\"><mn>1</mn><mo>+</mo><mn>1</mn><mo>=</mo><mn>2</mn></math><![endif]-->";

    /// <summary>The quadratic formula exactly as OneNote returned it (live check, 2026-12-02).</summary>
    private const string Quadratic = "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\" display=\"block\"><mi>x</mi><mo>=</mo><mfrac><mrow><mo>−</mo><mi>b</mi><mo>±</mo><msqrt><msup><mi>b</mi><mn>2</mn></msup><mo>−</mo><mn>4</mn><mi>a</mi><mi>c</mi></msqrt></mrow><mrow><mn>2</mn><mi>a</mi></mrow></mfrac></math><![endif]-->";

    private const string Open = "<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\">";
    private const string Close = "</math><![endif]-->";

    [Theory]
    [InlineData(Equation)]
    [InlineData(Quadratic)]
    [InlineData("x " + Equation + " and <span style='font-family:\"Cambria Math\"'>y</span>")]
    [InlineData(Equation + "<br>" + Equation)]
    [InlineData(Open + "<mi>x</mi><mo>&lt;</mo><mi>y</mi>" + Close)] // escaped < decodes to a bare < at the second stage
    [InlineData(Open + "<mfrac><mrow><mi>a</mi></mrow><msup><mi>b</mi><mn>2</mn></msup></mfrac><mo>&#x2062;</mo><msqrt><mi>c</mi></msqrt>" + Close)]
    [InlineData(Open + "<mi mathvariant=\"normal\">sin</mi><mo stretchy=\"false\" fence=\"true\" form=\"prefix\">(</mo><mi>x</mi><mo stretchy=\"false\">)</mo>" + Close)]
    [InlineData(Open + "<mtable columnalign=\"left\" rowspacing=\"0.5ex\" columnspacing=\"1em\"><mtr><mtd><mi>x</mi></mtd></mtr></mtable><mstyle mathcolor=\"#FF0000\"><mi>y</mi></mstyle>" + Close)]
    [InlineData(Open + "<mover accent=\"true\"><mi>v</mi><mo>&#x2192;</mo></mover><mfrac linethickness=\"0\"><mi>n</mi><mi>k</mi></mfrac><mo lspace=\"0.2em\" rspace=\"0.2em\">+</mo>" + Close)]
    [InlineData("<!--[if mathML]> \r\n\t<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi>x</mi></math >\r\n <![endif]-->")] // ASCII whitespace around the math element
    [InlineData("<!--[if mathML]>\n<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi>x</mi></math\t>\n<![endif]-->")]
    [InlineData(Open + "<mi>f</mi><mo>&ApplyFunction;</mo><mi>x</mi><mo>&InvisibleTimes;</mo><mi>y</mi><mo>&InvisibleComma;</mo><mn>1</mn><mo>&InvisiblePlus;</mo><mfrac><mn>1</mn><mn>2</mn></mfrac>" + Close)] // MathML's invisible operators by name
    [InlineData(Open + "<mi>a</mi><mo>&it;</mo><mi>b</mi><mo>&af;</mo><mi>c</mi><mo>&ic;</mo>" + Close)]
    public void HasRefusedHtml_AllowsOneNotesEquationForm_WithMathMlPresentationMarkup(string text) =>
        Assert.False(PageWriteScan.HasRefusedHtml(text));

    [Theory]
    // other comments stay refused
    [InlineData("<!-- x -->")]
    [InlineData("<!--[if IE]><b>x</b><![endif]-->")]
    [InlineData("<!--[if MATHML]><math><mi>x</mi></math><![endif]-->")] // not OneNote's exact form
    [InlineData("<!--[if mathML]><math><mi>x</mi></math><![endif]--><!-- x -->")]
    [InlineData("<!DOCTYPE html>" + Equation)]
    [InlineData("<!--[if mathML]><math><mi>x</mi></math><![endif]")] // never closed
    [InlineData("<!--[if mathML]><mi>x</mi><![endif]-->")] // no math root
    [InlineData("<!--[if mathML]><math><mi>x</mi></math><b>y</b><![endif]-->")] // something after the math element
    // URLs and resource-loading markup inside
    [InlineData(Open + "<mi href=\"https://example.invalid/\">x</mi>" + Close)]
    [InlineData(Open + "<mi xlink:href=\"https://example.invalid/\">x</mi>" + Close)]
    [InlineData("<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><mi>x</mi>" + Close)]
    [InlineData("<!--[if mathML]><math xmlns=\"http://www.w3.org/1999/xhtml\"><mi>x</mi>" + Close)]
    [InlineData(Open + "<maction actiontype=\"statusline\"><mi>x</mi><mtext>https://example.invalid/</mtext></maction>" + Close)]
    [InlineData(Open + "<semantics><mi>x</mi><annotation-xml encoding=\"text/html\"><img src=\"https://example.invalid/a.png\"></annotation-xml></semantics>" + Close)]
    [InlineData(Open + "<semantics><mi>x</mi><annotation-xml encoding=\"MathML-Presentation\"><mi>y</mi></annotation-xml></semantics>" + Close)]
    [InlineData(Open + "<mglyph src=\"https://example.invalid/a.png\" />" + Close)]
    [InlineData(Open + "<img src=\"file:///C:/x.png\">" + Close)]
    [InlineData(Open + "<mi>x</mi><script>x</script>" + Close)]
    [InlineData(Open + "<MI>x</MI>" + Close)] // MathML names are lowercase
    [InlineData(Open + "<mi style=\"background:url(//evil/s/x.png)\">x</mi>" + Close)]
    [InlineData(Open + "<mi class=\"x\" id=\"y\">x</mi>" + Close)]
    [InlineData(Open + "<mstyle mathbackground=\"url(//evil/s/x.png)\"><mi>x</mi></mstyle>" + Close)]
    [InlineData(Open + "<mstyle mathcolor=\"javascript:x\"><mi>x</mi></mstyle>" + Close)]
    [InlineData(Open + "<mstyle mathcolor=\"re&#100;&#58;x\"><mi>x</mi></mstyle>" + Close)] // a colon only after decoding
    [InlineData(Open + "<mstyle mathcolor=\"red\u202E\"><mi>x</mi></mstyle>" + Close)] // a hidden character in a value
    [InlineData(Open + "<mi>file:///C:/x</mi>" + Close)]
    [InlineData(Open + "<mi>x</mi></mi src=\"https://example.invalid/a.png\">" + Close)] // an end tag with attributes
    [InlineData(Open + "<\u0131mg src=https://example.invalid/a.png>" + Close)] // dotless i
    // comments, CDATA and declarations inside, and an early end
    [InlineData(Open + "<mi>x</mi><!-- y -->" + Close)]
    [InlineData(Open + "<mi>x</mi><![CDATA[<img src=x>]]>" + Close)]
    [InlineData(Open + "<mi>x</mi>--><img src=\"https://example.invalid/a.png\"><!--" + Close)]
    [InlineData(Open + "<mi>x</mi>--!><img src=\"https://example.invalid/a.png\"><!--" + Close)]
    [InlineData(Open + "<mi>x</mi><?pi x?>" + Close)]
    // markup that appears only after entity decoding
    [InlineData(Open + "<mi>&lt;img src=\"https://example.invalid/a.png\"&gt;</mi>" + Close)]
    [InlineData(Open + "<mi>&amp;lt;img src=x&amp;gt;</mi>" + Close)]
    [InlineData(Open + "<mi>&lt;!-- x --&gt;</mi>" + Close)]
    [InlineData("&lt;!--[if mathML]&gt;&lt;math&gt;&lt;mi href=x&gt;y&lt;/mi&gt;&lt;/math&gt;&lt;![endif]--&gt;")]
    [InlineData(Open + "<mi>x</mi>&lt;![endif]--&gt;&lt;img src=x&gt;" + Close)] // decodes to an early end of the comment
    // an equation where a tokenizer sees no comment: inside a tag, where its text would be CSS
    [InlineData("<span style=\"" + Open + "<mi>a;background:url(//evil/s/x.png)</mi>" + Close + "\">x</span>")]
    [InlineData("<span style=\"color:red\" " + Equation + ">x</span>")]
    // something outside the equation is still checked
    [InlineData(Equation + "<img src=\"https://example.invalid/a.png\">")]
    // a tag, declaration or file: that straddles an equation (review of backlog 48)
    [InlineData("<" + Open + "<mi>1</mi>" + Close + "img src=x onerror=alert(1)>")]
    [InlineData("<" + Open + "<mi>1</mi>" + Close + "!-- plain -->")]
    [InlineData("<" + Open + "<mi>1</mi>" + Close + "!DOCTYPE x>")]
    [InlineData("<" + Open + "<mi>1</mi>" + Close + "/b foo=bar>")]
    [InlineData("fi" + Open + "<mi>1</mi>" + Close + "le:///C:/x")]
    // whitespace OneNote may write is tolerated only where it is ASCII, and MathML names only inside an equation
    [InlineData("<!--[if mathML]>\u00A0<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi>x</mi>" + Close)]
    [InlineData(Open + "<mi>x</mi></math\u00A0><![endif]-->")]
    [InlineData("a &InvisibleTimes; b")]
    [InlineData(Open + "<mi>x</mi><mo>&NegativeThinSpace;</mo>" + Close)]
    [InlineData(Open + "<mi>x</mi><mo>&amp;it;</mo>" + Close)] // decodes to a name only at the second stage
    public void HasRefusedHtml_RefusesOtherCommentsAndHostileMathMl(string text) =>
        Assert.True(PageWriteScan.HasRefusedHtml(text));

    [Theory]
    [InlineData("x<!--[if mathML]>", "", true)] // never closed: once took 26 s with 4,000 spaces (review of backlog 48)
    [InlineData("x&lt;!--[if mathML]&gt;", "", true)] // the same at the second decoding stage
    [InlineData("<!--[if mathML]>", "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi>x</mi></math><![endif]-->", false)]
    public void HasRefusedHtml_ManySpacesAfterTheEquationMarker_AreScannedInWellUnderASecond(string before, string after, bool refused)
    {
        var text = before + new string(' ', 20_000) + after;
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = PageWriteScan.HasRefusedHtml(text);

        clock.Stop();
        Assert.Equal(refused, result);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
    }

    [Theory]
    [InlineData("<a href=\"fil&#101;:///C:/a.docx\">a</a>")] // an entity in the scheme
    [InlineData("<a href=\"file%3A///C:/a.docx\">a</a>")]
    [InlineData("<a href=\"file:///C:/x/../a.docx\">a</a>")]
    [InlineData("<a href=\"file:///C:/x/%2E%2E/a.docx\">a</a>")]
    [InlineData("<a href=\"file:///C:/x%2Fa.docx\">a</a>")] // an encoded separator
    [InlineData("<a href=\"file:///C:/x%5Ca.docx\">a</a>")]
    [InlineData("<a href=\"file:///C:\\x\\a.docx\">a</a>")] // a backslash
    [InlineData("<a href=\"file:///C:/a.docx?x=1\">a</a>")]
    [InlineData("<a href=\"file:///C:/a.docx#x\">a</a>")]
    [InlineData("<a href=\"file:///C:/a%3Fb.docx\">a</a>")]
    [InlineData("<a href=\"file:///C:/a.docx:stream\">a</a>")]
    [InlineData("<a href=\"file:///C:/a%250Ab.docx\">a</a>")] // still changing after one round
    [InlineData("<a href=\"file:///C:/a%0Ab.docx\">a</a>")] // a control character, encoded
    [InlineData("<a href=\"file:///C:/a&amp;b.docx\">a</a>")] // an entity in a file link
    [InlineData("<a href=\"file:///C:/a&#46;docx\">a</a>")]
    [InlineData("<a href=\" file:///C:/a.docx\">a</a>")] // a space before
    [InlineData("<a href=\"file:///C:/a.docx \">a</a>")]
    [InlineData("<a href=\"file:///C:/a\t.docx\">a</a>")]
    [InlineData("<a href=\"file://host@evil/s/a\">a</a>")]
    [InlineData("<a href=\"file://host:445/s/a\">a</a>")]
    [InlineData("<a href=\"file:////host/share/a\">a</a>")]
    [InlineData("<a href=\"file://localhost/C:/a\">a</a>")]
    [InlineData("<a href=\"file://?/C:/a\">a</a>")]
    [InlineData("<a href=\"file://./pipe/x\">a</a>")]
    [InlineData("<a href=\"file://host\">a</a>")] // no share
    [InlineData("<a href=\"file:C:/a.docx\">a</a>")]
    [InlineData("<a href=\"file:///a.docx\">a</a>")] // no drive
    [InlineData("<a lang=\"file:///C:/a\" href=\"file:///C:/b\">a</a>")] // file: outside the href
    [InlineData("see file:///C:/a <a href=\"file:///C:/b\">b</a>")] // file: in the text
    [InlineData("&lt;a href=\"file:///C:/a\"&gt;a&lt;/a&gt;")] // a link only after decoding
    [InlineData("<span href=\"file:///C:/a\">a</span>")]
    [InlineData("<font face=\"file:///C:/a\">a</font>")]
    [InlineData("<a href=\"onenote:///C:/x/../s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/x/%2E%2E/s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/x%2Fs.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:///\\\\?\\C:\\s.one#p\">p</a>")] // a device path
    [InlineData("<a href=\"onenote:///\\\\.\\pipe\\s.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:///\\\\host@SSL\\s\\x.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:///\\\\host\\\">p</a>")] // no share
    [InlineData("<a href=\"onenote:///C:/s.one?x=1#p\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/s&amp;x.one#p\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/s%23x.one\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/a%250A.one\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/a%0A.one\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/s.one#p&amp;base-path=\\\\evil\\s\">p</a>")] // base-path only in the relative form
    [InlineData("<a href=\"onenote:///C:/s.one#p&amp;x=1\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/s.one#p%26base-path%3D%5C%5Cevil\">p</a>")] // a parameter hidden in the title
    [InlineData("<a href=\"onenote:///C:/s.one#C:%2Fx.one\">p</a>")]
    [InlineData("<a href=\"onenote:Section.one#p&amp;base-path=C:/a&amp;base-path=\\\\evil\\s\">p</a>")] // two base-paths
    [InlineData("<a href=\"onenote:Section.one#p&amp;base-path=https://evil.example.invalid/x\">p</a>")]
    [InlineData("<a href=\"onenote:Section.one#p&amp;base-path=C:/a/../b\">p</a>")]
    [InlineData("<a href=\"onenote:Section.one#p&amp;base-path=a/b\">p</a>")] // a relative base-path
    [InlineData("<a href=\"onenote:../Section.one#p&amp;base-path=C:/a\">p</a>")]
    [InlineData("<a href=\"onenote:C:/Section.one#p&amp;base-path=C:/a\">p</a>")]
    [InlineData("<a href=\"onenote:/Section.one#p&amp;base-path=C:/a\">p</a>")]
    [InlineData("<a href=\"onenote:Section.one#p&amp;BASE-PATH=C:/a\">p</a>")]
    [InlineData("<a href=\"onenote:Section.one#p&amp;base-path=C:/a%2Fb\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/s.one\t#p\">p</a>")]
    [InlineData("<a href=\"onenote:///\u212A:/x/S.one#p\">p</a>")] // the Kelvin sign is no drive letter
    [InlineData("<a href=\"file:///\u212A:/x/a.docx\">a</a>")]
    [InlineData("<a href=\"file://h\u212Ast/share/a.docx\">a</a>")] // nor part of a host name
    [InlineData("<a href=\"onenote:S.one#p&amp;base-path=\u212A:/n\">p</a>")]
    [InlineData("<a href=\"onenote:///C:/x/gnp.%E2%80%AEeno.one#p\">p</a>")] // a text-direction character, in any link target
    [InlineData("<a href=\"onenote:///C:/x/a%E2%80%8B.one#p\">p</a>")] // a zero-width space
    [InlineData("<a href=\"file:///C:/x/a%E2%80%A8b.docx\">a</a>")] // a line separator
    [InlineData("<a href=\"onenote:S%E2%80%AE.one#p&amp;base-path=C:/n\">p</a>")]
    public void HasRefusedHtml_RefusesFileAndLocalOneNoteLinksInAnyOtherForm(string text) =>
        Assert.True(PageWriteScan.HasRefusedHtml(text));

    private static string TextPage(params string[] texts) =>
        Page("<one:Outline><one:OEChildren>" + string.Concat(texts.Select(t => $"<one:OE><one:T><![CDATA[{t}]]></one:T></one:OE>")) + "</one:OEChildren></one:Outline>");

    [Theory]
    [InlineData("<a href=\"onenote:///C:/Users/someone/AppData/Local/OneNoteMcp-Test/MCP%20Test/Seed.one#onenote-mcp-sentinel-03027f7e3e354d18a77cce462f1e9892&amp;section-id={11111111-2222-3333-4444-555555555555}&amp;page-id={11111111-2222-3333-4444-555555555555}&amp;end\">link</a>")]
    [InlineData("<a href=\"onenote:Originals.one#section-id={11111111-2222-3333-4444-555555555555}&amp;end&amp;base-path=C:\\Users\\someone\\AppData\\Local\\OneNoteMcp-Test\\MCP%20Test%20Throwaway%20Content\">link</a>")]
    [InlineData("<a href=\"onenote:Originals.one#Text%20and%20Styles&amp;section-id={11111111-2222-3333-4444-555555555555}&amp;page-id={11111111-2222-3333-4444-555555555555}&amp;end&amp;base-path=C:\\Users\\someone\\AppData\\Local\\OneNoteMcp-Test\\MCP%20Test%20Throwaway%20Content\">link</a>")]
    [InlineData("<a href=\"file:///C:/Users/someone/Downloads/Example%20file%20(draft)%20v2.doc\">link</a>")]
    [InlineData("<a href=\"http://example.com/a/b\">w</a>")]
    public void HasRefusedHtml_AllowsTheLinksOneNoteWroteOnALivePage(string text) =>
        Assert.False(PageWriteScan.HasRefusedHtml(text)); // live read, 2026-12-02 (user name and GUIDs redacted)

    [Theory]
    [InlineData("<a href=\"file:///C:/My%20Docs/a.docx\">a</a>", LinkTargetKind.File, @"C:\My Docs\a.docx")]
    [InlineData("<a href=\"file://host/share/a.docx\">a</a>", LinkTargetKind.File, @"\\host\share\a.docx")]
    [InlineData("<a href=\"onenote:///C:/n/S.one#P&amp;page-id={1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d}\">p</a>", LinkTargetKind.OneNote, @"C:\n\S.one")]
    [InlineData("<a href=\"onenote:///\\\\host\\share\\n\\S.one\">p</a>", LinkTargetKind.OneNote, @"\\host\share\n\S.one")]
    [InlineData("<a href=\"onenote:My%20S.one#P&amp;base-path=C:/n/\">p</a>", LinkTargetKind.OneNote, @"C:\n\My S.one")]
    [InlineData("<a href=\"onenote:G/S.one#P&amp;base-path=\\\\host\\share\">p</a>", LinkTargetKind.OneNote, @"\\host\share\G\S.one")]
    public void LinkTargets_NameEachLinksTarget_AsAWindowsPath(string html, LinkTargetKind kind, string path) =>
        Assert.Equal([new LinkTarget(kind, path)], PageWriteScan.LinkTargets(TextPage(html)));

    [Fact]
    public void LinkTargets_IgnoreWebMailAndInPageLinks_AndListEachTargetOnce()
    {
        var xml = TextPage(
            "<a href=\"https://example.invalid/\">w</a><a href=\"mailto:a@example.invalid\">m</a><a href=\"onenote:#p\">p</a>",
            "<a href=\"file:///C:/a.docx\">a</a> <a href=\"FILE:///c:/A.docx\">again</a>");

        Assert.Equal([new LinkTarget(LinkTargetKind.File, @"C:\a.docx")], PageWriteScan.LinkTargets(xml));
    }

    [Fact]
    public void NewLinkTargets_OnlyATargetNoTextOnThePageNames_IsNew()
    {
        const string A = "<a href=\"file:///C:/x/a.docx\">a</a>";
        const string B = "<a href=\"file://host/share/b.docx\">b</a>";
        var read = TextPage("before " + A);

        Assert.Empty(PageWriteScan.NewLinkTargets(TextPage(A), read)); // the same link on a new line: already on the page
        Assert.Empty(PageWriteScan.NewLinkTargets(TextPage("<a href=\"file:///c:/X/A.docx\">a</a>"), read)); // case doesn't matter
        Assert.Equal([new LinkTarget(LinkTargetKind.File, @"\\host\share\b.docx")], PageWriteScan.NewLinkTargets(TextPage(A + B), read));
        Assert.Single(PageWriteScan.NewLinkTargets(TextPage(A), null)); // no read grant: every one is new
        Assert.Single(PageWriteScan.NewLinkTargets(TextPage("<a href=\"onenote:///C:/x/a.docx\">a</a>"), read)); // another kind
    }

    [Theory]
    [InlineData("&lt;a href=\"file://evil/share/x\"&gt;x&lt;/a&gt;", "<a href=\"file://evil/share/x\">x</a>")] // escaped markup shown as text
    [InlineData("<a href=\"https://example.com/\">&lt;a href=\"file://evil/share/x\"&gt;</a>", "<a href=\"file://evil/share/x\">x</a>")] // inside another link's text
    [InlineData("&lt;a href=\"onenote:///\\\\evil\\share\\n\\S.one\"&gt;", "<a href=\"onenote:///\\\\evil\\share\\n\\S.one\">x</a>")] // the network onenote form
    [InlineData("<a href=\"fil&amp;#101;://evil/share/x\">x</a>", "<a href=\"file://evil/share/x\">x</a>")] // only after a second decoding of the href
    public void NewLinkTargets_TextThatOnlyLooksLikeALinkOnThePage_DoesNotMakeARealLinkOld(string readText, string sentText) =>
        Assert.Single(PageWriteScan.NewLinkTargets(TextPage(sentText), TextPage(readText)));

    [Fact]
    public void LinkTargetGate_AsksForFileLinksAndNetworkOneNoteLinks_NeverForALocalDriveOneNoteLink()
    {
        static bool Local(string root) => false;

        Assert.True(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.File, @"C:\a.docx"), Local));
        Assert.True(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.File, @"\\host\s\a.docx"), Local));
        Assert.True(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.OneNote, @"\\host\s\n"), Local));
        Assert.False(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.OneNote, @"C:\n\S.one"), Local));
        Assert.True(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.OneNote, @"Z:\n\S.one"), root => root == @"Z:\")); // a mapped drive
    }

    [Fact]
    public void LinkTargetGate_ADriveNotKnownToBeLocal_Asks_FailingClosed()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory)!;
        var present = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var absent = Enumerable.Range('D', 23).Select(c => (char)c).First(c => !present.Contains(c));

        Assert.False(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.OneNote, system + @"n\S.one")));
        Assert.True(LinkTargetGate.NeedsConfirmation(new LinkTarget(LinkTargetKind.OneNote, absent + @":\n\S.one"))); // no such drive: its type can't show it's local
    }

    [Fact]
    public void LinkTargetGate_ShowsNoTargetWithHiddenCharacters_AndMarksANetworkDrive()
    {
        static bool Local(string root) => false;

        Assert.Equal(@"link to a file: C:\a.docx", LinkTargetGate.Shown(new LinkTarget(LinkTargetKind.File, @"C:\a.docx"), Local));
        Assert.Equal(@"link to a OneNote notebook: Z:\n\S.one (network drive)", LinkTargetGate.Shown(new LinkTarget(LinkTargetKind.OneNote, @"Z:\n\S.one"), root => root == @"Z:\"));
        Assert.Equal(@"link to a file: \\host\s\a.docx", LinkTargetGate.Shown(new LinkTarget(LinkTargetKind.File, @"\\host\s\a.docx"), root => true));
        Assert.Null(LinkTargetGate.Shown(new LinkTarget(LinkTargetKind.File, "C:\\gnp.\u202Eexe"), Local));
        Assert.Null(LinkTargetGate.Shown(new LinkTarget(LinkTargetKind.File, "C:\\a\u200B.docx"), Local));
    }

    // --- Backlog 67: a local-looking link target that leads to the network through a link --------------------------------

    private const string ThroughLinkMark = " (leads to a network location)";

    private static bool AllLocal(string root) => false;

    private static FakeLinks Links(params (string Link, string Target)[] hops) =>
        new(hops.ToDictionary(h => h.Link, h => h.Target, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void LinkTargetGate_APlainLocalTarget_DoesNotAsk()
    {
        var links = Links();
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\n\S.one");

        Assert.False(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\n\S.one", LinkTargetGate.Shown(target, AllLocal, links));
    }

    [Theory]
    [InlineData(@"\\host\share")]
    [InlineData(@"\??\UNC\host\share")]
    [InlineData(@"\\?\UNC\host\share")]
    [InlineData("//host/share")]
    public void LinkTargetGate_ALinkToAShare_Asks_AndIsMarked_WithoutTouchingTheShare(string share)
    {
        var links = Links((@"C:\j", share));
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\j\n\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\j\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, links));
        Assert.All(links.Asked, p => Assert.Equal(@"C:\j", p));
    }

    [Fact]
    public void LinkTargetGate_AChainOfLinksToAShare_Asks_AndIsMarked_WithoutTouchingTheShare()
    {
        var links = Links((@"C:\a", @"C:\b"), (@"C:\b", @"\\host\s"));
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\a\n\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\a\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, links));
        Assert.DoesNotContain(links.Asked, p => p.Contains("host", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LinkTargetGate_ALinkToAnotherLocalFolder_DoesNotAsk()
    {
        var links = Links((@"C:\a", @"C:\b"));
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\a\n\S.one");

        Assert.False(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\a\n\S.one", LinkTargetGate.Shown(target, AllLocal, links)); // as written, not resolved
    }

    [Fact]
    public void LinkTargetGate_ALinkToAMappedOrUnknownDrive_Asks_AndIsMarked()
    {
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\a\n\S.one");

        // Z: reads as a mapped network drive: Canonical refuses the hop.
        var mapped = new FakeLinks(new(StringComparer.OrdinalIgnoreCase) { [@"C:\a"] = @"Z:\x" }) { NetworkDrive = root => root == @"Z:\" };
        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, mapped));
        Assert.Equal(@"link to a OneNote notebook: C:\a\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, mapped));
        Assert.DoesNotContain(mapped.Asked, p => p.StartsWith("Z:", StringComparison.OrdinalIgnoreCase));

        // Z:'s type isn't known to be local (it may not exist): the resolved root fails the drive check.
        static bool ZNotLocal(string root) => root.Equals(@"Z:\", StringComparison.OrdinalIgnoreCase);
        var unknown = Links((@"C:\a", @"Z:\x"));
        Assert.True(LinkTargetGate.NeedsConfirmation(target, ZNotLocal, unknown));
        Assert.Equal(@"link to a OneNote notebook: C:\a\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, ZNotLocal, unknown));
    }

    [Fact]
    public void LinkTargetGate_AChainThroughADriveNotKnownToBeLocal_BackToALocalOne_Asks_AndIsMarked_WithoutTouchingThatDrive()
    {
        static bool ZNotLocal(string root) => root.Equals(@"Z:\", StringComparison.OrdinalIgnoreCase);
        var links = Links((@"C:\a", @"Z:\x"), (@"Z:\x", @"C:\y"));
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\a\n\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, ZNotLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\a\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, ZNotLocal, links));
        Assert.DoesNotContain(links.Asked, p => p.StartsWith("Z:", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(@"C:\b")] // a cycle with C:\b -> C:\a
    [InlineData(@"\??\Volume{00000000-0000-0000-0000-000000000000}\x")] // a device target
    public void LinkTargetGate_ALinkThatCantBeResolved_Asks_AndIsMarked_FailingClosed(string first)
    {
        var links = Links((@"C:\a", first), (@"C:\b", @"C:\a"));
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\a\n\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\a\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, links));
        Assert.DoesNotContain(links.Asked, p => p.Contains("Volume", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LinkTargetGate_MoreLinksThanTheHopCap_Ask_AndAreMarked()
    {
        var chain = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i <= FilePathGate.MaxLinkHops; i++)
        {
            chain[$@"C:\l{i}"] = $@"C:\l{i + 1}";
        }

        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\l0\n\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, new FakeLinks(chain)));
        Assert.EndsWith(ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, new FakeLinks(chain)), StringComparison.Ordinal);
    }

    [Fact]
    public void LinkTargetGate_ATargetWithCharactersAPathCantHold_Asks_AndIsMarked()
    {
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\n\a|b.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, Links()));
        Assert.Equal(@"link to a OneNote notebook: C:\n\a|b.one" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, Links()));
    }

    [Fact]
    public void LinkTargetGate_AReparsePointWithNoReadableTarget_Asks_AndIsMarked_WithoutReadingBelowIt()
    {
        // A cloud-files placeholder, an app execution alias or an unknown tag: .NET reads no link target for it (measured 2026-12-06).
        var links = Links();
        links.OtherReparsePoints.Add(@"C:\p");
        var target = new LinkTarget(LinkTargetKind.OneNote, @"C:\p\n\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a OneNote notebook: C:\p\n\S.one" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, links));
        Assert.DoesNotContain(links.Asked, p => p.StartsWith(@"C:\p\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LinkTargetGate_AReparsePointOnTheRealFileSystem_IsSeen_AndAPlainFolderIsNot()
    {
        var folder = Directory.CreateDirectory(temp.Combine("plain-folder")).FullName;

        Assert.False(FilePathGate.FileSystem.IsReparsePoint(folder));
        Assert.False(FilePathGate.FileSystem.IsReparsePoint(temp.Combine("missing")));
        var link = temp.Combine("rp-junction");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{folder}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        try
        {
            Assert.True(FilePathGate.FileSystem.IsReparsePoint(link));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void LinkTargetGate_AFileLinkThroughALinkToAShare_StillAsks_AndIsNowMarked()
    {
        var links = Links((@"C:\j", @"\\host\share"));
        var target = new LinkTarget(LinkTargetKind.File, @"C:\j\a.docx");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, AllLocal, links));
        Assert.Equal(@"link to a file: C:\j\a.docx" + ThroughLinkMark, LinkTargetGate.Shown(target, AllLocal, links));
        Assert.DoesNotContain(links.Asked, p => p.Contains("host", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LinkTargetGate_ANetworkDriveKeepsItsOwnMark_AndIsNeverResolved()
    {
        var links = Links((@"Z:\a", @"\\host\share"));
        var target = new LinkTarget(LinkTargetKind.OneNote, @"Z:\a\S.one");

        Assert.True(LinkTargetGate.NeedsConfirmation(target, root => root == @"Z:\", links));
        Assert.Equal(@"link to a OneNote notebook: Z:\a\S.one (network drive)", LinkTargetGate.Shown(target, root => root == @"Z:\", links));
        Assert.Empty(links.Asked);
    }

    [Fact]
    public void LinkTargetGate_ALocalJunctionToALocalFolder_DoesNotAsk()
    {
        var folder = Directory.CreateDirectory(temp.Combine("junction-target")).FullName;
        var link = temp.Combine("junction-link");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{folder}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        try
        {
            var target = new LinkTarget(LinkTargetKind.OneNote, Path.Combine(link, "n", "S.one"));

            Assert.False(LinkTargetGate.NeedsConfirmation(target));
            Assert.Equal("link to a OneNote notebook: " + target.Path, LinkTargetGate.Shown(target));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void HtmlProblems_CountsNewBlocksAndReferences_ButNotUnchangedOnesOnTheSameElement()
    {
        string Oe(string? id, string inner) => $"<one:OE{(id is null ? string.Empty : $" objectID=\"{id}\"")}>{inner}</one:OE>";
        string Outline(string body) => Page($"<one:Outline objectID=\"{Y}\"><one:OEChildren>{body}</one:OEChildren></one:Outline>");
        const string Link = "<one:T><![CDATA[<img src=\"file:///C:/a.txt\">]]></one:T>";
        const string Block = "<one:HTMLBlock><one:Data><![CDATA[<p>x</p>]]></one:Data></one:HTMLBlock>";
        var read = Outline(Oe(X, Link) + Block);

        Assert.Equal((0, 0), PageWriteScan.HtmlProblems(read, read));
        Assert.Equal((1, 1), PageWriteScan.HtmlProblems(read, null)); // no read grant: everything counts
        Assert.Equal((0, 1), PageWriteScan.HtmlProblems(Outline(Oe(null, Link)), read)); // the same link on a new OE
        Assert.Equal((1, 0), PageWriteScan.HtmlProblems(Outline(Block.Replace("x", "y", StringComparison.Ordinal)), read)); // a changed block
        Assert.Equal((1, 0), PageWriteScan.HtmlProblems(Page($"<one:Outline><one:OEChildren>{Block}</one:OEChildren></one:Outline>"), read)); // no owner
    }

    [Fact]
    public void SendsObjectId_FindsAnyObjectId()
    {
        Assert.True(PageWriteScan.SendsObjectId(Page(File(X, "pathSource", "x"))));
        Assert.False(PageWriteScan.SendsObjectId(Page("<one:Outline><one:OEChildren><one:OE><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>")));
    }

    // --- Canonical paths -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"\\server\share\a.txt", FilePathRefusal.Network)]
    [InlineData("//server/share/a.txt", FilePathRefusal.Network)]
    [InlineData(@"\\?\C:\a.txt", FilePathRefusal.Device)]
    [InlineData(@"\\.\PhysicalDrive0", FilePathRefusal.Device)]
    [InlineData(@"\\?\UNC\server\share\a.txt", FilePathRefusal.Device)]
    [InlineData(@"a.txt", FilePathRefusal.NotFullyQualified)]
    [InlineData(@"..\a.txt", FilePathRefusal.NotFullyQualified)]
    [InlineData(@"C:a.txt", FilePathRefusal.NotFullyQualified)]
    [InlineData(@"\a.txt", FilePathRefusal.NotFullyQualified)]
    [InlineData("https://example.invalid/a.txt", FilePathRefusal.NotFullyQualified)]
    [InlineData("file:///C:/a.txt", FilePathRefusal.NotFullyQualified)]
    [InlineData("C:\\a.png\n\n(safe: your own screenshot)", FilePathRefusal.InvalidCharacters)]
    [InlineData("C:\\photos\\gnp.\u202Eexe", FilePathRefusal.InvalidCharacters)]
    [InlineData("C:\\a\u200B.txt", FilePathRefusal.InvalidCharacters)]
    [InlineData("C:\\a*.txt", FilePathRefusal.InvalidCharacters)]
    [InlineData("C:\\a\u2028b.txt", FilePathRefusal.InvalidCharacters)]
    public void Canonical_RefusesNetworkDeviceAndRelativePaths(string path, FilePathRefusal expected)
    {
        Assert.Null(FilePathGate.Canonical(path, out var refusal));
        Assert.Equal(expected, refusal);
    }

    [Fact]
    public void Canonical_NormalisesALocalPath()
    {
        var path = Path.Combine(temp.Combine("x"), "..", "a.txt");

        Assert.Equal(FilePathGate.Canonical(temp.Combine("a.txt"), out _), FilePathGate.Canonical(path, out _));
        Assert.EndsWith("a.txt", FilePathGate.Canonical(path, out _), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A scripted file system: <c>links</c> maps a path to its immediate target; every path asked about is recorded.</summary>
    private sealed class FakeLinks(Dictionary<string, string> links) : FilePathGate.ILinkReader
    {
        public List<string> Asked { get; } = [];

        /// <summary>Drive roots (<c>X:\</c>) that read as mapped network drives; none by default, so tests don't depend on this machine's drives.</summary>
        public Func<string, bool> NetworkDrive { get; init; } = _ => false;

        public bool IsNetworkDrive(string root) => NetworkDrive(root);

        /// <summary>Paths that are reparse points with no target the reader can name (a cloud-files placeholder, an unknown tag).</summary>
        public HashSet<string> OtherReparsePoints { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsReparsePoint(string path) => OtherReparsePoints.Contains(path) || links.ContainsKey(path);

        public string? ImmediateTarget(string path)
        {
            Asked.Add(path);
            return links.GetValueOrDefault(path);
        }
    }

    [Theory]
    [InlineData(@"\\evil\share\loot")]
    [InlineData(@"\??\UNC\evil\share\loot")]
    [InlineData("//evil/share/loot")]
    public void Canonical_AChainLocalLocalUnc_IsRefusedAtTheUncHop_WhichIsNeverTouched(string uncTarget)
    {
        var links = new FakeLinks(new(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\a"] = @"C:\b",
            [@"C:\b"] = uncTarget,
        });

        Assert.Null(FilePathGate.Canonical(@"C:\a\x.png", links, out var refusal));

        Assert.Equal(FilePathRefusal.Network, refusal);
        Assert.Equal([@"C:\a", @"C:\b"], links.Asked);
        Assert.DoesNotContain(links.Asked, p => p.Contains("evil", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Canonical_ADeviceHop_IsRefusedWithoutTouchingIt()
    {
        var links = new FakeLinks(new(StringComparer.OrdinalIgnoreCase) { [@"C:\a"] = @"\\?\GLOBALROOT\Device\Mup\evil" });

        Assert.Null(FilePathGate.Canonical(@"C:\a\x.png", links, out var refusal));

        Assert.Equal(FilePathRefusal.Device, refusal);
        Assert.Equal([@"C:\a"], links.Asked);
    }

    [Theory]
    [InlineData(@"\foo")]
    [InlineData("/foo")]
    [InlineData(@"X:foo")]
    [InlineData(@"\Device\Mup\evil\share")]
    public void Canonical_ARootedButNotFullyQualifiedHop_IsRefused_NeverResolvedAgainstTheProcessDrive(string target)
    {
        var links = new FakeLinks(new(StringComparer.OrdinalIgnoreCase) { [@"C:\a"] = target });

        Assert.Null(FilePathGate.Canonical(@"C:\a\x.png", links, out var refusal));

        Assert.Equal(FilePathRefusal.NotFullyQualified, refusal);
        Assert.Equal([@"C:\a"], links.Asked);
    }

    [Fact]
    public void Canonical_ARelativeHop_IsStillFollowed_AgainstTheLinksFolder()
    {
        var links = new FakeLinks(new(StringComparer.OrdinalIgnoreCase) { [@"C:\dir\a"] = @"..\x" });

        Assert.Equal(@"C:\x\y.png", FilePathGate.Canonical(@"C:\dir\a\y.png", links, out _));
        Assert.Equal([@"C:\dir", @"C:\dir\a", @"C:\x", @"C:\x\y.png"], links.Asked);
    }

    [Fact]
    public void Canonical_FollowsLocalHopsOneAtATime_RelativeTargetsIncluded()
    {
        var links = new FakeLinks(new(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\a"] = @"C:\b\c",
            [@"C:\b"] = @"..\d", // relative to the link's folder, C:\
            [@"C:\d\c"] = @"\??\C:\e",
        });

        Assert.Equal(@"C:\e\x.png", FilePathGate.Canonical(@"C:\a\x.png", links, out _));
        Assert.Equal([@"C:\a", @"C:\b", @"C:\d", @"C:\d\c", @"C:\e", @"C:\e\x.png"], links.Asked);
    }

    [Fact]
    public void Canonical_MoreThanTheHopCap_IsRefused()
    {
        var chain = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i <= FilePathGate.MaxLinkHops; i++)
        {
            chain[$@"C:\l{i}"] = $@"C:\l{i + 1}";
        }

        Assert.Null(FilePathGate.Canonical(@"C:\l0\x.png", new FakeLinks(chain), out var refusal));
        Assert.Equal(FilePathRefusal.TooManyLinks, refusal);

        chain.Remove($@"C:\l{FilePathGate.MaxLinkHops}"); // exactly the cap: allowed
        Assert.Equal($@"C:\l{FilePathGate.MaxLinkHops}\x.png", FilePathGate.Canonical(@"C:\l0\x.png", new FakeLinks(chain), out _));
    }

    [Fact]
    public void Canonical_ALinkCycle_IsRefused()
    {
        var links = new FakeLinks(new(StringComparer.OrdinalIgnoreCase) { [@"C:\a"] = @"C:\b", [@"C:\b"] = @"C:\a" });

        Assert.Null(FilePathGate.Canonical(@"C:\a\x.png", links, out var refusal));
        Assert.Equal(FilePathRefusal.TooManyLinks, refusal);
        Assert.True(links.Asked.Count <= FilePathGate.MaxLinkHops + 1);
    }

    [Fact]
    public void Canonical_ResolvesAJunctionToItsTarget()
    {
        var target = Directory.CreateDirectory(temp.Combine("target")).FullName;
        var link = temp.Combine("link");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        try
        {
            var canonical = FilePathGate.Canonical(Path.Combine(link, "secret.txt"), out _);

            Assert.Equal(Path.Combine(FilePathGate.Canonical(target, out _)!, "secret.txt"), canonical, ignoreCase: true);
        }
        finally
        {
            Directory.Delete(link);
        }
    }
}
