using System.Xml.Linq;
using OneNoteMcp.Xml;
using Xunit;
using static OneNoteMcp.Tests.PageWriteCheckTests;

namespace OneNoteMcp.Tests;

/// <summary>
/// #295: <see cref="ElementEdits"/>, update_page_elements' rebuild (spine AD-7 Element edits), over the synthetic page
/// <c>synthetic/update-page-Basic.xml</c>: a title OE (10), Outline A (20) with an OE (21) and its nested OE (22), a table OE
/// (23) holding table 24 with one row (25) of two cells (26, 28) whose OEs are 27 and 29, and an image OE (30); and Outline B
/// (40) with OEs 41 and 42. Every rebuild is also checked against step 4 (<see cref="PageWriteCheck.Validate"/>, the XSD
/// gate included).
/// </summary>
public sealed class ElementEditsTests
{
    private const string Ns = "xmlns:one=\"" + OneNoteXml.Namespace2013 + "\"";
    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    internal static string Oe(string text, string extra = "") => $"<one:OE {Ns}{extra}><one:T><![CDATA[{text}]]></one:T></one:OE>";

    internal static string Row(params string[] cells) =>
        $"<one:Row {Ns}>" + string.Concat(cells.Select(c => $"<one:Cell><one:OEChildren><one:OE><one:T><![CDATA[{c}]]></one:T></one:OE></one:OEChildren></one:Cell>")) + "</one:Row>";

    internal static ElementEdit E(ElementEditOp op, int target, string? xml = null) => new(op, G(target), xml);

    /// <summary>The read page with a second row (90: cells 91, 93 holding OEs 92, 94) after row 25.</summary>
    internal static string TwoRowPage()
    {
        var page = XDocument.Parse(Read);
        var row = page.Descendants(One + "Row").Single();
        row.AddAfterSelf(new XElement(One + "Row", new XAttribute("objectID", G(90)),
            new XElement(One + "Cell", new XAttribute("objectID", G(91)), new XElement(One + "OEChildren", new XElement(One + "OE", new XAttribute("objectID", G(92)), new XElement(One + "T", "r2c1")))),
            new XElement(One + "Cell", new XAttribute("objectID", G(93)), new XElement(One + "OEChildren", new XElement(One + "OE", new XAttribute("objectID", G(94)), new XElement(One + "T", "r2c2"))))));
        return page.ToString(SaveOptions.DisableFormatting);
    }

    private static ElementEditsResult Built(string read, params ElementEdit[] edits)
    {
        var outcome = ElementEdits.Apply(read, PageId, edits);
        Assert.Null(outcome.Problem);
        var result = outcome.Result!;
        var validation = PageWriteCheck.Validate(result.PageXml, PageId, read, result.RemovedObjectIds);
        Assert.Null(validation.Problem);
        return result;
    }

    private static ElementEditsResult Built(params ElementEdit[] edits) => Built(Read, edits);

    private static ElementEditProblem Refused(params ElementEdit[] edits) => Refused(Read, edits);

    private static ElementEditProblem Refused(string read, params ElementEdit[] edits)
    {
        var outcome = ElementEdits.Apply(read, PageId, edits);
        Assert.Null(outcome.Result);
        return outcome.Problem!;
    }

    /// <summary>The text of the element with objectID <paramref name="n"/> exactly as <paramref name="xml"/> has it, by span.</summary>
    private static string Span(string xml, int n)
    {
        var node = ElementSpans.Page(xml).Find(G(n))!;
        return xml.Substring(node.Start, node.Length);
    }

    private static List<string> Ids(string xml, string localName) =>
        [.. XDocument.Parse(xml).Descendants(One + localName).Select(e => (string?)e.Attribute("objectID") ?? (string)e.Element(One + "T")!)];

    // --- Line edits ------------------------------------------------------------------------------------------------

    [Fact]
    public void Replace_SendsOnlyItsOutline_KeepsTheNestedLines_AndEveryOtherByteAsRead()
    {
        var result = Built(E(ElementEditOp.Replace, 21, Oe("new text")));

        var sent = XDocument.Parse(result.PageXml).Root!;
        Assert.Equal([G(20)], sent.Elements(One + "Outline").Select(o => (string?)o.Attribute("objectID")));
        var oe = sent.Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(21));
        Assert.Equal("new text", oe.Element(One + "T")!.Value);
        Assert.Null(oe.Attribute("quickStyleIndex"));

