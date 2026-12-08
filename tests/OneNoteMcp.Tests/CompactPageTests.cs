using System.Text.RegularExpressions;
using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// The compact read's cut (#292, spine AD-4 compact read), on its own: rows 2, 4 and 6 of the story's I/O matrix. An
/// independent alignment oracle proves that the only text removed is whole runs of the cut attributes, and an
/// <see cref="XDocument"/> comparison proves the result is the original with exactly those attributes gone below the root.
/// </summary>
public sealed partial class CompactPageTests
{
    private const string Ns = OneNoteXml.Namespace2013;
    private const string TwoAuthorsFixture = "synthetic/two-authors-page-Basic.xml";

    private static readonly string[] Cut = [.. CompactPage.CutAttributes];

    [Fact]
    public void CutAttributes_AreTheEditedByGroupAndLastModifiedTime()
    {
        Assert.Equal(
            ["author", "authorInitials", "authorResolutionID", "creationTime", "lastModifiedBy", "lastModifiedByInitials", "lastModifiedByResolutionID", "lastModifiedTime"],
            Cut.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TwoAuthorPage_LosesOnlyTheCutAttributes_BelowTheRoot()
    {
        var page = FakeGateway.ReadFixture(TwoAuthorsFixture);
        Assert.Contains("\r\n", page, StringComparison.Ordinal); // the fixture splits attributes across CRLF lines

        var compact = CompactPage.Cut(page);

        Assert.True(compact.Length < page.Length);
        var removed = AlignmentOracle(page, compact);
        Assert.Equal(ExpectedCutCount(page), removed);
        Assert.True(XNode.DeepEquals(Stripped(page), XDocument.Parse(compact)), "the compact XML must equal the original with the cut attributes removed below the root");
        Assert.Equal(RootStartTag(page), RootStartTag(compact));
        Assert.Empty(SchemaValidation.Validate(compact));

        // CDATA and entities are byte-identical, including attribute-like text inside them.
        Assert.Contains("<one:OE author=\"x\" lastModifiedTime=\"2026-01-01T00:00:00.000Z\" creationTime='y'>]]>", compact, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt; with entities kept, author=\"Synthetic Author B\" in text]]>", compact, StringComparison.Ordinal);
        Assert.Contains("<![CDATA[Two authors &amp; a title]]>", compact, StringComparison.Ordinal);
        Assert.Contains("\r\n        objectID=", compact, StringComparison.Ordinal); // a CRLF that wasn't before a cut attribute stays
    }

    [Fact]
    public void Root_KeepsEveryAttribute_EvenTheCutNames()
    {
        var page = $"<one:Page xmlns:one=\"{Ns}\" ID=\"{{P}}\" author=\"MCP Test\" creationTime=\"2026-12-07T00:00:00.000Z\" lastModifiedTime=\"2026-12-07T00:00:00.000Z\"><one:Outline author=\"MCP Test\" lastModifiedTime=\"2026-12-07T00:00:00.000Z\" objectID=\"{{O}}\" /></one:Page>";

        var compact = CompactPage.Cut(page);

        Assert.Equal($"<one:Page xmlns:one=\"{Ns}\" ID=\"{{P}}\" author=\"MCP Test\" creationTime=\"2026-12-07T00:00:00.000Z\" lastModifiedTime=\"2026-12-07T00:00:00.000Z\"><one:Outline objectID=\"{{O}}\" /></one:Page>", compact);
    }

    [Fact]
    public void ForeignElements_AndPrefixedAttributes_AreLeftAlone()
    {
        // D2: only unprefixed attributes on 2013-namespace elements are the XSD group.
        var page = $"<one:Page xmlns:one=\"{Ns}\" xmlns:x=\"urn:other\" ID=\"{{P}}\"><x:Note author=\"keep\" lastModifiedTime=\"keep\" /><one:OE x:author=\"keep\" author=\"MCP Test\" objectID=\"{{E}}\" x:lastModifiedTime=\"keep\" /></one:Page>";

        var compact = CompactPage.Cut(page);

        Assert.Equal($"<one:Page xmlns:one=\"{Ns}\" xmlns:x=\"urn:other\" ID=\"{{P}}\"><x:Note author=\"keep\" lastModifiedTime=\"keep\" /><one:OE x:author=\"keep\" objectID=\"{{E}}\" x:lastModifiedTime=\"keep\" /></one:Page>", compact);
    }

    [Fact]
    public void OddSpellings_AreCutWithTheWhitespaceBefore()
    {
        var page = $"<one:Page xmlns:one=\"{Ns}\"><one:OE\r\n\tauthor = 'A'\r\n  objectID=\"{{E}}\"\tcreationTime  =\"t\"/></one:Page>";

        Assert.Equal($"<one:Page xmlns:one=\"{Ns}\"><one:OE\r\n  objectID=\"{{E}}\"/></one:Page>", CompactPage.Cut(page));
    }

    [Theory]
    [InlineData("<one:Page xmlns:one=\"" + Ns + "\" lastModifiedTime=\"2026-12-07T00:00:00.000Z\"><one:OE objectID=\"{E}\"><one:T><![CDATA[author=\"x\" creationTime=\"y\"]]></one:T></one:OE></one:Page>")]
    [InlineData("<?xml version=\"1.0\"?>\r\n<one:Page xmlns:one=\"" + Ns + "\"/>")]
    public void NothingToCut_ReturnsTheSameString(string page)
    {
        Assert.Same(page, CompactPage.Cut(page));
    }

    [Fact]
    public void PageWithoutTheAttributes_FromTheFixtures_ComesBackUnchanged()
    {
        var page = FakeGateway.ReadFixture("synthetic/xps-page-Basic.xml");
        var stripped = Stripped(page).ToString(SaveOptions.DisableFormatting);

        // Whatever the fixture holds, cutting twice changes nothing more.
        var once = CompactPage.Cut(page);
        Assert.Same(once, CompactPage.Cut(once));
        Assert.Equal(stripped, XDocument.Parse(once).ToString(SaveOptions.DisableFormatting));
    }

    [Fact]
    public void Malformed_ThrowsWithItsPositionOnly()
    {
        var ex = Assert.Throws<OneNoteXmlException>(() => CompactPage.Cut($"<one:Page xmlns:one=\"{Ns}\"><one:OE author=\"Secret Person\"><one:T>secret text</one:Page>"));

        Assert.Contains("not well-formed", ex.Message, StringComparison.Ordinal);
        Assert.Contains("line", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_Throws() => Assert.Throws<ArgumentNullException>(() => CompactPage.Cut(null!));

    // --- Oracles ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Walks both strings together; wherever they differ, the original must hold a run of whitespace-led cut
    /// attributes (matched by its own regex, not the code under test), and after it the two must agree again. Returns
    /// how many attributes were removed.
    /// </summary>
    internal static int AlignmentOracle(string original, string compact)
    {
        int i = 0, j = 0, removed = 0;
        while (i < original.Length || j < compact.Length)
        {
            if (i < original.Length && j < compact.Length && original[i] == compact[j])
            {
                i++;
                j++;
                continue;
            }

            // The cut takes the whitespace before an attribute name; back over whitespace the two share.
            var back = 0;
            while (i - back > 0 && j - back > 0 && char.IsWhiteSpace(original[i - back - 1]) && original[i - back - 1] == compact[j - back - 1])
            {
                back++;
            }

            var run = CutRun().Match(original, i - back);
            Assert.True(run.Success && run.Index == i - back, $"original and compact differ at {i}/{j}, and no run of cut attributes starts there");
            removed += run.Groups["name"].Captures.Count;
            i = i - back + run.Length;
            j -= back;
        }

        return removed;
    }

    /// <summary>The original parsed, with every cut attribute removed from 2013-namespace elements below the root.</summary>
    internal static XDocument Stripped(string page)
    {
        var doc = XDocument.Parse(page);
        foreach (var element in doc.Root!.Descendants().Where(e => e.Name.NamespaceName == Ns))
        {
            element.Attributes().Where(a => a.Name.Namespace == XNamespace.None && Cut.Contains(a.Name.LocalName)).Remove();
        }

        return doc;
    }

    private static int ExpectedCutCount(string page) =>
        XDocument.Parse(page).Root!.Descendants()
            .Where(e => e.Name.NamespaceName == Ns)
            .SelectMany(e => e.Attributes())
            .Count(a => a.Name.Namespace == XNamespace.None && Cut.Contains(a.Name.LocalName));

    private static string RootStartTag(string page)
    {
        var start = page.IndexOf("<one:Page", StringComparison.Ordinal);
        return page[start..(page.IndexOf('>', start) + 1)];
    }

    [GeneratedRegex("\\G(?:\\s+(?<name>author|authorInitials|authorResolutionID|lastModifiedBy|lastModifiedByInitials|lastModifiedByResolutionID|creationTime|lastModifiedTime)\\s*=\\s*(?:\"[^\"]*\"|'[^']*'))+", RegexOptions.CultureInvariant)]
    private static partial Regex CutRun();
}
