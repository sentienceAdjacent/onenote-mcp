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
    // onenote: only within the page (#...) or to a web notebook (http/https), never to a local, relative or network path
    [InlineData("<a href=\"onenote:///C:\\x\\s.one#p\">p</a>")]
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

    [Fact]
    public void HtmlProblems_CountsNewBlocksAndReferences_ButNotUnchangedOnesOnTheSameElement()
    {
        string Oe(string? id, string inner) => $"<one:OE{(id is null ? string.Empty : $" objectID=\"{id}\"")}>{inner}</one:OE>";
        string Outline(string body) => Page($"<one:Outline objectID=\"{Y}\"><one:OEChildren>{body}</one:OEChildren></one:Outline>");
        const string Link = "<one:T><![CDATA[<a href=\"file:///C:/a.txt\">a</a>]]></one:T>";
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
