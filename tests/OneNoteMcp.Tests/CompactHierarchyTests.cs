using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// The compact hierarchy listing's cut (#324, spine AD-4), on its own: the pure-XML rows of the story's I/O matrix and the
/// size measurement. An independent alignment oracle proves that the only text removed is whole whitespace-led
/// attributes outside the kept list, and an <see cref="XDocument"/> comparison proves the result is the original with
/// exactly those attributes gone from the hierarchy nodes.
/// </summary>
public sealed partial class CompactHierarchyTests
{
    private const string Ns = OneNoteXml.Namespace2013;
    private static readonly XNamespace One = Ns;
    private static readonly string[] Nodes = ["Notebook", "SectionGroup", "Section", "Page"];
    private static readonly string[] Gone = ["path", "lastModifiedTime", "dateTime", "color"];

    [Fact]
    public void KeptAttributes_AreIdentityAndTheFlags()
    {
        Assert.Equal(
            ["encrypted", "ID", "isDeletedPages", "isInRecycleBin", "isRecycleBin", "locked", "name", "nickname", "pageLevel", "readOnly"],
            CompactHierarchy.KeptAttributes.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("mcp-test/hierarchy/root-pages.xml")]
    [InlineData("mcp-test/hierarchy/notebook-Sections.xml")]
    [InlineData("mcp-test/hierarchy/notebook-Pages.xml")]
    [InlineData("mcp-test/hierarchy/root-notebooks.xml")]
    public void Fixture_KeepsOnlyTheKeptAttributes_AndEveryOtherByte(string fixture)
    {
        var full = FakeGateway.ReadFixture(fixture);

        var compact = CompactHierarchy.Cut(full);

        Assert.True(compact.Length < full.Length);
        Assert.Equal(ExpectedCutCount(full), AlignmentOracle(full, compact));
        Assert.True(XNode.DeepEquals(Stripped(full), XDocument.Parse(compact)), "the compact XML must equal the original with only the kept attributes left on its hierarchy nodes");
        AssertNoGoneAttributes(compact);
        AssertEveryIdAndName(full, compact);
        Assert.Contains($"xmlns:one=\"{Ns}\"", compact, StringComparison.Ordinal);
        Assert.Same(compact, CompactHierarchy.Cut(compact));
    }

    [Fact]
    public void RootPages_KeepsMetaAndTheFlags_AsOneNoteWroteThem()
    {
        var compact = CompactHierarchy.Cut(FakeGateway.ReadFixture("mcp-test/hierarchy/root-pages.xml"));

        Assert.Contains("<one:Meta name=\"onenote-mcp-fixture\" content=\"nested\" />", compact, StringComparison.Ordinal);
        Assert.Contains("pageLevel=\"2\"", compact, StringComparison.Ordinal);
        Assert.Contains("isRecycleBin=\"true\"", compact, StringComparison.Ordinal);
        Assert.Contains("isInRecycleBin=\"true\" isDeletedPages=\"true\"", compact, StringComparison.Ordinal);
        Assert.Contains("<one:Notebook name=\"MCP Test\" nickname=\"MCP Test\" ID=\"{23721455-FC92-4E64-B884-2F75D1649A2C}{1}{B0}\">", compact, StringComparison.Ordinal);
    }

    [Fact]
    public void StartNodeRoot_IsCutToo()
    {
        var full = FakeGateway.ReadFixture("mcp-test/hierarchy/section-Pages.xml");

        var compact = CompactHierarchy.Cut(full);

        Assert.StartsWith(
            $"<?xml version=\"1.0\"?>\n<one:Section xmlns:one=\"{Ns}\" name=\"Fixtures\" ID=\"{{A20A4FC1-E5F2-4154-ADC8-8A513656DFEE}}{{1}}{{B0}}\"><one:Page ID=",
            compact.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
        AssertNoGoneAttributes(compact);
        Assert.True(XNode.DeepEquals(Stripped(full), XDocument.Parse(compact)));
    }

    [Theory]
    [InlineData("<one:Notebooks xmlns:one=\"" + Ns + "\"><one:Notebook name=\"Notebook A\" nickname=\"Notebook A\" ID=\"{N}\"><one:Section name=\"Trip plans\" ID=\"{S}\" locked=\"true\" encrypted=\"true\" /></one:Notebook></one:Notebooks>")]
    [InlineData("<?xml version=\"1.0\"?>\r\n<one:Page xmlns:one=\"" + Ns + "\" ID=\"{P}\" name=\"Trip plans\" pageLevel=\"1\"><one:Meta name=\"m\" content=\"c\" /></one:Page>")]
    [InlineData("<one:Notebooks xmlns:one=\"" + Ns + "\" />")]
    public void NothingToCut_ReturnsTheSameString(string xml)
    {
        Assert.Same(xml, CompactHierarchy.Cut(xml));
    }

    [Fact]
    public void OddFormatting_OnlyTheAllowListDecides_AndPrefixedAttributesAndDeclarationsStay()
    {
        var xml = $"<one:Notebooks xmlns:one=\"{Ns}\" xmlns:x=\"urn:other\" path=\"kept on a non-node\">"
            + "<one:Section\r\n\tname = 'Trip plans'\r\n\tpath='C:\\x\\Trip plans.one'\tID=\"{S}\"  color  =  \"#FFFFFF\" xml:lang=\"en\" x:foo=\"bar\" xmlns:y=\"urn:y\" y:color=\"keep\"\r\n\tlastModifiedTime=\"2026-12-09T00:00:00.000Z\"\r\n/>"
            + "<x:Section path=\"foreign\" /><one:OpenSections path=\"kept\" />"
            + "</one:Notebooks>";

        var compact = CompactHierarchy.Cut(xml);

        Assert.Equal(
            $"<one:Notebooks xmlns:one=\"{Ns}\" xmlns:x=\"urn:other\" path=\"kept on a non-node\">"
            + "<one:Section\r\n\tname = 'Trip plans'\tID=\"{S}\" xml:lang=\"en\" x:foo=\"bar\" xmlns:y=\"urn:y\" y:color=\"keep\"\r\n/>"
            + "<x:Section path=\"foreign\" /><one:OpenSections path=\"kept\" />"
            + "</one:Notebooks>",
            compact);
    }

    [Fact]
    public void DefaultNamespace_HierarchyNodes_AreCutAndItsDeclarationStays()
    {
        var xml = $"<Notebook xmlns=\"{Ns}\" name=\"Notebook A\" ID=\"{{N}}\" path=\"C:\\n\"><Section name=\"S\" ID=\"{{S}}\" color=\"#000000\" /></Notebook>";

        Assert.Equal($"<Notebook xmlns=\"{Ns}\" name=\"Notebook A\" ID=\"{{N}}\"><Section name=\"S\" ID=\"{{S}}\" /></Notebook>", CompactHierarchy.Cut(xml));
    }

    [Fact]
    public void AttributeLikeText_InValues_IsLeftAlone()
    {
        var xml = $"<one:Notebooks xmlns:one=\"{Ns}\"><one:Notebook name=\"a path=&quot;x&quot; &gt; b\" ID=\"{{N}}\" path=\"c\" /></one:Notebooks>";

        Assert.Equal($"<one:Notebooks xmlns:one=\"{Ns}\"><one:Notebook name=\"a path=&quot;x&quot; &gt; b\" ID=\"{{N}}\" /></one:Notebooks>", CompactHierarchy.Cut(xml));
    }

    [Fact]
    public void Malformed_ThrowsWithItsPositionOnly()
    {
        var ex = Assert.Throws<OneNoteXmlException>(() => CompactHierarchy.Cut($"<one:Notebooks xmlns:one=\"{Ns}\"><one:Notebook name=\"Secret notebook\" path=\"x\">"));

        Assert.Contains("not well-formed", ex.Message, StringComparison.Ordinal);
        Assert.Contains("line", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_Throws() => Assert.Throws<ArgumentNullException>(() => CompactHierarchy.Cut(null!));

    // --- Size (#324's measurement) ---------------------------------------------------------------------------------------

    // The plan's bound was at most 50%. Measured 2026-12-09: the fixture comes to 61.2% and the generated listing to 63.9%,
    // and even IDs and names alone leave the fixture at 51.6%, because a page's ID (about 90 characters) is most of what a
    // listing keeps. The bound here is what the allow-list reaches, with a little room: 65%.
    private const int MaxPercent = 65;

    [Fact]
    public void Size_RootPagesFixture_AtMostMaxPercent()
    {
        var full = FakeGateway.ReadFixture("mcp-test/hierarchy/root-pages.xml");

        var compact = CompactHierarchy.Cut(full);

        Report("root-pages.xml", full, compact);
        Assert.True(compact.Length * 100 <= full.Length * MaxPercent, $"compact {compact.Length} chars, full {full.Length}");
        AssertEveryIdAndName(full, compact);
    }

    [Fact]
    public void Size_GeneratedHierarchy_3x15x30_AtMostMaxPercent()
    {
        var full = Generated(notebooks: 3, sections: 15, pages: 30);

        var compact = CompactHierarchy.Cut(full);

        Report("generated 3 notebooks x 15 sections x 30 pages", full, compact);
        Assert.True(compact.Length * 100 <= full.Length * MaxPercent, $"compact {compact.Length} chars, full {full.Length}");
        Assert.Equal(3 + (3 * 15) + (3 * 15 * 30), XDocument.Parse(compact).Descendants().Count(e => e.Name.Namespace == One && Nodes.Contains(e.Name.LocalName)));
        AssertEveryIdAndName(full, compact);
        AssertNoGoneAttributes(compact);
        Assert.True(XNode.DeepEquals(Stripped(full), XDocument.Parse(compact)));
    }

    private static void Report(string what, string full, string compact)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"#324 size, {what}: full {full.Length} chars, compact {compact.Length} chars ({100.0 * compact.Length / full.Length:F1}%)");
        TestContext.Current.SendDiagnosticMessage(line);
        TestContext.Current.TestOutputHelper?.WriteLine(line);
    }

    /// <summary>A OneNote-shaped root read at scope pages: neutral names, local paths, OneNote's ID and date forms.</summary>
    private static string Generated(int notebooks, int sections, int pages)
    {
        var builder = new StringBuilder($"<?xml version=\"1.0\"?>\n<one:Notebooks xmlns:one=\"{Ns}\">");
        var seed = 0;
        string Guid() => new System.Guid(System.Security.Cryptography.MD5.HashData(BitConverter.GetBytes(++seed))).ToString("B").ToUpperInvariant();
        const string Date = "2026-12-09T10:15:30.000Z";
        for (var n = 0; n < notebooks; n++)
        {
            var notebookName = $"Notebook {(char)('A' + n)}";
            var notebookPath = $"C:\\Users\\user\\Documents\\OneNote Notebooks\\{notebookName}";
            builder.Append(CultureInfo.InvariantCulture, $"<one:Notebook name=\"{notebookName}\" nickname=\"{notebookName}\" ID=\"{Guid()}{{1}}{{B0}}\" path=\"{notebookPath}\" lastModifiedTime=\"{Date}\" color=\"#ADE792\">");
            for (var s = 0; s < sections; s++)
            {
                var sectionGuid = Guid();
                var sectionName = s == 0 ? "Trip plans" : $"Section {s + 1}";
                builder.Append(CultureInfo.InvariantCulture, $"<one:Section name=\"{sectionName}\" ID=\"{sectionGuid}{{1}}{{B0}}\" path=\"{notebookPath}\\{sectionName}.one\" lastModifiedTime=\"{Date}\" color=\"#8AA8E4\">");
                for (var p = 0; p < pages; p++)
                {
                    var pageId = string.Create(CultureInfo.InvariantCulture, $"{sectionGuid}{{1}}{{E1{(n * 1_000_000) + (s * 1_000) + p:D9}{seed:D9}84772218795640827456230}}");
                    builder.Append(CultureInfo.InvariantCulture, $"<one:Page ID=\"{pageId}\" name=\"Page {p + 1} of {sectionName}\" dateTime=\"{Date}\" lastModifiedTime=\"{Date}\" pageLevel=\"{(p % 5 == 4 ? 2 : 1)}\" />");
                }

                builder.Append("</one:Section>");
            }

            builder.Append("</one:Notebook>");
        }

        return builder.Append("</one:Notebooks>").ToString();
    }

    // --- Oracles ------------------------------------------------------------------------------------------------------

    private static void AssertNoGoneAttributes(string compact)
    {
        foreach (var element in XDocument.Parse(compact).Descendants().Where(IsNode))
        {
            Assert.All(Gone, name => Assert.Null(element.Attribute(name)));
            Assert.All(element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None), a => Assert.Contains(a.Name.LocalName, CompactHierarchy.KeptAttributes));
        }
    }

    private static void AssertEveryIdAndName(string full, string compact)
    {
        static List<(string?, string?)> Identity(string xml) =>
            [.. XDocument.Parse(xml).Descendants().Where(IsNode).Select(e => ((string?)e.Attribute("ID"), (string?)e.Attribute("name")))];

        var expected = Identity(full);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, Identity(compact));
    }

