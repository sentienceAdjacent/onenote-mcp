using System.Globalization;
using System.Text;
using System.Text.Json;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;
using static OneNoteMcp.Tests.Envelope;

namespace OneNoteMcp.Tests;

/// <summary>
/// <c>get_page_content</c> with <c>compact</c> (#292, spine AD-4 compact read): rows 1, 3 and 5 of the story's I/O
/// matrix through the real runner, store and tools, on a generated two-author page with attributes in OneNote's order
/// and form. The body loses the cut attributes; <c>meta.basis</c>, and an oversized result's part hashes, stay the full
/// piBasic read's (AD-17, AD-20).
/// </summary>
public sealed class CompactReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Default_ReturnsTheXmlUnchanged()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        h.Gateway.Basic = TwoAuthorPage(outlines: 4, oes: 10);

        Assert.Equal(h.Gateway.Basic, XmlOf(Ok(await h.Page())));
        Assert.Equal(h.Gateway.Basic, XmlOf(Ok(await h.Page(compact: false))));
    }

    [Fact]
    public async Task Compact_IsShorter_ByteIdenticalOutsideTheCut_BasisEqualsTheFullRead()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        h.Gateway.Basic = TwoAuthorPage(outlines: 4, oes: 10);

        var full = Ok(await h.Page());
        var compact = Ok(await h.Page(compact: true));

        var xml = XmlOf(compact)!;
        Assert.Equal(CompactPage.Cut(h.Gateway.Basic), xml);
        Assert.True(xml.Length < h.Gateway.Basic.Length);
        Assert.True(CompactPageTests.AlignmentOracle(h.Gateway.Basic, xml) > 0);
        Assert.DoesNotContain("authorResolutionID", xml, StringComparison.Ordinal);
        AssertSameBasis(Basis(full), Basis(compact));
        AssertBasisIs(PageBasis.From(h.Gateway.Basic), Basis(compact));
        Assert.Equal(0, compact.GetProperty("warnings").GetArrayLength());
        Log($"compact read, inline: body {h.Gateway.Basic.Length} -> {xml.Length} chars ({100.0 * xml.Length / h.Gateway.Basic.Length:F1}%); meta.basis {Basis(compact).GetRawText().Length} chars either way");
    }

    [Fact]
    public async Task CompactWithBinary_CutsTheBinaryXml_BasisFromPiBasic()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        h.Gateway.Basic = TwoAuthorPage(outlines: 3, oes: 6);
        h.Gateway.BinaryData = TwoAuthorPage(outlines: 3, oes: 6, binary: true, title: "Changed between the reads");

        var root = Ok(await h.Page(includeBinary: true, compact: true));

        Assert.Equal(CompactPage.Cut(h.Gateway.BinaryData), XmlOf(root));
        Assert.Contains("<one:Data>", XmlOf(root), StringComparison.Ordinal);
        AssertBasisIs(PageBasis.From(h.Gateway.Basic), Basis(root));
        Assert.NotEqual(PageBasis.From(h.Gateway.BinaryData).PageHash, PageBasis.From(h.Gateway.Basic).PageHash); // the basis really comes from piBasic
    }

    [Fact]
    public async Task CompactWithBinary_StillReportsMissingBinaries()
    {
        var root = Ok(await new GetPageContentTool(new Server.ToolRunner(Microsoft.Extensions.Logging.Abstractions.NullLogger<Server.ToolRunner>.Instance), new GetPageContentUseCase(new FakeGateway()))
            .GetPageContent(PageContentToolTests.CloudPageId, includeBinary: true, compact: true, cancellationToken: Ct));

        Assert.Equal(CompactPage.Cut(FakeGateway.ReadFixture("cloud/page-BinaryData.xml")), XmlOf(root));
        Assert.Equal(2, root.GetProperty("meta").GetProperty("binaryUnavailable").GetInt32());
        AssertBasisIs(PageBasis.From(FakeGateway.ReadFixture("cloud/page-Basic.xml")), Basis(root));
    }

    [Fact]
    public async Task TwoAuthorFixture_ThroughTheTool_IsCut_BasisFromTheFixture()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        var basic = FakeGateway.ReadFixture("synthetic/two-authors-page-Basic.xml");
        h.Gateway.Basic = basic;

        var full = Ok(await h.Page());
        var compact = Ok(await h.Page(compact: true));

        Assert.Equal(basic, XmlOf(full));
        Assert.Equal(CompactPage.Cut(basic), XmlOf(compact));
        AssertSameBasis(Basis(full), Basis(compact));
    }

    [Fact]
    public async Task OversizedCompact_StoresTheCompactBody_PartsAreSubstrings_HashesFromPiBasic()
    {
        using var h = new LargeResultHarness();
        h.Gateway.Basic = TwoAuthorPage(outlines: 12, oes: 20);
        var compactText = CompactPage.Cut(h.Gateway.Basic);
        Assert.True(compactText.Length > h.Settings.InlineMaxChars, "the compact page must still be over the threshold");
        var expected = PageBasis.From(h.Gateway.Basic);

        var root = Ok(await h.Page(compact: true));
        var id = ResultId(root);

        Assert.Null(XmlOf(root));
        Assert.Equal(compactText.Length, root.GetProperty("meta").GetProperty("result").GetProperty("totalChars").GetInt32());
        Assert.Equal(expected.PageHash, Basis(root).GetProperty("pageHash").GetString());
        Assert.Equal(expected.LastModifiedTime, Basis(root).GetProperty("lastModifiedTime").GetString());

        // Every Outline read whole: an exact substring of the compact text, its hashes the full basis's by objectID.
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var o = 0; o < 12; o++)
        {
            var outlineId = OutlineId(o);
            var part = Ok(await h.Read(id, outlineId));
            var xml = XmlOf(part)!;
            Assert.Contains(xml, compactText, StringComparison.Ordinal);
            Assert.StartsWith($"<one:Outline objectID=\"{outlineId}\">", xml, StringComparison.Ordinal);
            Assert.DoesNotContain("authorInitials", xml, StringComparison.Ordinal);
            var hashes = Basis(part).GetProperty("elementHashes");
            Assert.Equal(21, hashes.EnumerateObject().Count()); // the Outline and its 20 OEs
            foreach (var hash in hashes.EnumerateObject())
            {
                Assert.Equal(expected.ElementHashes[hash.Name], hash.Value.GetString());
                seen[hash.Name] = hash.Value.GetString()!;
            }

            Assert.Equal(expected.PageHash, Basis(part).GetProperty("pageHash").GetString());
        }

        Assert.Equal(12 * 21, seen.Count);

        // A run of OEs, and an expand of one OE, pair hashes the same way.
        string[] run = [OeId(5, 2), OeId(5, 9)];
        var runPart = Ok(await h.Read(id, run: run));
        Assert.Contains(XmlOf(runPart)!, compactText, StringComparison.Ordinal);
        Assert.Equal(8, Basis(runPart).GetProperty("elementHashes").EnumerateObject().Count());
        Assert.All(Basis(runPart).GetProperty("elementHashes").EnumerateObject(), hash => Assert.Equal(expected.ElementHashes[hash.Name], hash.Value.GetString()));

        var oe = Ok(await h.Read(id, expand: OeId(7, 3)));
        Assert.Equal(expected.ElementHashes[OeId(7, 3)], Assert.Single(Basis(oe).GetProperty("elementHashes").EnumerateObject()).Value.GetString());

        // The whole stored body, read by offset, is the compact text.
        var sb = new StringBuilder();
        while (sb.Length < compactText.Length)
        {
            sb.Append(XmlOf(Ok(await h.Read(id, "/", offset: sb.Length))));
        }

        Assert.Equal(compactText, sb.ToString());
        h.AssertNoBlockOverTheThreshold();

        var fullStored = ResultId(Ok(await h.Page()));
        var fullTotal = Ok(await h.Read(fullStored, "/", offset: 0)).GetProperty("meta").GetProperty("result").GetProperty("totalChars").GetInt32();
        Log($"compact read, oversized: {fullTotal} -> {compactText.Length} chars stored ({100.0 * compactText.Length / fullTotal:F1}%)");
    }

    // --- Helpers ------------------------------------------------------------------------------------------------------

    private static JsonElement Basis(JsonElement root) => root.GetProperty("meta").GetProperty("basis");

    private static void AssertSameBasis(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.GetProperty("pageHash").GetString(), actual.GetProperty("pageHash").GetString());
        Assert.Equal(expected.GetProperty("lastModifiedTime").GetString(), actual.GetProperty("lastModifiedTime").GetString());
        var e = expected.GetProperty("elementHashes").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal);
        var a = actual.GetProperty("elementHashes").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal);
        Assert.Equal(e.Count, a.Count);
        foreach (var (id, hash) in e)
        {
            Assert.Equal(hash, a[id]);
        }
    }

    private static void AssertBasisIs(PageBasis expected, JsonElement basis)
    {
        Assert.Equal(expected.PageHash, basis.GetProperty("pageHash").GetString());
        Assert.Equal(expected.LastModifiedTime, basis.GetProperty("lastModifiedTime").GetString());
        var hashes = basis.GetProperty("elementHashes");
        Assert.Equal(expected.ElementHashes.Count, hashes.EnumerateObject().Count());
        foreach (var (id, hash) in expected.ElementHashes)
        {
            Assert.Equal(hash, hashes.GetProperty(id).GetString());
        }
    }

    private static void Log(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static string OutlineId(int o) => $"{{O{o}}}{{1}}{{B0}}";

    private static string OeId(int o, int e) => $"{{O{o}E{e}}}{{1}}{{B0}}";

    /// <summary>
    /// A page whose Outlines and OEs carry the author and time attributes in the order and form OneNote writes them,
    /// with lines alternating between two authors. A different <paramref name="title"/> makes a piBinaryData variant
    /// hash differently from piBasic.
    /// </summary>
    internal static string TwoAuthorPage(int outlines, int oes, bool binary = false, string title = "Two authors &amp; a title")
    {
        const string nl = "\r\n";
        string[] authors = ["MCP Test", "Synthetic Author B"];
        string[] initials = ["MT", "SB"];
        string[] resolutions = ["synthetic-a-resolution", "synthetic-b-resolution"];
        const string time = "2026-12-07T10:00:00.000Z";
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\"?>").Append(nl);
        sb.Append(CultureInfo.InvariantCulture, $"<one:Page xmlns:one=\"{BigXml.Ns}\" ID=\"{{P}}{{1}}{{E1}}\" name=\"Two authors\" dateTime=\"2026-12-07T00:00:00.000Z\" lastModifiedTime=\"{time}\" pageLevel=\"1\" lang=\"en-US\">").Append(nl);
        sb.Append("  <one:QuickStyleDef index=\"0\" name=\"PageTitle\" fontColor=\"automatic\" highlightColor=\"automatic\" font=\"Calibri Light\" fontSize=\"20.0\" spaceBefore=\"0.0\" spaceAfter=\"0.0\" />").Append(nl);
        sb.Append(CultureInfo.InvariantCulture, $"  <one:Title lang=\"en-US\"><one:OE author=\"MCP Test\" authorInitials=\"MT\" lastModifiedBy=\"MCP Test\" lastModifiedByInitials=\"MT\" creationTime=\"2026-12-07T00:00:00.000Z\" lastModifiedTime=\"{time}\" objectID=\"{{T}}{{1}}{{B0}}\" alignment=\"left\" quickStyleIndex=\"0\"><one:T><![CDATA[{title}]]></one:T></one:OE></one:Title>").Append(nl);
        for (var o = 0; o < outlines; o++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"  <one:Outline author=\"MCP Test\" authorInitials=\"MT\" authorResolutionID=\"{resolutions[0]}\" lastModifiedBy=\"Synthetic Author B\" lastModifiedByInitials=\"SB\" lastModifiedByResolutionID=\"{resolutions[1]}\" lastModifiedTime=\"{time}\" objectID=\"{OutlineId(o)}\">").Append(nl);
            sb.Append("    <one:Position x=\"36.0\" y=\"86.4\" z=\"0\" />").Append(nl);
            sb.Append("    <one:Size width=\"400.0\" height=\"200.0\" />").Append(nl);
            sb.Append("    <one:OEChildren>").Append(nl);
            for (var e = 0; e < oes; e++)
            {
                var a = e % 2;
                var b = 1 - a;
                sb.Append(CultureInfo.InvariantCulture, $"      <one:OE author=\"{authors[a]}\" authorInitials=\"{initials[a]}\" authorResolutionID=\"{resolutions[a]}\" lastModifiedBy=\"{authors[b]}\" lastModifiedByInitials=\"{initials[b]}\" lastModifiedByResolutionID=\"{resolutions[b]}\" creationTime=\"2026-12-07T0{a}:00:00.000Z\" lastModifiedTime=\"{time}\" objectID=\"{OeId(o, e)}\" alignment=\"left\" quickStyleIndex=\"0\">");
                sb.Append(CultureInfo.InvariantCulture, $"<one:T><![CDATA[<span style='font-weight:bold'>Outline {o} line {e}</span> by {authors[a]}, quoting author=\"x\" &lt;ok&gt;]]></one:T></one:OE>").Append(nl);
            }

            sb.Append("    </one:OEChildren>").Append(nl);
            sb.Append("  </one:Outline>").Append(nl);
        }

        sb.Append(binary
            ? "  <one:Image format=\"png\"><one:Size width=\"1.0\" height=\"1.0\" /><one:Data>iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk</one:Data></one:Image>"
            : "  <one:Image format=\"png\"><one:Size width=\"1.0\" height=\"1.0\" /><one:CallbackID callbackID=\"{CB}\" /></one:Image>").Append(nl);
        sb.Append("</one:Page>");
        return sb.ToString();
    }
}
