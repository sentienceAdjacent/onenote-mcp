using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 2.9: <see cref="PageWriteCheck"/> (AD-7 step 4, AD-17's step-5 targets, the read-back comparison) and the
/// content-free schema gate (<see cref="SchemaValidation.Problems"/>, Q3), over the synthetic page
/// <c>synthetic/update-page-Basic.xml</c>: a title OE (10), Outline A (20) with an OE (21) and its nested OE (22), a
/// table OE (23) whose cells hold OEs 27 and 29, and an image OE (30); and Outline B (40) with OEs 41 and 42.
/// </summary>
public sealed class PageWriteCheckTests
{
    internal const string PageId = "{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000001}";
    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    internal static string Read => FakeGateway.ReadFixture("synthetic/update-page-Basic.xml");

    internal static string G(int n) => $"{{5E900000-0000-4000-8000-000000000001}}{{{n}}}{{B0}}";

    /// <summary>A partial page holding <paramref name="body"/>, with <paramref name="pageId"/> (this page by default).</summary>
    internal static string Sent(string body, string? pageId = null) =>
        $"<?xml version=\"1.0\"?><one:Page xmlns:one=\"{OneNoteXml.Namespace2013}\" ID=\"{pageId ?? PageId}\">{body}</one:Page>";

    /// <summary>An element of the read page, by objectID, as a detached copy that keeps its prefix.</summary>
    internal static XElement Element(int n) => new(XDocument.Parse(Read).Descendants().Single(e => (string?)e.Attribute("objectID") == G(n)));

    internal static string Text(XElement element) =>
        element.ToString(SaveOptions.DisableFormatting).Replace(" xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"", string.Empty, StringComparison.Ordinal);

    /// <summary>Outline <paramref name="n"/> as read, changed by <paramref name="edit"/>.</summary>
    internal static string OutlineAsRead(int n, Action<XElement>? edit = null)
    {
        var outline = Element(n);
        edit?.Invoke(outline);
        return Text(outline);
    }

    internal static void Drop(XElement root, int n) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(n)).Remove();

    private static PageWriteValidation Check(string body, params int[] remove) =>
        PageWriteCheck.Validate(Sent(body), PageId, Read, [.. remove.Select(G)]);

    // --- Step 4 ------------------------------------------------------------------------------------------------------

    [Fact]
    public void WholeOutlineAsRead_IsValid_AndItsHashIsTheTarget()
    {
        var result = Check(OutlineAsRead(20));

        Assert.Null(result.Problem);
        Assert.Equal([G(20)], result.HashTargets);
    }

    [Fact]
    public void TitleOe_IsATarget_AfterTheOutlines()
    {
        var result = Check(Text(new XElement(One + "Title", Element(10))) + OutlineAsRead(40));

        Assert.Null(result.Problem);
        Assert.Equal([G(40), G(10)], result.HashTargets);
    }

    [Fact]
    public void NewOutlineWithoutIds_IsValid_WithNoTargets()
    {
        var result = Check("<one:Outline><one:OEChildren><one:OE><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>");

        Assert.Null(result.Problem);
        Assert.Empty(result.HashTargets);
    }

    [Theory]
    [InlineData(22)] // nested
    [InlineData(27)] // in a table cell
    [InlineData(30)] // the image OE
    public void AnOeLeftOut_IsOeOmitted(int omitted)
    {
        // Replaced by a new OE, so the list stays schema-valid (an OEChildren can't be empty).
        var result = Check(OutlineAsRead(20, o => o.Descendants().Single(e => (string?)e.Attribute("objectID") == G(omitted))
            .ReplaceWith(new XElement(One + "OE", new XElement(One + "T", "new")))));

        Assert.Equal(PageWriteProblemKind.OeOmitted, result.Problem!.Kind);
        Assert.Equal([G(omitted)], result.Problem.ObjectIds);
    }

    [Fact]
    public void AnOeLeftOut_AndNamedForRemoval_IsValid()
    {
        Assert.Null(Check(OutlineAsRead(40, o => Drop(o, 42)), 42).Problem);
    }

    [Fact]
    public void RemovingAnOe_RemovesItsNestedOesToo()
    {
        Assert.Null(Check(OutlineAsRead(20, o => Drop(o, 21)), 21).Problem);
    }

    [Fact]
    public void RemovingTheNestedOeOnly_StillNeedsItsParent()
    {
        var result = Check(OutlineAsRead(20, o => Drop(o, 21)), 22);

        Assert.Equal(PageWriteProblemKind.OeOmitted, result.Problem!.Kind);
        Assert.Equal([G(21)], result.Problem.ObjectIds);
    }

    [Theory]
    [InlineData(41)] // an OE of an Outline this call doesn't send
    [InlineData(20)] // an Outline, not an OE
    [InlineData(99)] // not on the page
    public void ARemovalThatIsntAnOeUnderASentOutline_IsRemovalNotAnOe(int removal)
    {
        var result = Check(OutlineAsRead(20), removal);

        Assert.Equal(PageWriteProblemKind.RemovalNotAnOe, result.Problem!.Kind);
        Assert.Equal([G(removal)], result.Problem.ObjectIds);
    }

    [Fact]
    public void ARemovalThatIsAlsoSent_IsRemovalAlsoSent()
    {
        var result = Check(OutlineAsRead(40), 41);

        Assert.Equal(PageWriteProblemKind.RemovalAlsoSent, result.Problem!.Kind);
        Assert.Equal([G(41)], result.Problem.ObjectIds);
    }

    // --- Backlog 51: empty Outlines and OE lists, before the schema gate ---------------------------------------------

    [Fact]
    public void AnOutlineWhoseOnlyOesAreRemoved_WithAnEmptyList_IsEmptyOutline()
    {
        var result = Check(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.RemoveNodes()), 41, 42);

        Assert.Equal(PageWriteProblemKind.EmptyOutline, result.Problem!.Kind);
        Assert.Equal([G(40)], result.Problem.ObjectIds);
        Assert.Null(result.Problem.Schema);
    }

    [Fact]
    public void AnOutlineWithEveryOeRemoved_AndNoList_IsEmptyOutline()
    {
        var result = Check(OutlineAsRead(20, o => o.Element(One + "OEChildren")!.Remove()), 21, 23, 30);

        Assert.Equal(PageWriteProblemKind.EmptyOutline, result.Problem!.Kind);
        Assert.Equal([G(20)], result.Problem.ObjectIds);
    }

    [Fact]
    public void SomeOesRemoved_StillPasses()
    {
        Assert.Null(Check(OutlineAsRead(20, o => { Drop(o, 23); Drop(o, 30); }), 23, 30).Problem);
    }

    [Fact]
    public void AnOeWithAnEmptyNestedList_IsEmptyOeChildren()
    {
        var result = Check(OutlineAsRead(20, o => Drop(o, 22)), 22);

        Assert.Equal(PageWriteProblemKind.EmptyOeChildren, result.Problem!.Kind);
        Assert.Equal([G(21)], result.Problem.ObjectIds);
    }

    [Fact]
    public void AnOeSentWithoutItsNestedList_AndTheNestedOeRemoved_IsValid()
    {
        Assert.Null(Check(OutlineAsRead(20, o => Element21(o).Element(One + "OEChildren")!.Remove()), 22).Problem);
    }

    [Theory]
    [InlineData("<one:Outline><one:OEChildren /></one:Outline>")] // a new Outline: the schema gate, as before
    [InlineData("<one:Outline />")]
    public void ANewEmptyOutline_IsStillInvalidXml(string body)
    {
        var result = Check(body);

        Assert.Equal(PageWriteProblemKind.InvalidXml, result.Problem!.Kind);
        Assert.NotEmpty(result.Problem.Schema!);
    }

    [Fact]
    public void XmlThatIsntWellFormed_IsStillInvalidXml()
    {
        var result = PageWriteCheck.Validate(Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.RemoveNodes())) + "<", PageId, Read, [G(41), G(42)]);

        Assert.Equal(PageWriteProblemKind.InvalidXml, result.Problem!.Kind);
    }

    [Fact]
    public void AnEmptyOutline_OnAnotherPageId_IsLeftToTheLaterChecks()
    {
        var result = PageWriteCheck.Validate(Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.RemoveNodes()), G(1)), PageId, Read, [G(41), G(42)]);

        Assert.NotEqual(PageWriteProblemKind.EmptyOutline, result.Problem!.Kind);
    }

    [Fact]
    public void AnEmptyOutline_NotOnThePage_IsLeftToTheLaterChecks()
    {
        var result = Check(OutlineAsRead(40, o => { o.SetAttributeValue("objectID", G(77)); o.Element(One + "OEChildren")!.RemoveNodes(); }));

        Assert.Equal(PageWriteProblemKind.InvalidXml, result.Problem!.Kind);
    }

    private static XElement Element21(XElement outline) => outline.Descendants().Single(e => (string?)e.Attribute("objectID") == G(21));

    [Fact]
    public void AnUnknownObjectId_IsUnknownObjectId()
    {
        var result = Check(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("objectID", G(77))));

        Assert.Equal(PageWriteProblemKind.UnknownObjectId, result.Problem!.Kind);
        Assert.Equal([G(77)], result.Problem.ObjectIds);
    }

    [Fact]
    public void AnObjectIdOnAnotherKindOfElement_IsWrongElement()
    {
        var result = Check($"<one:Outline objectID=\"{G(41)}\"><one:OEChildren><one:OE><one:T>x</one:T></one:OE></one:OEChildren></one:Outline>");

        Assert.Equal(PageWriteProblemKind.WrongElement, result.Problem!.Kind);
    }

    [Theory]
    [InlineData("{5E900000-0000-4000-8000-000000000001}{1}{E1900000000000000000000000000000000000000002}")]
    public void ARootIdThatIsntThePage_IsPageIdMismatch(string otherPage)
    {
        var result = PageWriteCheck.Validate(Sent(OutlineAsRead(40), otherPage), PageId, Read, []);

        Assert.Equal(PageWriteProblemKind.PageIdMismatch, result.Problem!.Kind);
    }

    [Fact]
    public void ARootThatIsntAPage_IsPageIdMismatch()
    {
        var section = $"<one:Section xmlns:one=\"{OneNoteXml.Namespace2013}\" name=\"S\" ID=\"{PageId}\" />";

        Assert.Equal(PageWriteProblemKind.PageIdMismatch, PageWriteCheck.Validate(section, PageId, Read, []).Problem!.Kind);
    }

    [Fact]
    public void AnOeSentUnderAnotherOutline_IsOeMoved()
    {
        // Outline A whole, plus B's first OE moved into it (Q4).
        var result = Check(OutlineAsRead(20, o => o.Element(One + "OEChildren")!.Add(Element(41))));

        Assert.Equal(PageWriteProblemKind.OeMoved, result.Problem!.Kind);
        Assert.Equal([G(41)], result.Problem.ObjectIds);
    }

    [Fact]
    public void AnExistingOeSentInANewOutline_IsOeMoved()
    {
        var result = Check(Text(new XElement(One + "Outline", new XElement(One + "OEChildren", Element(42)))));

        Assert.Equal(PageWriteProblemKind.OeMoved, result.Problem!.Kind);
        Assert.Equal([G(42)], result.Problem.ObjectIds);
    }

    [Fact]
    public void AnExistingTableSentInANewOutline_IsOeMoved()
    {
        // Not only OEs: a table (and its rows, cells and cell OEs) moved out of Outline A is a move too.
        var result = Check(Text(new XElement(One + "Outline", new XElement(One + "OEChildren", new XElement(One + "OE", Element(24))))));

        Assert.Equal(PageWriteProblemKind.OeMoved, result.Problem!.Kind);
        Assert.Contains(G(24), result.Problem.ObjectIds);
    }

    [Fact]
    public void TheTitleOeSentInAnOutline_IsOeMoved()
    {
        var result = Check(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.Add(Element(10))));

        Assert.Equal(PageWriteProblemKind.OeMoved, result.Problem!.Kind);
    }

    // --- The schema gate (Q3) -------------------------------------------------------------------------------------------

    [Fact]
    public void SchemaGate_NamesLinePositionAndElement_NeverTheValue()
    {
        var result = Check("<one:Outline><one:OEChildren><one:OE objectID=\"secret-value\"><one:T>x</one:T></one:OE></one:OEChildren></one:Outline>");

        Assert.Equal(PageWriteProblemKind.InvalidXml, result.Problem!.Kind);
        var problem = Assert.Single(result.Problem.Schema!);
        Assert.Equal("OE", problem.Element);
        Assert.Equal("one:OE", problem.DisplayName);
        Assert.True(problem.Line > 0 && problem.Position > 0);
        Assert.DoesNotContain("secret", problem.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaGate_AnElementTheSchemaForbids_IsNamed()
    {
        var problems = SchemaValidation.Problems(Sent("<one:Outline><one:Bogus /></one:Outline>"));

        Assert.Contains(problems, p => p.Element is "Bogus" or "Outline");
    }

    [Fact]
    public void SchemaGate_NotWellFormed_IsOneProblemWithNoElement()
    {
        var problem = Assert.Single(SchemaValidation.Problems($"<one:Page xmlns:one=\"{OneNoteXml.Namespace2013}\"><one:Outline>"));

        Assert.Null(problem.Element);
        Assert.True(problem.Line > 0);
    }

    [Fact]
    public void SchemaGate_WrongNamespace_IsOneProblemNamingTheRoot()
    {
        var problem = Assert.Single(SchemaValidation.Problems("<one:Page xmlns:one=\"http://schemas.microsoft.com/office/onenote/2010/onenote\" />"));

        Assert.Equal("Page", problem.Element);
        Assert.False(problem.In2013);
        Assert.Equal("Page (not in the OneNote 2013 namespace)", problem.DisplayName);
    }

    [Fact]
    public void SchemaGate_TheReadPage_AndPartialUpdates_Pass()
    {
        Assert.Empty(SchemaValidation.Problems(Read));
        Assert.Empty(SchemaValidation.Problems(Sent(OutlineAsRead(20))));
        Assert.Empty(SchemaValidation.Problems(Sent("<one:Title><one:OE><one:T>t</one:T></one:OE></one:Title>")));
    }

    // --- Read-back --------------------------------------------------------------------------------------------------

    /// <summary>The read page changed by <paramref name="edit"/>: what OneNote "kept".</summary>
    internal static string After(Action<XElement> edit)
    {
        var page = XDocument.Parse(Read);
        edit(page.Root!);
        return page.ToString();
    }

    [Fact]
    public void ReadBack_ThePageAsSent_HasNoDiffs()
    {
        Assert.Empty(PageWriteCheck.CompareReadBack(Sent(OutlineAsRead(20) + Text(new XElement(One + "Title", Element(10)))), Read));
    }

    [Fact]
    public void ReadBack_ExcludedAttributes_AreSkipped()
    {
        // lastModifiedTime is bumped on every OE of a resent Outline (spike 2.2 constraint 5); an unlocked width is OneNote's own.
        var after = After(p =>
        {
            foreach (var e in p.Descendants().Where(e => e.Attribute("lastModifiedTime") is not null))
            {
                e.SetAttributeValue("lastModifiedTime", "2026-11-12T01:00:00.000Z");
            }

            p.Descendants(One + "Column").First().SetAttributeValue("width", "37.11");
        });

        Assert.Empty(PageWriteCheck.CompareReadBack(Sent(OutlineAsRead(20)), after));
    }

    [Fact]
    public void ReadBack_AnIgnoredQuickStyleIndex_IsAttributeDiffers()
    {
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("quickStyleIndex", "0")));

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(sent, Read));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "quickStyleIndex"), diff);
    }

    [Fact]
    public void ReadBack_AnOeRecreatedUnderANewId_IsObjectIdChanged()
    {
        var after = After(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).SetAttributeValue("objectID", G(91)));

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(Sent(OutlineAsRead(40)), after));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.ObjectIdChanged, G(41), NewObjectId: G(91)), diff);
    }

    [Fact]
    public void ReadBack_AnOeHoldingATableRecreated_IsObjectIdChanged_HoldingATable()
    {
        // Backlog 52: the flag that lets Core say the new ID is expected.
        static void Tabled(XElement oe)
        {
            oe.Elements(One + "T").Remove();
            oe.Add(new XElement(One + "Table", new XElement(One + "Row", new XElement(One + "Cell", new XElement(One + "OEChildren", new XElement(One + "OE", new XElement(One + "T", "a1")))))));
        }

        XElement Oe41(XElement root) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
        var sent = Sent(OutlineAsRead(40, o => Tabled(Oe41(o))));
        var after = After(p =>
        {
            Tabled(Oe41(p));
            Oe41(p).SetAttributeValue("objectID", G(91));
        });

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(sent, after));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.ObjectIdChanged, G(41), NewObjectId: G(91), HoldsTable: true), diff);
    }

    [Fact]
    public void ReadBack_ACapturedTablePage_WithItsTableOeRecreated_IsFlaggedAsHoldingATable()
    {
        // Backlog 52, on captured XML: resent as read, the table's OE comes back under a new ID; nothing else differs.
        const string tableOe = "{AE691800-35B4-42ED-BD13-D1D755E8254B}{34}{B0}";
        const string newOe = "{AE691800-35B4-42ED-BD13-D1D755E8254B}{99}{B0}";
        var read = FakeGateway.ReadFixture("mcp-test/page/table-Basic.xml");
        var page = XDocument.Parse(read).Root!;
        var sent = $"<one:Page xmlns:one=\"{One.NamespaceName}\" ID=\"{(string)page.Attribute("ID")!}\">{page.Element(One + "Outline")}</one:Page>";
        var after = read.Replace(tableOe, newOe, StringComparison.Ordinal);

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(sent, after));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.ObjectIdChanged, tableOe, NewObjectId: newOe, HoldsTable: true), diff);
    }

    [Fact]
    public void ReadBack_AnOeThatLostItsTable_IsNotFlaggedAsHoldingOne()
    {
        // Backlog 52: the expected-change text needs the table on both sides.
        XElement Oe41(XElement root) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
        var sent = Sent(OutlineAsRead(40, o =>
        {
            Oe41(o).Elements(One + "T").Remove();
            Oe41(o).Add(new XElement(One + "Table", new XElement(One + "Row", new XElement(One + "Cell", new XElement(One + "OEChildren", new XElement(One + "OE", new XElement(One + "T", "a1")))))));
        }));
        var after = After(p => Oe41(p).SetAttributeValue("objectID", G(91)));

        var diffs = PageWriteCheck.CompareReadBack(sent, after);

        Assert.Contains(new ReadBackDiff(ReadBackDiffKind.ObjectIdChanged, G(41), NewObjectId: G(91)), diffs);
    }

    [Fact]
    public void ReadBack_ANewOe_ComparesOnlyItsSentAttributes_Positionally()
    {
        var sent = Sent(OutlineAsRead(40, o => o.Element(One + "OEChildren")!.Add(
            new XElement(One + "OE", new XAttribute("alignment", "right"), new XElement(One + "T", "new")))));
        var after = After(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(40)).Element(One + "OEChildren")!.Add(
            new XElement(One + "OE", new XAttribute("objectID", G(93)), new XAttribute("alignment", "left"), new XAttribute("quickStyleIndex", "1"), new XElement(One + "T", "new"))));

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(sent, after));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(93), "alignment"), diff);
    }

    [Fact]
    public void ReadBack_AnOeCountThatDiffers_IsOneOeCountDiffersOnTheOutline()
    {
        var after = After(p => Drop(p, 42));

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(Sent(OutlineAsRead(40)), after));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, G(40)), diff);
    }

    [Fact]
    public void ReadBack_AnImageGoneFromASentOutline_IsImageLost()
    {
        var after = After(p => p.Descendants(One + "Image").Single().ReplaceWith(new XElement(One + "T", "no image")));

        var diff = Assert.Single(PageWriteCheck.CompareReadBack(Sent(OutlineAsRead(20)), after));

        Assert.Equal(new ReadBackDiff(ReadBackDiffKind.ImageLost, G(20), SentImages: 1, ImagesAfter: 0), diff);
    }

    [Fact]
    public void ReadBack_ASentOutlineThatIsGone_IsMissing()
    {
        var after = After(p => Drop(p, 40));

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.Missing, G(40))], PageWriteCheck.CompareReadBack(Sent(OutlineAsRead(40)), after));
    }

    [Fact]
    public void ReadBack_AStyleEqualToItsQuickStyleDef_DroppedByOneNote_IsExempt()
    {
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("style", "font-family:Calibri;font-size:11.0pt;color:automatic")));

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, Read));
    }

    [Theory]
    [InlineData("font-family:Calibri;font-size:12.0pt")]
    [InlineData("font-family:Arial")]
    [InlineData("font-family:Calibri;font-weight:bold")]
    public void ReadBack_AStyleThatIsntItsQuickStyleDef_DroppedByOneNote_IsAttributeDiffers(string style)
    {
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("style", style)));

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style")], PageWriteCheck.CompareReadBack(sent, Read));
    }

    [Fact]
    public void ReadBack_NumbersAndBooleans_CompareByValue()
    {
        var sent = Sent(OutlineAsRead(20, o => o.Descendants(One + "Table").Single().SetAttributeValue("bordersVisible", "1")));

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, Read));
    }

    // --- style compares declaration by declaration, colours by value (backlog 60) ---------------------------------------

    /// <summary>OE 41 sent with <paramref name="sentStyle"/> and read back with <paramref name="readStyle"/>: the read-back's diffs.</summary>
    private static IReadOnlyList<ReadBackDiff> StyleReadBack(string sentStyle, string readStyle)
    {
        static XElement Oe41(XElement root) => root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
        var sent = Sent(OutlineAsRead(40, o => Oe41(o).SetAttributeValue("style", sentStyle)));
        var after = After(p => Oe41(p).SetAttributeValue("style", readStyle));
        return PageWriteCheck.CompareReadBack(sent, after);
    }

    [Theory]
    [InlineData("color:#FF0000", "color:red")]
    [InlineData("color:#000000", "color:black")]
    [InlineData("color:#ffffff", "color:white")]
    [InlineData("color:#538135; font-weight:bold", "font-weight:bold;color:#538135")]
    [InlineData("color:#538135", "font-family:Aptos;font-size:11.0pt;color:#538135")]
    [InlineData("color:red;color:#538135", "color:#538135")]
    [InlineData("font-size:11pt", "font-size:11.0pt")]
    [InlineData("color:automatic", "color:Automatic")]
    [InlineData("COLOR:#F00", "color:rgb(255, 0, 0)")]
    public void ReadBack_AStyleOneNoteOnlyRewrote_IsNotReported(string sent, string read)
    {
        Assert.Empty(StyleReadBack(sent, read));
    }

    [Fact]
    public void ReadBack_AChangedColour_IsOneDiff_NamingThePropertyAndBothValues()
    {
        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style", Property: "color", SentValue: "#538135", ReadValue: "#7BB955")],
            StyleReadBack("color:#538135", "color:#7BB955"));
    }

    [Fact]
    public void ReadBack_ADeclarationOnlyInTheReadBack_OtherThanTheFont_IsReported()
    {
        // Q1: OneNote's default font is ignored; any other added property is reported.
        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style", Property: "font-weight", ReadValue: "bold")],
            StyleReadBack("color:#538135", "color:#538135;font-weight:bold"));
    }

    [Fact]
    public void ReadBack_ADeclarationOnlyInWhatWasSent_IsReported()
    {
        // Q2.
        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style", Property: "font-weight", SentValue: "bold")],
            StyleReadBack("color:#538135;font-weight:bold", "color:#538135"));
    }

    [Fact]
    public void ReadBack_SeveralPropertiesThatDiffer_AreOneDiffEach()
    {
        Assert.Equal(
            [
                new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style", Property: "color", SentValue: "#538135", ReadValue: "#7BB955"),
                new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style", Property: "font-size", SentValue: "14pt", ReadValue: "11.0pt"),
            ],
            StyleReadBack("color:#538135;font-size:14pt", "font-family:Aptos;font-size:11.0pt;color:#7BB955"));
    }

    [Fact]
    public void ReadBack_AStyleThatDoesntParse_ComparesAsText_WithNoProperty()
    {
        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(41), "style")], StyleReadBack("color", "color:red"));
    }

    [Fact]
    public void ReadBack_AStyleColourDroppedAsItsQuickStyleDefsNamedColour_IsExempt()
    {
        // side-local-style-duplicate, with the definition's colour by name.
        var sent = Sent(OutlineAsRead(40, o => o.Descendants(One + "OE").First().SetAttributeValue("style", "color:#FF0000")));
        var after = After(p => p.Elements(One + "QuickStyleDef").Single(d => (string?)d.Attribute("index") == "1").SetAttributeValue("fontColor", "red"));

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_AQuickStyleDefWhoseColourCameBackByName_IsTheSameStyle()
    {
        var sent = StyledPage(Def(1, "p").Replace("fontColor=\"automatic\"", "fontColor=\"#FF0000\"", StringComparison.Ordinal), 1);
        var after = StyledPage(Def(2, "p").Replace("fontColor=\"automatic\"", "fontColor=\"red\"", StringComparison.Ordinal), 2);

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_AQuickStyleDefWhoseColourChanged_IsAttributeDiffers()
    {
        var sent = StyledPage(Def(1, "p").Replace("fontColor=\"automatic\"", "fontColor=\"#FF0000\"", StringComparison.Ordinal), 1);
        var after = StyledPage(Def(2, "p").Replace("fontColor=\"automatic\"", "fontColor=\"blue\"", StringComparison.Ordinal), 2);

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(71), "quickStyleIndex")], PageWriteCheck.CompareReadBack(sent, after));
    }

    // --- quickStyleIndex compares by the definition it names (backlog 44) ---------------------------------------------

    /// <summary>A QuickStyleDef: <paramref name="index"/>, <paramref name="name"/>, and the font (Aptos unless given).</summary>
    private static string Def(int index, string name, string font = "Aptos") =>
        $"<one:QuickStyleDef index=\"{index}\" name=\"{name}\" fontColor=\"automatic\" highlightColor=\"automatic\" font=\"{font}\" fontSize=\"11.0\" />";

    /// <summary>A page with <paramref name="defs"/> and Outline 70 whose OEs 71, 72, … use <paramref name="indexes"/> in order.</summary>
    private static string StyledPage(string defs, params int[] indexes) =>
        Sent(defs + "<one:Outline objectID=\"" + G(70) + "\"><one:OEChildren>"
            + string.Concat(indexes.Select((index, i) => $"<one:OE objectID=\"{G(71 + i)}\" quickStyleIndex=\"{index}\"><one:T>line</one:T></one:OE>"))
            + "</one:OEChildren></one:Outline>");

    [Fact]
    public void ReadBack_NewStylesRenumbered_AreNotReported()
    {
        var sent = StyledPage(Def(1, "h1") + Def(3, "p"), 1, 3);
        var after = StyledPage(Def(1, "p") + Def(2, "h1"), 2, 1);

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_ExistingStylesRenumbered_AreNotReported()
    {
        string[] names = ["PageTitle", "p", "h1", "h2", "h3", "h4", "cite", "code", "blockquote", "h5"];
        var sentDefs = string.Concat(names.Select((name, i) => Def(i, name)));
        var sentIndexes = Enumerable.Range(0, names.Length).ToArray();

        // OneNote's new order: the names reversed, so every OE's index moves and keeps its name.
        var afterDefs = string.Concat(names.Reverse().Select((name, i) => Def(i, name)));
        var afterIndexes = sentIndexes.Select(i => names.Length - 1 - i).ToArray();

        Assert.Empty(PageWriteCheck.CompareReadBack(StyledPage(sentDefs, sentIndexes), StyledPage(afterDefs, afterIndexes)));
    }

    [Fact]
    public void ReadBack_AStyleChangeOneNoteDidntApply_IsAttributeDiffers()
    {
        // Sent on cite's index; read back still on code's.
        var sent = StyledPage(Def(0, "p") + Def(1, "cite") + Def(2, "code"), 1);
        var after = StyledPage(Def(0, "p") + Def(2, "cite") + Def(3, "code"), 3);

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(71), "quickStyleIndex")], PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_TheSameNameWithOtherAttributes_IsAttributeDiffers()
    {
        // The caller's own p (Consolas) mapped to the page's plain p (Aptos): the style sent wasn't kept.
        var sent = StyledPage(Def(5, "p", "Consolas"), 5);
        var after = StyledPage(Def(1, "p") + Def(2, "p", "Consolas"), 1);

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(71), "quickStyleIndex")], PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_AttributesOnlyTheReadBackDefinitionHas_AreIgnored()
    {
        var sent = StyledPage("<one:QuickStyleDef index=\"4\" name=\"h1\" font=\"Aptos\" fontSize=\"16\" />", 4);
        var after = StyledPage(Def(0, "p") + "<one:QuickStyleDef index=\"1\" name=\"h1\" fontColor=\"#1F3864\" font=\"Aptos\" fontSize=\"16.0\" spaceBefore=\"0.0\" />", 1);

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
    }

    [Theory]
    [InlineData(false, true)] // the sent XML doesn't define it
    [InlineData(true, false)] // the read-back doesn't
    public void ReadBack_ADefinitionThatIsMissing_ComparesTheRawIndex(bool sentDefines, bool afterDefines)
    {
        var sent = StyledPage(sentDefines ? Def(3, "p") : string.Empty, 3);
        var after = StyledPage(afterDefines ? Def(1, "p") : Def(0, "h1"), 1);

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(71), "quickStyleIndex")], PageWriteCheck.CompareReadBack(sent, after));
        Assert.Empty(PageWriteCheck.CompareReadBack(StyledPage(sentDefines ? Def(1, "p") : string.Empty, 1), after));
    }

    [Fact]
    public void ReadBack_AStyleChangeRenumberedOntoTheSameIndex_IsAttributeDiffers()
    {
        // Sent on cite's index 1; OneNote ignored the change and renumbered, so the OE, still on code, reads back at 1 too.
        var sent = StyledPage(Def(0, "p") + Def(1, "cite") + Def(2, "code"), 1);
        var after = StyledPage(Def(0, "p") + Def(1, "code") + Def(2, "cite"), 1);

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(71), "quickStyleIndex")], PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_ADefinitionsFontAndColoursInAnotherCase_AreTheSameStyle()
    {
        var sent = StyledPage("<one:QuickStyleDef index=\"3\" name=\"p\" fontColor=\"#1f3864\" highlightColor=\"Automatic\" font=\"aptos\" fontSize=\"11.0\" />", 3);
        var after = StyledPage("<one:QuickStyleDef index=\"1\" name=\"p\" fontColor=\"#1F3864\" highlightColor=\"automatic\" font=\"Aptos\" fontSize=\"11\" />", 1);

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_SentDefaultsTheReadBackDefinitionLeavesOut_AreTheSameStyle()
    {
        var sent = StyledPage("<one:QuickStyleDef index=\"3\" name=\"p\" highlightColor=\"automatic\" bold=\"false\" font=\"Aptos\" fontSize=\"11.0\" />", 3);
        var after = StyledPage("<one:QuickStyleDef index=\"1\" name=\"p\" font=\"Aptos\" fontSize=\"11.0\" />", 1);

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_ASentNonDefaultTheReadBackDefinitionLeavesOut_IsAttributeDiffers()
    {
        var sent = StyledPage("<one:QuickStyleDef index=\"3\" name=\"p\" bold=\"true\" font=\"Aptos\" fontSize=\"11.0\" />", 3);
        var after = StyledPage("<one:QuickStyleDef index=\"1\" name=\"p\" font=\"Aptos\" fontSize=\"11.0\" />", 1);

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(71), "quickStyleIndex")], PageWriteCheck.CompareReadBack(sent, after));
    }

    [Fact]
    public void ReadBack_TheSameIndexAndDefinition_IsNotReported()
    {
        var page = StyledPage(Def(0, "p") + Def(1, "h1"), 0, 1);

        Assert.Empty(PageWriteCheck.CompareReadBack(page, page));
    }

    /// <summary>The read page plus one new Outline <c>60</c> holding OE <c>61</c> with <paramref name="oeContent"/>: what a new Outline reads back as.</summary>
    private static string AfterWithNewOutline(params object[] oeContent) => After(p => p.Add(
        new XElement(One + "Outline", new XAttribute("objectID", G(60)), new XElement(One + "OEChildren",
            new XElement(One + "OE", new XAttribute("objectID", G(61)), oeContent)))));

    [Fact]
    public void ReadBack_ANewOutlineWhoseImageIsGone_IsImageLost_UnderItsNewId()
    {
        var sent = Sent("<one:Outline><one:OEChildren><one:OE><one:Image><one:Size width=\"10.0\" height=\"10.0\" /><one:Data>AAAA</one:Data></one:Image></one:OE></one:OEChildren></one:Outline>");
        var after = AfterWithNewOutline(new XElement(One + "T", "no image"));

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.ImageLost, G(60), SentImages: 1, ImagesAfter: 0)], PageWriteCheck.CompareReadBack(sent, after, Read));
    }

    [Fact]
    public void ReadBack_ANewOeInANewOutline_WithAnIgnoredAttribute_IsAttributeDiffers()
    {
        var sent = Sent("<one:Outline><one:OEChildren><one:OE alignment=\"right\"><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>");
        var after = AfterWithNewOutline(new XAttribute("alignment", "left"), new XElement(One + "T", "new"));

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(61), "alignment")], PageWriteCheck.CompareReadBack(sent, after, Read));
    }

    [Fact]
    public void ReadBack_NewOutlines_AreComparedOnlyWithStep3sRead_AndOnlyTheFirstPairs()
    {
        var sent = Sent(
            "<one:Outline><one:OEChildren><one:OE alignment=\"right\"><one:T>new</one:T></one:OE></one:OEChildren></one:Outline>"
            + "<one:Outline><one:OEChildren><one:OE alignment=\"right\"><one:T>second</one:T></one:OE></one:OEChildren></one:Outline>");
        var after = AfterWithNewOutline(new XAttribute("alignment", "left"), new XElement(One + "T", "new"));

        Assert.Empty(PageWriteCheck.CompareReadBack(sent, after));
        Assert.Single(PageWriteCheck.CompareReadBack(sent, after, Read));
    }

    [Fact]
    public void ReadBack_TheTitleOe_IsComparedById()
    {
        var title = new XElement(One + "Title", Element(10));
        title.Element(One + "OE")!.SetAttributeValue("alignment", "center");

        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, G(10), "alignment")],
            PageWriteCheck.CompareReadBack(Sent(Text(title)), Read));
    }

    // --- delete_page_content (story 2.10) ---------------------------------------------------------------------------

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    public void DeleteTarget_AnOutline_IsOutline(int n) =>
        Assert.Equal(DeleteTargetKind.Outline, PageWriteCheck.DeleteTarget(Read, G(n)));

    [Theory]
    [InlineData(10)] // the title's OE
    [InlineData(21)] // an OE
    [InlineData(24)] // a table
    [InlineData(26)] // a cell
    [InlineData(27)] // an OE in a cell
    public void DeleteTarget_AnythingElseOnThePage_IsNotAnOutline(int n) =>
        Assert.Equal(DeleteTargetKind.NotAnOutline, PageWriteCheck.DeleteTarget(Read, G(n)));

    [Fact]
    public void DeleteTarget_AnImageOrInkWithAnObjectId_IsNotAnOutline()
    {
        var page = After(p => p.Descendants(One + "Image").Single().SetAttributeValue("objectID", G(90)));

        Assert.Equal(DeleteTargetKind.NotAnOutline, PageWriteCheck.DeleteTarget(page, G(90)));
    }

    [Theory]
    [InlineData("{5E900000-0000-4000-8000-000000000001}{99}{B0}")]
    [InlineData(PageId)] // the page's own ID is an ID attribute, not an objectID
    public void DeleteTarget_NotOnThePage_IsUnknown(string id) =>
        Assert.Equal(DeleteTargetKind.Unknown, PageWriteCheck.DeleteTarget(Read, id));

    [Fact]
    public void DeleteTarget_AnUnreadablePage_Throws() =>
        Assert.Throws<OneNoteXmlException>(() => PageWriteCheck.DeleteTarget("<not xml", G(20)));

    [Fact]
    public void StillPresent_IsTrueOnlyWhileTheOutlineIsOnThePage()
    {
        Assert.True(PageWriteCheck.StillPresent(Read, G(40)));
        Assert.False(PageWriteCheck.StillPresent(After(p => Drop(p, 40)), G(40)));
        Assert.True(PageWriteCheck.StillPresent(After(p => Drop(p, 40)), G(20)));
    }

    // --- A restore's styles, by position (backlog 61) ------------------------------------------------------------------

    /// <summary>The read page changed by <paramref name="edit"/>, as restore sends it: every objectID stripped.</summary>
    private static string Restored(Action<XElement>? edit = null) => RestoredPage.Build(After(edit ?? (_ => { })), PageId, _ => false).Xml;

    private static void Style(XElement root, int n, string? style) =>
        root.Descendants().Single(e => (string?)e.Attribute("objectID") == G(n)).SetAttributeValue("style", style);

    [Fact]
    public void Restored_ThePageAsSent_HasNoDiffs()
    {
        var sent = Restored(p => Style(p, 41, "color:#538135"));

        Assert.Empty(PageWriteCheck.CompareRestored(sent, sent));
    }

    [Fact]
    public void Restored_AChangedColour_IsOneDiff_NamingItsPosition()
    {
        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, string.Empty, "style", Property: "color", SentValue: "#538135", ReadValue: "#7BB955", OutlineIndex: 2, OeIndex: 1)],
            PageWriteCheck.CompareRestored(Restored(p => Style(p, 41, "color:#538135")), Restored(p => Style(p, 41, "color:#7BB955"))));
    }

    [Theory]
    [InlineData(22, 2)] // nested
    [InlineData(27, 4)] // the first table cell
    [InlineData(29, 5)] // the second
    public void Restored_ALinesPosition_CountsEveryOeOfItsOutline_InDocumentOrder(int oe, int line)
    {
        var diff = Assert.Single(PageWriteCheck.CompareRestored(Restored(p => Style(p, oe, "color:#538135")), Restored(p => Style(p, oe, "color:#7BB955"))));

        Assert.Equal((1, line, false), (diff.OutlineIndex, diff.OeIndex, diff.InTitle));
    }

    [Fact]
    public void Restored_TheTitlesOe_IsCompared_AndNamedAsTheTitle()
    {
        var diff = Assert.Single(PageWriteCheck.CompareRestored(Restored(p => Style(p, 10, "color:#538135")), Restored(p => Style(p, 10, "color:#7BB955"))));

        Assert.Equal((null, 1, true), (diff.OutlineIndex, diff.OeIndex, diff.InTitle));
    }

    [Theory]
    [InlineData("color:#538135", "font-family:Aptos;font-size:11.0pt;color:#538135")] // OneNote's font, added
    [InlineData("color:#FF0000", "color:red")] // by value (backlog 60)
    [InlineData("font-family:Calibri;font-size:11pt", null)] // equal to quickStyleIndex 1, dropped
    public void Restored_AStyleOneNoteOnlyRewroteOrDropped_IsNotReported(string sent, string? read)
    {
        Assert.Empty(PageWriteCheck.CompareRestored(Restored(p => Style(p, 41, sent)), Restored(p => Style(p, 41, read))));
    }

    [Fact]
    public void Restored_AQuickStyleThatNamesAnotherDefinition_IsReported()
    {
        var after = Restored(p => p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41)).SetAttributeValue("quickStyleIndex", "0"));

        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, string.Empty, "quickStyleIndex", OutlineIndex: 2, OeIndex: 1)],
            PageWriteCheck.CompareRestored(Restored(), after));
    }

    [Fact]
    public void Restored_OtherAttributesImagesAndText_AreNotCompared()
    {
        var after = Restored(p =>
        {
            var oe = p.Descendants().Single(e => (string?)e.Attribute("objectID") == G(41));
            oe.SetAttributeValue("alignment", "right");
            oe.Element(One + "T")!.ReplaceNodes(new XCData("<span style='color:#7BB955'>changed</span>"));
            p.Descendants(One + "Image").Remove();
        });

        Assert.Empty(PageWriteCheck.CompareRestored(Restored(), after));
    }

    [Fact]
    public void Restored_AnOutlineWithAnotherOeCount_IsOneDiff_AndNoneOfItsOes()
    {
        var sent = Restored(p => Style(p, 41, "color:#538135"));
        var after = Restored(p =>
        {
            Style(p, 41, "color:#7BB955");
            Drop(p, 42);
        });

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, string.Empty, OutlineIndex: 2)], PageWriteCheck.CompareRestored(sent, after));
    }

    [Fact]
    public void Restored_ANestedOeCountThatDiffers_DropsWhatWasFoundEarlierInThatOutline()
    {
        var sent = Restored(p => Style(p, 21, "color:#538135"));
        var after = Restored(p =>
        {
            Style(p, 21, "color:#7BB955");
            Drop(p, 29);
        });

        Assert.Equal([new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, string.Empty, OutlineIndex: 1)], PageWriteCheck.CompareRestored(sent, after));
    }

    [Fact]
    public void Restored_AnotherOutlineCount_IsOneDiff_AndTheOutlinesPairUpToTheShorterCount()
    {
        var sent = Restored(p => Style(p, 21, "color:#538135"));
        var after = Restored(p =>
        {
            Style(p, 21, "color:#7BB955");
            Drop(p, 40);
        });

        Assert.Equal(
            [
                new ReadBackDiff(ReadBackDiffKind.OutlineCountDiffers, string.Empty, SentOutlines: 2, OutlinesAfter: 1),
                new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, string.Empty, "style", Property: "color", SentValue: "#538135", ReadValue: "#7BB955", OutlineIndex: 1, OeIndex: 1),
            ],
            PageWriteCheck.CompareRestored(sent, after));
    }

    [Fact]
    public void Restored_ATitleThatDidntComeBack_IsAnOeCountDiff()
    {
        Assert.Equal(
            [new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, string.Empty, InTitle: true)],
            PageWriteCheck.CompareRestored(Restored(), Restored(p => p.Element(One + "Title")!.Remove())));
    }

    [Fact]
    public void Restored_XmlThatIsntAPage_Throws()
    {
        Assert.Throws<OneNoteXmlException>(() => PageWriteCheck.CompareRestored(Restored(), "not xml"));
    }
}