        // Byte for byte: the nested OE, the table OE, the image OE and the Outline's Position as read.
        foreach (var n in new[] { 22, 23, 30 })
        {
            Assert.Contains(Span(Read, n), result.PageXml, StringComparison.Ordinal);
        }

        Assert.Equal([G(21)], result.HashTargets);
        Assert.Empty(result.RemovedObjectIds);
        Assert.Empty(result.Inserted);
        Assert.Equal([G(21)], result.AnchorIds);
    }

    [Fact]
    public void Replace_RootWithItsOwnObjectId_IsKept_AnotherIsSentObjectId()
    {
        var own = Built(E(ElementEditOp.Replace, 41, Oe("x", $" objectID=\"{G(41)}\"")));
        Assert.Single(XDocument.Parse(own.PageXml).Descendants(One + "OE"), e => (string?)e.Attribute("objectID") == G(41));

        Assert.Equal(ElementEditProblemKind.SentObjectId, Refused(E(ElementEditOp.Replace, 41, Oe("x", $" objectID=\"{G(42)}\""))).Kind);
    }

    [Fact]
    public void TwoInsertAfters_AtOneAnchor_GiveXAB_TwoInsertBefores_GiveABX()
    {
        var after = Built(E(ElementEditOp.InsertAfter, 41, Oe("A")), E(ElementEditOp.InsertAfter, 41, Oe("B")));
        Assert.Equal([G(41), "A", "B", G(42)], Ids(after.PageXml, "OE"));
        Assert.Equal(2, after.Inserted.Count);
        Assert.All(after.Inserted, Assert.NotNull);

        var before = Built(E(ElementEditOp.InsertBefore, 42, Oe("A")), E(ElementEditOp.InsertBefore, 42, Oe("B")));
        Assert.Equal([G(41), "A", "B", G(42)], Ids(before.PageXml, "OE"));
        Assert.Empty(before.HashTargets);
    }

    [Fact]
    public void Appends_ToOneOutline_LandAtTheEnd_InEditOrder()
    {
        var result = Built(E(ElementEditOp.Append, 40, Oe("A")), E(ElementEditOp.Append, 40, Oe("B")));
        Assert.Equal([G(41), G(42), "A", "B"], Ids(result.PageXml, "OE"));
    }

    [Fact]
    public void AppendToAnOeWithoutNestedLines_WrapsItInOneOEChildren_WithThePagesPrefix()
    {
        var result = Built(E(ElementEditOp.Append, 41, Oe("child")));

        var oe = XDocument.Parse(result.PageXml).Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(41));
        Assert.Equal("child", oe.Element(One + "OEChildren")!.Element(One + "OE")!.Value);
        Assert.Contains("<one:OEChildren>", result.PageXml, StringComparison.Ordinal);
    }

    [Fact]
    public void AppendToAnOeWithNestedLines_AndToACell_AddsTheLastLine()
    {
        var result = Built(E(ElementEditOp.Append, 21, Oe("nested 2")), E(ElementEditOp.Append, 26, Oe("cell line 2")));
        var page = XDocument.Parse(result.PageXml);
        Assert.Equal("nested 2", page.Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(21)).Element(One + "OEChildren")!.Elements(One + "OE").Last().Value);
        Assert.Equal("cell line 2", page.Descendants(One + "Cell").Single(e => (string?)e.Attribute("objectID") == G(26)).Descendants(One + "OE").Last().Value);
    }

    [Fact]
    public void RemoveANestedOe_DropsItsNowEmptyList_AndAnchorsOnItsParent()
    {
        var result = Built(E(ElementEditOp.Remove, 22));

        var parent = XDocument.Parse(result.PageXml).Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(21));
        Assert.Null(parent.Element(One + "OEChildren"));
        Assert.Equal([G(22)], result.RemovedObjectIds);
        Assert.Equal([G(22)], result.HashTargets);
        Assert.Equal([G(21)], result.AnchorIds);
    }

    [Fact]
    public void RemoveTheTablesOwnOe_RemovesTheTable()
    {
        var result = Built(E(ElementEditOp.Remove, 23));
        Assert.Empty(XDocument.Parse(result.PageXml).Descendants(One + "Table"));
        Assert.Equal([G(23)], result.HashTargets);
    }

    [Fact]
    public void ReplaceThenEditItsNestedLine_BothApply()
    {
        var result = Built(E(ElementEditOp.Replace, 21, Oe("outer")), E(ElementEditOp.Replace, 22, Oe("inner")));
        var page = XDocument.Parse(result.PageXml);
        Assert.Equal("inner", page.Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(22)).Element(One + "T")!.Value);
        Assert.Equal([G(21), G(22)], result.HashTargets);
    }

    [Fact]
    public void ACellEdit_IsAReplaceOfItsOe()
    {
        var result = Built(E(ElementEditOp.Replace, 27, Oe("Cell one, edited")));
        Assert.Equal("Cell one, edited", XDocument.Parse(result.PageXml).Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(27)).Value);
        Assert.Contains(Span(Read, 28), result.PageXml, StringComparison.Ordinal);
    }

    // --- Row edits -------------------------------------------------------------------------------------------------

    [Fact]
    public void AppendARow_ToTheTable_GoesLast_WithItsPosition()
    {
        var result = Built(E(ElementEditOp.Append, 24, Row("a", "b")), E(ElementEditOp.Append, 24, Row("c", "d")));

        var rows = XDocument.Parse(result.PageXml).Descendants(One + "Row").ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal("ab", rows[1].Value);
        Assert.Equal("cd", rows[2].Value);
        var position = Assert.Single(result.Inserted.Take(1))!;
        Assert.Equal(G(20), position.OutlineId);
        Assert.Equal("Row", position.Steps[^1].Name);
        Assert.Equal(1, position.Steps[^1].Index);
    }

    [Fact]
    public void InsertARow_BeforeAndAfterARow()
    {
        var result = Built(E(ElementEditOp.InsertBefore, 25, Row("first", "x")), E(ElementEditOp.InsertAfter, 25, Row("last", "y")));
        var rows = XDocument.Parse(result.PageXml).Descendants(One + "Row").ToList();
        Assert.Equal(["firstx", "Cell oneCell two", "lasty"], rows.Select(r => r.Value));
    }

    [Fact]
    public void ARowWithTheWrongNumberOfCells_IsCellCount()
    {
        var problem = Refused(E(ElementEditOp.Append, 24, Row("only one")));
        Assert.Equal(ElementEditProblemKind.CellCount, problem.Kind);
        Assert.Equal(2, problem.Expected);
        Assert.Equal(1, problem.Actual);
        Assert.Equal(0, problem.Edit);
    }

    [Fact]
    public void RemoveARow_RemovesItsCellsTopOes_AndComparesTheirHashes()
    {
        var read = TwoRowPage();
        var result = Built(read, E(ElementEditOp.Remove, 90));

        Assert.Single(XDocument.Parse(result.PageXml).Descendants(One + "Row"));
        Assert.Equal([G(92), G(94)], result.RemovedObjectIds);
        Assert.Equal([G(92), G(94)], result.HashTargets);
        Assert.Equal([G(23)], result.AnchorIds);
    }

    [Fact]
    public void RemoveTheLastRow_IsLastRow()
    {
        Assert.Equal(ElementEditProblemKind.LastRow, Refused(E(ElementEditOp.Remove, 25)).Kind);
        Assert.Equal(ElementEditProblemKind.LastRow, Refused(TwoRowPage(), E(ElementEditOp.Remove, 25), E(ElementEditOp.Remove, 90)).Kind);
    }

    [Fact]
    public void RowEditsOfTheWrongKind_AreWrongKind()
    {
        Assert.Equal(ElementEditProblemKind.WrongKind, Refused(E(ElementEditOp.InsertAfter, 25, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.WrongKind, Refused(E(ElementEditOp.InsertAfter, 41, Row("a", "b"))).Kind);
        Assert.Equal(ElementEditProblemKind.WrongKind, Refused(E(ElementEditOp.Append, 24, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.WrongKind, Refused(E(ElementEditOp.Replace, 25, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.WrongKind, Refused(E(ElementEditOp.Remove, 26)).Kind);
    }

    // --- Refusals ----------------------------------------------------------------------------------------------------

    [Fact]
    public void EmptyContainers_AreRefused()
    {
        Assert.Equal(ElementEditProblemKind.EmptyOutline, Refused(E(ElementEditOp.Remove, 41), E(ElementEditOp.Remove, 42)).Kind);
        Assert.Equal(ElementEditProblemKind.EmptyCell, Refused(E(ElementEditOp.Remove, 27)).Kind);

        // An insert in the same call keeps the box: then the last read line can go.
        Built(E(ElementEditOp.Append, 40, Oe("keeps it")), E(ElementEditOp.Remove, 41), E(ElementEditOp.Remove, 42));
    }

    [Fact]
    public void TargetProblems_AreRefused_WithTheEditsIndex()
    {
        var unknown = Refused(E(ElementEditOp.Replace, 41, Oe("x")), new ElementEdit(ElementEditOp.Remove, "{no-such-id}"));
        Assert.Equal(ElementEditProblemKind.UnknownTarget, unknown.Kind);
        Assert.Equal(1, unknown.Edit);
        Assert.Equal("{no-such-id}", unknown.ObjectId);

        Assert.Equal(ElementEditProblemKind.InTitle, Refused(E(ElementEditOp.Replace, 10, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.ReplaceTableOe, Refused(E(ElementEditOp.Replace, 23, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.TwoEdits, Refused(E(ElementEditOp.Replace, 41, Oe("x")), E(ElementEditOp.Replace, 41, Oe("y"))).Kind);
        Assert.Equal(ElementEditProblemKind.TwoEdits, Refused(E(ElementEditOp.Replace, 41, Oe("x")), E(ElementEditOp.Remove, 41)).Kind);
        Assert.Equal(ElementEditProblemKind.UnderRemoved, Refused(E(ElementEditOp.Remove, 21), E(ElementEditOp.Replace, 22, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.UnderRemoved, Refused(E(ElementEditOp.Remove, 41), E(ElementEditOp.InsertAfter, 41, Oe("x"))).Kind);
        Assert.Equal(ElementEditProblemKind.WrongKind, Refused(E(ElementEditOp.Remove, 20)).Kind);
    }

    [Fact]
    public void ShapeProblems_AreRefused_BeforeThePage()
    {
        Assert.Equal(ElementEditProblemKind.NoEdits, ElementEdits.CheckShape([])!.Kind);
        Assert.Equal(ElementEditProblemKind.MissingOp, ElementEdits.CheckShape([new ElementEdit(null, G(41), Oe("x"))])!.Kind);
        Assert.Equal(ElementEditProblemKind.MissingTarget, ElementEdits.CheckShape([new ElementEdit(ElementEditOp.Replace, null, Oe("x"))])!.Kind);
        Assert.Equal(ElementEditProblemKind.MissingXml, ElementEdits.CheckShape([E(ElementEditOp.Append, 40)])!.Kind);
        Assert.Equal(ElementEditProblemKind.XmlOnRemove, ElementEdits.CheckShape([E(ElementEditOp.Remove, 41, Oe("x"))])!.Kind);
        Assert.Equal(ElementEditProblemKind.FragmentDoctype, ElementEdits.CheckShape([E(ElementEditOp.Append, 40, "<!DOCTYPE x>" + Oe("x"))])!.Kind);
        Assert.Equal(ElementEditProblemKind.FragmentNotXml, ElementEdits.CheckShape([E(ElementEditOp.Append, 40, Oe("x") + Oe("y"))])!.Kind);
        Assert.Equal(ElementEditProblemKind.FragmentNotXml, ElementEdits.CheckShape([E(ElementEditOp.Append, 40, "<one:OE><one:T>x</one:T></one:OE>")])!.Kind);
        Assert.Equal(ElementEditProblemKind.FragmentRoot, ElementEdits.CheckShape([E(ElementEditOp.Append, 40, "<OE><T>x</T></OE>")])!.Kind);
        Assert.Equal(ElementEditProblemKind.FragmentRoot, ElementEdits.CheckShape([E(ElementEditOp.Append, 40, $"<one:Outline {Ns}/>")])!.Kind);
        Assert.Equal(ElementEditProblemKind.SentObjectId, ElementEdits.CheckShape([E(ElementEditOp.Append, 40, Oe("x", $" objectID=\"{G(99)}\""))])!.Kind);
        Assert.Equal(ElementEditProblemKind.ReplaceNestedLines, ElementEdits.CheckShape([E(ElementEditOp.Replace, 21, $"<one:OE {Ns}><one:T>x</one:T><one:OEChildren><one:OE><one:T>y</one:T></one:OE></one:OEChildren></one:OE>")])!.Kind);
        Assert.Null(ElementEdits.CheckShape([E(ElementEditOp.Append, 40, $"<x:OE xmlns:x=\"{OneNoteXml.Namespace2013}\"><x:T>other prefix</x:T></x:OE>")]));
    }

    [Fact]
    public void AFragmentWithAnotherPrefix_IsSplicedAsSent_AndStillValidates()
    {
        var fragment = $"<x:OE xmlns:x=\"{OneNoteXml.Namespace2013}\"><x:T>other prefix</x:T></x:OE>";
        var result = Built(E(ElementEditOp.InsertAfter, 41, fragment));
        Assert.Contains(fragment, result.PageXml, StringComparison.Ordinal);
    }

    // --- Read-back -------------------------------------------------------------------------------------------------

    [Fact]
    public void Locate_FindsInsertedElementsByPosition_ReplacedIds_PairTableRowAndCellIds()
    {
        var result = Built(E(ElementEditOp.Append, 24, Row("a", "b")), E(ElementEditOp.Append, 40, Oe("new")));
        var after = After(page =>
        {
            // OneNote gives the inserted row, its cells and OEs IDs, re-creates the table OE (23 to 83) and its table (24 to 84).
            page.Descendants(One + "Row").Single().AddAfterSelf(new XElement(One + "Row", new XAttribute("objectID", G(70)),
                new XElement(One + "Cell", new XAttribute("objectID", G(71)), new XElement(One + "OEChildren", new XElement(One + "OE", new XAttribute("objectID", G(72)), new XElement(One + "T", "a")))),
                new XElement(One + "Cell", new XAttribute("objectID", G(73)), new XElement(One + "OEChildren", new XElement(One + "OE", new XAttribute("objectID", G(74)), new XElement(One + "T", "b"))))));
            page.Descendants(One + "OE").Single(e => (string?)e.Attribute("objectID") == G(42)).AddAfterSelf(new XElement(One + "OE", new XAttribute("objectID", G(75)), new XElement(One + "T", "new")));
            page.Descendants().Single(e => (string?)e.Attribute("objectID") == G(23)).SetAttributeValue("objectID", G(83));
            page.Descendants().Single(e => (string?)e.Attribute("objectID") == G(24)).SetAttributeValue("objectID", G(84));
        });

        var located = ElementEdits.Locate(after, result.Inserted);
        Assert.Equal(G(70), located[0]!.ObjectId);
        Assert.Equal([G(71), G(72), G(73), G(74)], located[0]!.DescendantIds);
        Assert.Equal(G(75), located[1]!.ObjectId);
        Assert.Empty(located[1]!.DescendantIds);

        var replaced = ElementEdits.ReplacedIds(result.PageXml, after);
        Assert.Equal(G(83), replaced[G(23)]);
        Assert.Equal(G(84), replaced[G(24)]);
        Assert.Equal(2, replaced.Count);

        var ids = ElementEdits.ResultIds(after, replaced.Values, [G(70), G(75)]);
        Assert.Contains(G(20), ids);
        Assert.Contains(G(40), ids);
        Assert.Contains(G(72), ids);
        Assert.DoesNotContain(G(41), ids);
        Assert.DoesNotContain(G(21), ids);
    }

    [Fact]
    public void Locate_AnElementNotWhereItWasSent_IsNull()
    {
        var result = Built(E(ElementEditOp.Append, 40, Oe("new")));
        Assert.Null(Assert.Single(ElementEdits.Locate(Read, result.Inserted)));
    }
}