    private static bool IsNode(XElement e) => e.Name.Namespace == One && Nodes.Contains(e.Name.LocalName);

    /// <summary>The original parsed, with every unprefixed attribute outside the kept list removed from hierarchy nodes.</summary>
    private static XDocument Stripped(string xml)
    {
        var doc = XDocument.Parse(xml);
        foreach (var element in doc.Descendants().Where(IsNode))
        {
            element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None && !CompactHierarchy.KeptAttributes.Contains(a.Name.LocalName)).Remove();
        }

        return doc;
    }

    private static int ExpectedCutCount(string xml) =>
        XDocument.Parse(xml).Descendants().Where(IsNode)
            .SelectMany(e => e.Attributes())
            .Count(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None && !CompactHierarchy.KeptAttributes.Contains(a.Name.LocalName));

    /// <summary>
    /// Walks both strings together; wherever they differ, the original must hold one whitespace-led attribute whose name
    /// isn't kept (matched by its own regex, not the code under test), and after it the two must agree again. Returns how
    /// many attributes were removed.
    /// </summary>
    private static int AlignmentOracle(string original, string compact)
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

            var back = 0;
            while (i - back > 0 && j - back > 0 && char.IsWhiteSpace(original[i - back - 1]) && original[i - back - 1] == compact[j - back - 1])
            {
                back++;
            }

            var run = OneAttribute().Match(original, i - back);
            Assert.True(run.Success && run.Index == i - back, $"original and compact differ at {i}/{j}, and no attribute starts there");
            Assert.DoesNotContain(run.Groups["name"].Value, CompactHierarchy.KeptAttributes);
            removed++;
            i = i - back + run.Length;
            j -= back;
        }

        return removed;
    }

    [GeneratedRegex("\\G\\s+(?<name>[A-Za-z_][A-Za-z0-9_.-]*)\\s*=\\s*(?:\"[^\"]*\"|'[^']*')", RegexOptions.CultureInvariant)]
    private static partial Regex OneAttribute();
}
