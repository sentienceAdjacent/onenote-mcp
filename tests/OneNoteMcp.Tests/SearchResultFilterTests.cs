using System.Text.RegularExpressions;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 9's byte-preserving cut (AD-4): the output is the input with exactly the removed <c>one:Page</c> spans cut out.
/// The expected text is built here by an independent regex over the input, never by the code under test.
/// </summary>
public sealed partial class SearchResultFilterTests
{
    private const string Ns = "xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"";

    public static string Fixture => FakeGateway.ReadFixture("mcp-test/search/findpages-fixture.xml");

    [Fact]
    public void Pages_Fixture_SeventeenInDocumentOrder_TenInTheRecycleBin()
    {
        var pages = SearchResultFilter.Pages(Fixture);

        Assert.Equal(17, pages.Count);
        Assert.Equal(Enumerable.Range(0, 17), pages.Select(p => p.Index));
        Assert.Equal(PageIdsByRegex(Fixture), pages.Select(p => p.Id));
        Assert.Equal(10, pages.Count(p => p.InRecycleBin));
        Assert.All(pages.Take(7), p => Assert.False(p.InRecycleBin));
        Assert.Equal(["Untitled", "Untitled", "Fixture Nested"], pages.Take(3).Select(p => p.Name));
        Assert.Equal(["onenote-mcp-fixture"], pages[2].MetaNames);
        Assert.Empty(pages[0].MetaNames);
    }

    [Fact]
    public void Pages_LastModifiedTime_ParsedWhenPresent_NullWhenMissingOrUnparsable()
    {
        var xml = "<one:Section " + Ns + " ID=\"s\">"
            + "<one:Page ID=\"utc\" name=\"n\" lastModifiedTime=\"2026-11-05T02:40:26.000Z\"/>"
            + "<one:Page ID=\"missing\" name=\"n\"/>"
            + "<one:Page ID=\"empty\" name=\"n\" lastModifiedTime=\"\"/>"
            + "<one:Page ID=\"garbage\" name=\"n\" lastModifiedTime=\"yesterday\"/>"
            + "<one:Page ID=\"tooEarly\" name=\"n\" lastModifiedTime=\"0001-01-01T00:00:00+14:00\"/>"
            + "<one:Page ID=\"tooLate\" name=\"n\" lastModifiedTime=\"9999-12-31T23:59:59-14:00\"/>"
            + "</one:Section>";

        var pages = SearchResultFilter.Pages(xml);

        Assert.Equal(new DateTimeOffset(2026, 11, 5, 2, 40, 26, TimeSpan.Zero), pages[0].LastModifiedTime);
        Assert.All(pages.Skip(1), p => Assert.Null(p.LastModifiedTime));
        Assert.All(SearchResultFilter.Pages(Fixture), p => Assert.NotNull(p.LastModifiedTime));
    }

    [Fact]
    public void Remove_Fixture_RecycleBinPages_CutsExactlyThoseSpans()
    {
        var cut = SearchResultFilter.Remove(Fixture, p => p.InRecycleBin);

        var binIds = SearchResultFilter.Pages(Fixture).Where(p => p.InRecycleBin).Select(p => p.Id).ToList();
        Assert.Equal(binIds, cut.RemovedIds);
        Assert.Equal(CutByRegex(Fixture, binIds), cut.Xml);
        Assert.Equal(7, SearchResultFilter.Pages(cut.Xml).Count);

        // The emptied recycle-bin sections and the group stay (no removal of non-Page elements).
        Assert.Contains("name=\"Fixtures 2\"", cut.Xml, StringComparison.Ordinal);
        Assert.Contains("isRecycleBin=\"true\"", cut.Xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_Nothing_ReturnsTheExactInputString()
    {
        var xml = Fixture;

        var cut = SearchResultFilter.Remove(xml, _ => false);

        Assert.Same(xml, cut.Xml);
        Assert.Empty(cut.RemovedIds);
    }

    [Fact]
    public void Remove_EveryPage_LeavesEverySectionAndGroup()
    {
        var cut = SearchResultFilter.Remove(Fixture, _ => true);

        Assert.Equal(17, cut.RemovedIds.Count);
        Assert.Equal(CutByRegex(Fixture, PageIdsByRegex(Fixture)), cut.Xml);
        Assert.DoesNotContain("<one:Page", cut.Xml, StringComparison.Ordinal);
        Assert.Equal(Regex.Count(Fixture, "<one:Section "), Regex.Count(cut.Xml, "<one:Section "));
    }

    [Fact]
    public void AncestorOnlyFlags_MarkThePage()
    {
        var xml = "<?xml version=\"1.0\"?>\n<one:Notebook " + Ns + " ID=\"n\">"
            + "<one:Section ID=\"s1\" isInRecycleBin=\"true\"><one:Page ID=\"underBinSection\" name=\"a\"/></one:Section>"
            + "<one:SectionGroup ID=\"g\" isRecycleBin=\"true\"><one:Section ID=\"s2\"><one:Page ID=\"underBinGroup\" name=\"b\"/></one:Section></one:SectionGroup>"
            + "<one:SectionGroup ID=\"g2\" isRecycleBin=\"1\"><one:SectionGroup ID=\"g3\"><one:Section ID=\"s3\"><one:Page ID=\"deep\" name=\"c\"/></one:Section></one:SectionGroup></one:SectionGroup>"
            + "<one:Section ID=\"s4\" isInRecycleBin=\"false\"><one:Page ID=\"live\" name=\"d\"/></one:Section>"
            + "</one:Notebook>";

        var pages = SearchResultFilter.Pages(xml);

        Assert.Equal(["underBinSection", "underBinGroup", "deep", "live"], pages.Select(p => p.Id));
        Assert.Equal([true, true, true, false], pages.Select(p => p.InRecycleBin));
    }

    [Fact]
    public void Remove_KeepsCrLfWhitespaceCommentsAndOddAttributes_ByteForByte()
    {
        // Pretty-printed with CRLF, a comment, a '>' inside an attribute value, single quotes, a surrogate pair before
        // a page on the same line, a page with children and a self-closed page.
        var xml = "<?xml version=\"1.0\"?>\r\n<one:Notebook " + Ns + " ID=\"n\">\r\n"
            + "  <!-- a <one:Page ID=\"comment\"/> in a comment -->\r\n"
            + "  <one:Section ID=\"s\" name=\"a > b \U0001F600\">\r\n"
            + "    <one:Page ID=\"p1\" name='x > y'   />\r\n"
            + "    <one:Page ID=\"p2\" name=\"\U0001F600\"><one:Meta name=\"m\" content=\"1\"/>\r\n      <one:Meta name=\"n\" content=\"2\"></one:Meta>\r\n    </one:Page >\r\n"
            + "    <one:Page\r\n      ID=\"p3\"\r\n      name=\"z\"/><one:Page ID=\"p4\" name=\"w\"></one:Page>\n"
            + "  </one:Section>\r\n</one:Notebook>\r\n";

        var pages = SearchResultFilter.Pages(xml);
        Assert.Equal(["p1", "p2", "p3", "p4"], pages.Select(p => p.Id));
        Assert.Equal(["m", "n"], pages[1].MetaNames);

        foreach (var remove in new[] { new[] { "p1" }, ["p2"], ["p3"], ["p4"], ["p1", "p3"], ["p2", "p4"], ["p1", "p2", "p3", "p4"] })
        {
            var cut = SearchResultFilter.Remove(xml, p => remove.Contains(p.Id));
            Assert.Equal(remove, cut.RemovedIds);
            Assert.Equal(CutByRegex(xml, remove), cut.Xml);
        }
    }

    [Fact]
    public void Remove_OnlyOutermostPages_MetaOfTheOuterPageOnly()
    {
        // The schema has no nested pages; if one ever came, the outer page is the unit cut.
        var xml = "<one:Notebook " + Ns + "><one:Page ID=\"outer\"><one:Meta name=\"own\"/><one:X><one:Meta name=\"deeper\"/></one:X></one:Page></one:Notebook>";

        var page = Assert.Single(SearchResultFilter.Pages(xml));

        Assert.Equal(["own"], page.MetaNames);
        Assert.Equal("<one:Notebook " + Ns + "></one:Notebook>", SearchResultFilter.Remove(xml, _ => true).Xml);
    }

    [Fact]
    public void PageInAnotherNamespace_IsNotAPage()
    {
        var xml = "<one:Notebook " + Ns + " xmlns:x=\"urn:x\"><x:Page ID=\"foreign\"/></one:Notebook>";

        Assert.Empty(SearchResultFilter.Pages(xml));
    }

    [Theory]
    [InlineData("<one:Notebook")]
    [InlineData("<one:Notebook xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"><one:Page ID=\"secret-text\"></one:Notebook>")]
    [InlineData("")]
    public void Malformed_ThrowsOneNoteXmlException_WithoutContent(string xml)
    {
        var ex = Assert.Throws<OneNoteXmlException>(() => SearchResultFilter.Remove(xml, _ => true));

        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    // --- RemoveAndPrune: only the kept pages and their parents (#310) ----------------------------------------------

    [Fact]
    public void Prune_OneHitAmongManySections_KeepsOnlyTheRootAndTheHitsChain()
    {
        var sections = string.Concat(Enumerable.Range(0, 12).Select(i => "<one:Section ID=\"s" + i + "\" name=\"S" + i + "\"><one:Page ID=\"p" + i + "\" name=\"n\"/></one:Section>"));
        var xml = "<?xml version=\"1.0\"?>\n<one:Notebooks " + Ns + ">"
            + "<one:Notebook ID=\"recipes\" name=\"Recipes\">" + sections + "</one:Notebook>"
            + "<one:Notebook ID=\"home\" name=\"Home\">" + sections
            + "<one:SectionGroup ID=\"upkeep\" name=\"Upkeep\"><one:Section ID=\"house\" name=\"House\"><one:Page ID=\"other\" name=\"o\"/>"
            + "<one:Page ID=\"boiler\" name=\"Boiler service\"><one:Meta name=\"m\" content=\"1\"/></one:Page></one:Section>"
            + "<one:Section ID=\"car\" name=\"Car\"><one:Page ID=\"tyres\" name=\"t\"/></one:Section></one:SectionGroup></one:Notebook>"
            + "<one:Notebook ID=\"garden\" name=\"Garden\">" + sections + "</one:Notebook></one:Notebooks>";

        var cut = SearchResultFilter.RemoveAndPrune(xml, p => p.Id != "boiler");

        Assert.Equal(
            "<?xml version=\"1.0\"?>\n<one:Notebooks " + Ns + "><one:Notebook ID=\"home\" name=\"Home\">"
            + "<one:SectionGroup ID=\"upkeep\" name=\"Upkeep\"><one:Section ID=\"house\" name=\"House\">"
            + "<one:Page ID=\"boiler\" name=\"Boiler service\"><one:Meta name=\"m\" content=\"1\"/></one:Page></one:Section>"
            + "</one:SectionGroup></one:Notebook></one:Notebooks>",
            cut.Xml);
        Assert.Equal(PageIdsByRegex(xml).Where(id => id != "boiler"), cut.RemovedIds);
        Assert.Equal(PruneByRegex(xml, [.. cut.RemovedIds]), cut.Xml);
    }

    [Fact]
    public void Prune_NoHit_LeavesTheRootAlone_EvenFromRoot()
    {
        var cut = SearchResultFilter.RemoveAndPrune(Fixture, _ => true);

        Assert.Equal(17, cut.RemovedIds.Count);
        var rootStart = Fixture.IndexOf("<one:Notebook ", StringComparison.Ordinal);
        var rootTagEnd = Fixture.IndexOf('>', rootStart) + 1;
        Assert.Equal(Fixture[..rootTagEnd] + Fixture[Fixture.LastIndexOf("</one:Notebook>", StringComparison.Ordinal)..], cut.Xml);
    }

    [Fact]
    public void Prune_HitInANestedGroup_KeepsTheWholeChain_CutsSiblingSectionsAndGroups()
    {
        var xml = "<one:Notebook " + Ns + " ID=\"n\">"
            + "<one:SectionGroup ID=\"g1\"><one:Section ID=\"sib\"><one:Page ID=\"x\"/></one:Section>"
            + "<one:SectionGroup ID=\"g2\"><one:Section ID=\"deep\"><one:Page ID=\"hit\"/></one:Section><one:SectionGroup ID=\"g3\"/></one:SectionGroup>"
            + "<one:SectionGroup ID=\"g4\"><one:Section ID=\"s4\"><one:Page ID=\"y\"/></one:Section></one:SectionGroup></one:SectionGroup>"
            + "<one:Section ID=\"top\"><one:Page ID=\"z\"/></one:Section></one:Notebook>";

        var cut = SearchResultFilter.RemoveAndPrune(xml, p => p.Id != "hit");

        Assert.Equal(
            "<one:Notebook " + Ns + " ID=\"n\"><one:SectionGroup ID=\"g1\"><one:SectionGroup ID=\"g2\"><one:Section ID=\"deep\"><one:Page ID=\"hit\"/></one:Section>"
            + "</one:SectionGroup></one:SectionGroup></one:Notebook>",
            cut.Xml);
        Assert.Equal(["x", "y", "z"], cut.RemovedIds);
    }

    [Fact]
    public void Prune_StartIsASection_NoHit_TheSectionRootStaysEmpty()
    {
        var xml = "<?xml version=\"1.0\"?>\n<one:Section " + Ns + " ID=\"s\" name=\"House\">\n  <one:Page ID=\"a\" name=\"a\"/>\n</one:Section>";

        var cut = SearchResultFilter.RemoveAndPrune(xml, _ => true);

        Assert.Equal("<?xml version=\"1.0\"?>\n<one:Section " + Ns + " ID=\"s\" name=\"House\">\n  \n</one:Section>", cut.Xml);
        Assert.Equal(["a"], cut.RemovedIds);

        var selfClosed = "<one:Section " + Ns + " ID=\"s\"/>";
        Assert.Same(selfClosed, SearchResultFilter.RemoveAndPrune(selfClosed, _ => true).Xml);
    }

    [Fact]
    public void Prune_WithheldSection_HoldingNoListedPage_IsCut()
    {
        // The caller removes a withheld section's pages; its element then holds none and goes too (AD-21, #310).
        var xml = "<one:Notebook " + Ns + " ID=\"n\"><one:Section ID=\"vault\" encrypted=\"true\"><one:Page ID=\"secret\"/></one:Section>"
            + "<one:Section ID=\"locked\" encrypted=\"true\" locked=\"true\"/>"
            + "<one:Section ID=\"open\"><one:Page ID=\"hit\"/></one:Section></one:Notebook>";

        var cut = SearchResultFilter.RemoveAndPrune(xml, p => p.SectionId == "vault");

        Assert.Equal("<one:Notebook " + Ns + " ID=\"n\"><one:Section ID=\"open\"><one:Page ID=\"hit\"/></one:Section></one:Notebook>", cut.Xml);
        Assert.Equal(["secret"], cut.RemovedIds);
    }

    [Fact]
    public void Prune_RecycleBin_PagesRemoved_TheGroupAndItsSectionsCut()
    {
        var cut = SearchResultFilter.RemoveAndPrune(Fixture, p => p.InRecycleBin);

        var binIds = SearchResultFilter.Pages(Fixture).Where(p => p.InRecycleBin).Select(p => p.Id).ToList();
        Assert.Equal(binIds, cut.RemovedIds);
        Assert.Equal(PruneByRegex(Fixture, binIds), cut.Xml);
        var groupStart = Fixture.IndexOf("<one:SectionGroup ", StringComparison.Ordinal);
        var groupEnd = Fixture.IndexOf("</one:SectionGroup>", StringComparison.Ordinal) + "</one:SectionGroup>".Length;
        Assert.Equal(Fixture[..groupStart] + Fixture[groupEnd..], cut.Xml);
        Assert.Equal(7, SearchResultFilter.Pages(cut.Xml).Count);
    }

    [Fact]
    public void Prune_EmptySectionsAndOpenSections_AreCut_EvenWithNoPageRemoved()
    {
        var xml = "<one:Notebooks " + Ns + "><one:Notebook ID=\"n\"><one:Section ID=\"empty\"></one:Section><one:Section ID=\"selfClosed\"/>"
            + "<one:Section ID=\"s\"><one:Page ID=\"a\"/></one:Section></one:Notebook>"
            + "<one:OpenSections><one:Section ID=\"loose\"><one:Page ID=\"b\"/></one:Section></one:OpenSections>"
            + "<one:OpenSections><one:Section ID=\"loose2\"/></one:OpenSections></one:Notebooks>";

        Assert.Equal(
            "<one:Notebooks " + Ns + "><one:Notebook ID=\"n\"><one:Section ID=\"s\"><one:Page ID=\"a\"/></one:Section></one:Notebook>"
            + "<one:OpenSections><one:Section ID=\"loose\"><one:Page ID=\"b\"/></one:Section></one:OpenSections></one:Notebooks>",
            SearchResultFilter.RemoveAndPrune(xml, _ => false).Xml);
        Assert.Equal(
            "<one:Notebooks " + Ns + "><one:Notebook ID=\"n\"><one:Section ID=\"s\"><one:Page ID=\"a\"/></one:Section></one:Notebook></one:Notebooks>",
            SearchResultFilter.RemoveAndPrune(xml, p => p.Id == "b").Xml);
    }

    [Fact]
    public void Prune_UnfiledNotesWithNoHit_IsCut_AndKeptWithOne()
    {
        var xml = "<one:Notebooks " + Ns + "><one:Notebook ID=\"n\"><one:Section ID=\"s\"><one:Page ID=\"a\"/></one:Section></one:Notebook>"
            + "<one:UnfiledNotes><one:Section ID=\"quick\"><one:Page ID=\"q\"/></one:Section></one:UnfiledNotes></one:Notebooks>";

        Assert.Equal(
            "<one:Notebooks " + Ns + "><one:Notebook ID=\"n\"><one:Section ID=\"s\"><one:Page ID=\"a\"/></one:Section></one:Notebook></one:Notebooks>",
            SearchResultFilter.RemoveAndPrune(xml, p => p.Id == "q").Xml);
        Assert.Equal(
            "<one:Notebooks " + Ns + "><one:UnfiledNotes><one:Section ID=\"quick\"><one:Page ID=\"q\"/></one:Section></one:UnfiledNotes></one:Notebooks>",
            SearchResultFilter.RemoveAndPrune(xml, p => p.Id == "a").Xml);
    }

    [Fact]
    public void Prune_NothingToCut_ReturnsTheExactInputString()
    {
        var xml = "<one:Notebook " + Ns + " ID=\"n\"><one:Section ID=\"s\"><one:Page ID=\"a\"/><one:Page ID=\"b\"/></one:Section></one:Notebook>";

        var cut = SearchResultFilter.RemoveAndPrune(xml, _ => false);

        Assert.Same(xml, cut.Xml);
        Assert.Empty(cut.RemovedIds);
    }

    [Fact]
    public void Prune_KeepsCrLfWhitespaceCommentsAndOddAttributes_ByteForByte()
    {
        var keep = "  <one:Section ID=\"keep\" name='a > b \U0001F600'>\r\n    <!-- kept -->\r\n    <one:Page\r\n      ID=\"hit\"\r\n      name=\"z\"/>\r\n"
            + "    <one:Page ID=\"miss\" name=\"w\"></one:Page>\r\n  </one:Section >\r\n";
        var xml = "<?xml version=\"1.0\"?>\r\n<one:Notebook " + Ns + " ID=\"n\">\r\n"
            + "  <!-- a <one:Section ID=\"c\"/> in a comment -->\r\n"
            + keep
            + "  <one:Section ID=\"gone\" name=\"x > y\">\r\n    <!-- cut with its section -->\r\n    <one:Page ID=\"p\" name=\"\U0001F600\"><one:Meta name=\"m\" content=\"1\"/></one:Page>\r\n  </one:Section>\r\n"
            + "</one:Notebook>\r\n";

        var cut = SearchResultFilter.RemoveAndPrune(xml, p => p.Id != "hit");

        var expectedKeep = keep.Replace("<one:Page ID=\"miss\" name=\"w\"></one:Page>", string.Empty, StringComparison.Ordinal);
        Assert.Equal(
            "<?xml version=\"1.0\"?>\r\n<one:Notebook " + Ns + " ID=\"n\">\r\n  <!-- a <one:Section ID=\"c\"/> in a comment -->\r\n" + expectedKeep + "  \r\n</one:Notebook>\r\n",
            cut.Xml);
        Assert.Equal(["miss", "p"], cut.RemovedIds);
    }

    [Fact]
    public void HierarchyCut_StillKeepsEverySection()
    {
        // get_hierarchy's AD-21 cut is not search's: its sections stay, emptied.
        var sectionIds = SearchResultFilter.Pages(Fixture).Select(p => p.SectionId).ToHashSet(StringComparer.Ordinal);

        var cut = SearchResultFilter.RemovePagesInSections(Fixture, sectionIds);

        Assert.Equal(17, cut.RemovedIds.Count);
        Assert.Equal(CutByRegex(Fixture, PageIdsByRegex(Fixture)), cut.Xml);
        Assert.Equal(Regex.Count(Fixture, "<one:Section "), Regex.Count(cut.Xml, "<one:Section "));
        Assert.Equal(Regex.Count(Fixture, "<one:SectionGroup "), Regex.Count(cut.Xml, "<one:SectionGroup "));
    }

    // --- PageText ---------------------------------------------------------------------------------------------------

    [Fact]
    public void PageText_StripsMarkup_DecodesEntities_OneLinePerT()
    {
        var xml = "<one:Page " + Ns + " ID=\"p\"><one:Title><one:OE><one:T><![CDATA[Ti<span style='x'>tle</span>]]></one:T></one:OE></one:Title>"
            + "<one:Outline><one:OEChildren><one:OE><one:T><![CDATA[a &amp; <a href=\"u\">b</a>]]></one:T></one:OE>"
            + "<one:OE><one:T><![CDATA[next]]></one:T></one:OE></one:OEChildren></one:Outline></one:Page>";

        Assert.Equal("Title\na & b\nnext", PageText.Of(xml));
    }

    [Theory]
    [InlineData("alpha beta", "Alpha", "x BETA y", true)]
    [InlineData("alpha beta", "Alpha", "x y", false)]
    [InlineData("  alpha\tbeta  ", "", "alphabeta", true)]
    [InlineData("span", "", "text", false)]
    [InlineData("", "", "", true)]
    public void PageText_EveryTerm_InNameOrText_IgnoringCase(string query, string name, string text, bool expected)
    {
        Assert.Equal(expected, PageText.ContainsAll(PageText.Terms(query), name, text));
    }

    [Fact]
    public void PageText_TermNeverMatchesAcrossTwoTs()
    {
        var xml = "<one:Page " + Ns + "><one:OE><one:T>foo</one:T></one:OE><one:OE><one:T>bar</one:T></one:OE></one:Page>";

        Assert.False(PageText.ContainsAll(PageText.Terms("foobar"), string.Empty, PageText.Of(xml)));
    }

    // --- Independent oracle -----------------------------------------------------------------------------------------

    public static List<string> PageIdsByRegex(string xml) =>
        [.. PageTag().Matches(StripComments(xml)).Select(m => m.Groups["id"].Value)];

    /// <summary>The input with each listed page's span cut out, found by regex: the self-closed tag, or start to end tag.</summary>
    public static string CutByRegex(string xml, IReadOnlyCollection<string> ids) =>
        PageSpan().Replace(xml, m => ids.Contains(m.Groups["id"].Value) && !InComment(xml, m.Index) ? string.Empty : m.Value);

    /// <summary>
    /// The oracle for <see cref="SearchResultFilter.RemoveAndPrune"/> on XML with no comment inside a container:
    /// <see cref="CutByRegex"/>, then, until nothing changes, every notebook, section group, section, open-sections or unfiled-notes
    /// element below the root that is self-closed or holds only whitespace is cut, found by regex.
    /// </summary>
    public static string PruneByRegex(string xml, IReadOnlyCollection<string> ids)
    {
        var current = CutByRegex(xml, ids);
        var rootStart = Regex.Match(current, "<[^?!]").Index;
        while (true)
        {
            var next = EmptyContainer().Replace(current, m => m.Index == rootStart ? m.Value : string.Empty);
            if (next == current)
            {
                return current;
            }

            current = next;
        }
    }

    private static string StripComments(string xml) => Regex.Replace(xml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static bool InComment(string xml, int index)
    {
        var open = xml.LastIndexOf("<!--", index, StringComparison.Ordinal);
        return open >= 0 && xml.IndexOf("-->", open, StringComparison.Ordinal) > index;
    }

    [GeneratedRegex("<one:Page\\s[^>]*?\\bID=\"(?<id>[^\"]*)\"")]
    private static partial Regex PageTag();

    [GeneratedRegex("<one:Page\\s(?:[^>\"']|\"[^\"]*\"|'[^']*')*?\\bID=\"(?<id>[^\"]*)\"(?:[^>\"']|\"[^\"]*\"|'[^']*')*?(?:/>|>.*?</one:Page\\s*>)", RegexOptions.Singleline)]
    private static partial Regex PageSpan();

    [GeneratedRegex("<one:(?<n>Notebook|SectionGroup|Section|OpenSections|UnfiledNotes)(?:\\s(?:[^>\"']|\"[^\"]*\"|'[^']*')*?)?(?:/>|>\\s*</one:\\k<n>\\s*>)")]
    private static partial Regex EmptyContainer();
}
