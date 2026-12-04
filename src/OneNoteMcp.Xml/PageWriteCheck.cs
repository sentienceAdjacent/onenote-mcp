using System.Globalization;
using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>What a <c>PageWrite</c>'s step 4 refused (<see cref="PageWriteCheck.Validate"/>).</summary>
public enum PageWriteProblemKind
{
    /// <summary>The XML fails the 2013 schema gate (Q3); <see cref="PageWriteProblem.Schema"/> says where.</summary>
    InvalidXml,

    /// <summary>The root isn't a 2013 <c>one:Page</c>, or its <c>ID</c> isn't the page the call names (Q1).</summary>
    PageIdMismatch,

    /// <summary>Sent <c>objectID</c>s that step 3's read doesn't have (AD-7).</summary>
    UnknownObjectId,

    /// <summary>Sent <c>objectID</c>s on an element of another kind than the one step 3 read with that ID.</summary>
    WrongElement,

    /// <summary>Removal names that aren't an OE under a sent Outline (AD-7, Q1).</summary>
    RemovalNotAnOe,

    /// <summary>Removal names the call also sends.</summary>
    RemovalAlsoSent,

    /// <summary>OEs, or other elements with an <c>objectID</c> (a table, row or cell), sent under an Outline other than the one step 3 read them in (AD-7 as amended for 2.9 Q4).</summary>
    OeMoved,

    /// <summary>OEs step 3 read under a sent Outline that it left out and didn't name for removal (AD-7 whole Outlines).</summary>
    OeOmitted,

    /// <summary>
    /// Sent Outlines with an <c>objectID</c> that hold no OE (every line removed, backlog 51): the schema would refuse them, and
    /// the way to delete a whole Outline is <c>delete_page_content</c>. <see cref="PageWriteProblem.ObjectIds"/> are the Outlines.
    /// </summary>
    EmptyOutline,

    /// <summary>
    /// Sent OEs whose <c>one:OEChildren</c> holds no OE (every nested line removed, backlog 51): the schema would refuse
    /// them, and the empty <c>one:OEChildren</c> should be left out. <see cref="PageWriteProblem.ObjectIds"/> are the OEs
    /// that carry an <c>objectID</c>.
    /// </summary>
    EmptyOeChildren,
}

/// <summary>
/// One step-4 refusal: its kind and the <c>objectID</c>s it concerns (for <see cref="PageWriteProblemKind.OeOmitted"/>,
/// the omitted OEs), or the schema problems. The caller decides whether a message may name the IDs (AD-21).
/// </summary>
public sealed record PageWriteProblem(PageWriteProblemKind Kind, IReadOnlyList<string> ObjectIds, IReadOnlyList<SchemaProblem>? Schema = null);

/// <summary>
/// Step 4's outcome: the first problem found, or none; and the elements step 5 compares (AD-17 as amended for 2.9 Q5):
/// every sent <c>one:Outline</c> with an <c>objectID</c>, then every sent <c>one:OE</c> with an <c>objectID</c> outside
/// any sent Outline (in practice the title's OE), then every sent page-level image, ink drawing, inserted file or media file with an
/// <c>objectID</c> (backlog 5 and 34, <see cref="PageBasis.IsHashed"/>), in document order.
/// </summary>
public sealed record PageWriteValidation(PageWriteProblem? Problem, IReadOnlyList<string> HashTargets);

/// <summary>What the <c>PageWrite</c> read-back found (AD-7).</summary>
public enum ReadBackDiffKind
{
    /// <summary>
    /// An attribute sent on <see cref="ReadBackDiff.ObjectId"/> that OneNote changed or didn't apply. For a <c>style</c> present on
    /// both sides, one per CSS property that differs (backlog 60): <see cref="ReadBackDiff.Property"/> names it, with
    /// <see cref="ReadBackDiff.SentValue"/> and <see cref="ReadBackDiff.ReadValue"/> (null on the side that lacks it).
    /// </summary>
    AttributeDiffers,

    /// <summary>
    /// An OE sent as <see cref="ReadBackDiff.ObjectId"/> that came back as <see cref="ReadBackDiff.NewObjectId"/>;
    /// <see cref="ReadBackDiff.HoldsTable"/> when the sent OE and the one read back both hold a <c>one:Table</c>, which OneNote re-creates on every write of
    /// its Outline (backlog 52).
    /// </summary>
    ObjectIdChanged,

    /// <summary>A sent element with an <c>objectID</c> that isn't on the page after the write.</summary>
    Missing,

    /// <summary>A sent Outline whose OE lists came back with a different number of OEs at some level.</summary>
    OeCountDiffers,

    /// <summary>A sent Outline that came back with fewer images than were sent in it.</summary>
    ImageLost,

    /// <summary>A sent Outline that came back with fewer media files (<c>one:MediaFile</c>, such as recordings) than were sent in it.</summary>
    MediaLost,

    /// <summary>
    /// A restored page that came back with another number of top-level Outlines than were sent (backlog 61,
    /// <see cref="PageWriteCheck.CompareRestored"/>): <see cref="ReadBackDiff.SentOutlines"/> and <see cref="ReadBackDiff.OutlinesAfter"/>.
    /// </summary>
    OutlineCountDiffers,
}

/// <summary>What a <c>delete_page_content</c> target is on step 3's read (<see cref="PageWriteCheck.DeleteTarget"/>).</summary>
public enum DeleteTargetKind
{
    /// <summary>A <c>one:Outline</c> on the page: the only target v1 deletes (AD-7).</summary>
    Outline,

    /// <summary>On the page, but not a <c>one:Outline</c>: an OE, the title's OE, an image, ink, a table and so on.</summary>
    NotAnOutline,

    /// <summary>No element on the page has that <c>objectID</c>.</summary>
    Unknown,
}

/// <summary>
/// One read-back finding: IDs, attribute names and counts, never content (AD-9). For a <c>style</c> diff only, the CSS
/// property and its sent and read-back values, which come from the <c>style</c> attribute, never from page text (backlog 60).
/// A restore's findings (backlog 61, <see cref="PageWriteCheck.CompareRestored"/>) name a position instead of an
/// <c>objectID</c>, since the restored page shares no ID with what was sent: <see cref="OutlineIndex"/> (1-based, top-level
/// Outlines in document order) or <see cref="InTitle"/>, and <see cref="OeIndex"/> (1-based, the OEs of that Outline or of
/// the title in document order, nested and table-cell OEs included); <see cref="ObjectId"/> is then empty. All three are
/// null or false on an <c>update_page_content</c> read-back's findings.
/// </summary>
public sealed record ReadBackDiff(
    ReadBackDiffKind Kind,
    string ObjectId,
    string? Attribute = null,
    string? NewObjectId = null,
    int SentImages = 0,
    int ImagesAfter = 0,
    int SentMedia = 0,
    int MediaAfter = 0,
    bool HoldsTable = false,
    string? Property = null,
    string? SentValue = null,
    string? ReadValue = null,
    int? OutlineIndex = null,
    int? OeIndex = null,
    bool InTitle = false,
    int SentOutlines = 0,
    int OutlinesAfter = 0);

/// <summary>
/// The pure part of a <c>PageWrite</c> (AD-7, AD-17): step 4's checks of the sent XML against step 3's piBasic read, the
/// elements step 5 compares, and the read-back's comparison. No COM, no messages: Core turns its findings into errors
/// and warnings, and decides whether they may name IDs (AD-21).
/// <para>Whole Outlines (spike 2.2 constraints 1 and 2): <c>UpdatePageContent</c> replaces the OE list of every Outline
/// it is sent, so each sent Outline with an <c>objectID</c> must list every OE step 3 read under it, nested and
/// table-cell OEs included, unless the caller names it, or an OE above it, for removal.</para>
/// </summary>
public static class PageWriteCheck
{
    private static readonly XName Page = OneNoteXml.One + "Page";
    private static readonly XName Outline = OneNoteXml.One + "Outline";
    private static readonly XName OE = OneNoteXml.One + "OE";
    private static readonly XName OEChildren = OneNoteXml.One + "OEChildren";
    private static readonly XName HtmlBlock = OneNoteXml.One + "HTMLBlock";
    private static readonly XName Title = OneNoteXml.One + "Title";
    private static readonly XName QuickStyleDef = OneNoteXml.One + "QuickStyleDef";

    /// <summary>
    /// Step 4 for <c>UpdatePageContent</c>: an empty sent Outline or <c>one:OEChildren</c> (backlog 51); the schema gate; the root is a <c>one:Page</c> whose <c>ID</c> is
    /// <paramref name="pageId"/>; every sent <c>objectID</c> is on the page, on an element of the same kind; no element is sent
    /// under another Outline than the one it was read in; each removal names an OE under a sent Outline and isn't also
    /// sent; and every sent Outline is whole. The first failing check is the problem. Throws
    /// <see cref="OneNoteXmlException"/> only when <paramref name="readXml"/> can't be read.
    /// </summary>
    public static PageWriteValidation Validate(string sentXml, string pageId, string readXml, IReadOnlyCollection<string> removeObjectIds)
    {
        ArgumentNullException.ThrowIfNull(sentXml);
        ArgumentNullException.ThrowIfNull(readXml);
        ArgumentNullException.ThrowIfNull(removeObjectIds);

        var read = OneNoteXml.RequireRoot(OneNoteXml.Parse(readXml), "Page");
        if (EmptyContainer(sentXml, pageId, read) is { } empty)
        {
            return Refused(empty);
        }

        var schema = SchemaValidation.Problems(sentXml);
        if (schema.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.InvalidXml, [], schema));
        }

        var sent = OneNoteXml.Parse(sentXml).Root!;
        if (sent.Name != Page || !string.Equals((string?)sent.Attribute("ID"), pageId, StringComparison.Ordinal))
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.PageIdMismatch, []));
        }

        var readById = ById(read);
        var sentElements = sent.Descendants().Where(e => ObjectId(e) is not null).ToList();
        var sentIds = sentElements.Select(e => ObjectId(e)!).ToHashSet(StringComparer.Ordinal);

        var unknown = sentElements.Select(e => ObjectId(e)!).Where(id => !readById.ContainsKey(id)).Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.UnknownObjectId, unknown));
        }

        var wrong = sentElements.Where(e => readById[ObjectId(e)!].Name != e.Name).Select(e => ObjectId(e)!).Distinct(StringComparer.Ordinal).ToList();
        if (wrong.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.WrongElement, wrong));
        }

        // Before the removal checks: a moved OE that is also named for removal is a move, and its userAction says how.
        // Every sent element with an objectID but an Outline counts: an OE, a table, a row or a cell moved elsewhere.
        var moved = sentElements
            .Where(e => e.Name != Outline && !SameContainer(e, readById[ObjectId(e)!]))
            .Select(e => ObjectId(e)!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (moved.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.OeMoved, moved));
        }

        var sentOutlineIds = sent.Descendants(Outline).Select(ObjectId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var removals = removeObjectIds.Distinct(StringComparer.Ordinal).ToList();
        var notAnOe = removals
            .Where(id => !readById.TryGetValue(id, out var element)
                || element.Name != OE
                || ObjectId(element.Ancestors(Outline).FirstOrDefault()) is not { } outlineId
                || !sentOutlineIds.Contains(outlineId))
            .ToList();
        if (notAnOe.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.RemovalNotAnOe, notAnOe));
        }

        var alsoSent = removals.Where(sentIds.Contains).ToList();
        if (alsoSent.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.RemovalAlsoSent, alsoSent));
        }

        var removed = removals.ToHashSet(StringComparer.Ordinal);
        var omitted = new List<string>();
        foreach (var outline in sent.Descendants(Outline))
        {
            if (ObjectId(outline) is not { } outlineId)
            {
                continue;
            }

            var listed = outline.Descendants(OE).Select(ObjectId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var oe in readById[outlineId].Descendants(OE))
            {
                if (ObjectId(oe) is { } id
                    && !listed.Contains(id)
                    && !removed.Contains(id)
                    && !oe.Ancestors(OE).Any(a => ObjectId(a) is { } above && removed.Contains(above)))
                {
                    omitted.Add(id);
                }
            }
        }

        if (omitted.Count > 0)
        {
            return Refused(new PageWriteProblem(PageWriteProblemKind.OeOmitted, omitted.Distinct(StringComparer.Ordinal).ToList()));
        }

        var targets = sent.Descendants(Outline).Select(ObjectId).OfType<string>()
            .Concat(sent.Descendants(OE).Where(oe => !oe.Ancestors(Outline).Any()).Select(ObjectId).OfType<string>())
            .Concat(sent.Descendants().Where(e => e.Name != Outline && e.Name != OE && PageBasis.IsHashed(e)).Select(ObjectId).OfType<string>())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new PageWriteValidation(null, targets);
    }

    /// <summary>
    /// Backlog 51, before the schema gate: a sent <c>one:Outline</c> with an <c>objectID</c> that holds no OE
    /// (<see cref="PageWriteProblemKind.EmptyOutline"/>), else a sent <c>one:OE</c> with a <c>one:OEChildren</c> that holds
    /// no OE (<see cref="PageWriteProblemKind.EmptyOeChildren"/>). The schema refuses both, but its message doesn't say what
    /// to do. Only on a well-formed <c>one:Page</c> root whose <c>ID</c> is <paramref name="pageId"/>, and an empty Outline only
    /// when every empty one is an Outline in step 3's <paramref name="read"/>; anything else is left to the schema gate, as is an Outline sent
    /// without an <c>objectID</c> and an empty <c>one:OEChildren</c> directly under an Outline that holds OEs elsewhere.
    /// </summary>
    private static PageWriteProblem? EmptyContainer(string sentXml, string pageId, XElement read)
    {
        XElement sent;
        try
        {
            sent = OneNoteXml.ParseRoot(sentXml);
        }
        catch (OneNoteXmlException)
        {
            return null;
        }

        if (sent.Name != Page || !string.Equals((string?)sent.Attribute("ID"), pageId, StringComparison.Ordinal))
        {
            return null;
        }

        static bool HoldsNoOe(IEnumerable<XElement> lists) => !lists.Elements().Any(e => e.Name == OE || e.Name == HtmlBlock);

        var emptyOutlines = sent.Descendants(Outline)
            .Where(o => HoldsNoOe(o.Elements(OEChildren)))
            .Select(ObjectId)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (emptyOutlines.Count > 0)
        {
            // Only Outlines step 3 read: for any other ID, delete_page_content would fail too, so the later checks speak.
            var readOutlines = read.Descendants(Outline).Select(ObjectId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return emptyOutlines.All(readOutlines.Contains) ? new PageWriteProblem(PageWriteProblemKind.EmptyOutline, emptyOutlines) : null;
        }

        var emptyLists = sent.Descendants(OEChildren).Where(c => c.Parent?.Name == OE && HoldsNoOe([c])).ToList();
        return emptyLists.Count == 0
            ? null
            : new PageWriteProblem(
                PageWriteProblemKind.EmptyOeChildren,
                emptyLists.Select(c => ObjectId(c.Parent)).OfType<string>().Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Step 4 for <c>DeletePageContent</c> (AD-7, story 2.10): what <paramref name="objectId"/> is on step 3's piBasic read
    /// <paramref name="readXml"/>. Only a <c>one:Outline</c> may be deleted in v1; any other element with that
    /// <c>objectID</c> (an OE, the title's OE, an image, ink, a table) is <see cref="DeleteTargetKind.NotAnOutline"/>. No
    /// schema gate: nothing is sent. Throws <see cref="OneNoteXmlException"/> only when <paramref name="readXml"/> can't be
    /// read.
    /// </summary>
    public static DeleteTargetKind DeleteTarget(string readXml, string objectId)
    {
        ArgumentNullException.ThrowIfNull(readXml);
        ArgumentNullException.ThrowIfNull(objectId);
        var read = OneNoteXml.RequireRoot(OneNoteXml.Parse(readXml), "Page");
        return !ById(read).TryGetValue(objectId, out var element) ? DeleteTargetKind.Unknown
            : element.Name == Outline ? DeleteTargetKind.Outline
            : DeleteTargetKind.NotAnOutline;
    }

    /// <summary>
    /// Backlog 40 (Q1 b): true when the element <paramref name="objectId"/> of step 3's piBasic read
    /// <paramref name="readXml"/> holds a <c>one:InsertedFile</c> or <c>one:MediaFile</c> (a <c>delete_page_content</c> whose
    /// Outline does keeps a copy of the whole page's files). False when there is no such element. Throws
    /// <see cref="OneNoteXmlException"/> only when <paramref name="readXml"/> can't be read.
    /// </summary>
    public static bool HoldsFiles(string readXml, string objectId)
    {
        ArgumentNullException.ThrowIfNull(readXml);
        ArgumentNullException.ThrowIfNull(objectId);
        var read = OneNoteXml.RequireRoot(OneNoteXml.Parse(readXml), "Page");
        return ById(read).TryGetValue(objectId, out var element)
            && element.Descendants().Any(e => ImageCount.FileKind(e) is not null);
    }

    /// <summary>
    /// The <c>DeletePageContent</c> read-back (AD-7): true when <paramref name="afterXml"/>, the piBasic re-read after a
    /// successful delete, still has an element with the deleted <paramref name="objectId"/>. Throws
    /// <see cref="OneNoteXmlException"/> when <paramref name="afterXml"/> can't be read.
    /// </summary>
    public static bool StillPresent(string afterXml, string objectId)
    {
        ArgumentNullException.ThrowIfNull(afterXml);
        ArgumentNullException.ThrowIfNull(objectId);
        return ById(OneNoteXml.RequireRoot(OneNoteXml.Parse(afterXml), "Page")).ContainsKey(objectId);
    }

    /// <summary>
    /// The read-back's comparison (AD-7): <paramref name="afterXml"/> is the piBasic re-read after a successful write of
    /// <paramref name="sentXml"/>. Attributes and <c>objectID</c>s are compared, never text:
    /// <list type="bullet">
    /// <item>each sent element with an <c>objectID</c> outside a sent Outline's OE lists, by ID;</item>
    /// <item>inside each sent Outline found again, the OE lists positionally at each level (nested and table-cell lists):
    /// a sent OE whose ID came back different is <see cref="ReadBackDiffKind.ObjectIdChanged"/>, a sent OE without an ID
    /// is new and only its sent attributes are compared, and a list of another length is one
    /// <see cref="ReadBackDiffKind.OeCountDiffers"/> on the Outline, which ends its walk;</item>
    /// <item>each sent Outline found again with fewer images than were sent in it is <see cref="ReadBackDiffKind.ImageLost"/>,
    /// and with fewer media files <see cref="ReadBackDiffKind.MediaLost"/>; one the caller left out isn't reported;</item>
    /// <item>with <paramref name="readXml"/> (step 3's piBasic read), each new Outline (sent without an <c>objectID</c>),
    /// matched in document order to the Outlines after the write whose ID neither step 3 read nor the call sent, is
    /// compared the same way and reported under its new ID; when the counts differ, only the first pairs are.</item>
    /// </list>
    /// Skipped: what <see cref="ElementHash.IsExcluded"/> leaves out, and a sent OE <c>style</c> that OneNote dropped
    /// because each of its declarations equals the read-back QuickStyleDef of the OE's <c>quickStyleIndex</c>. A
    /// <c>quickStyleIndex</c> compares by the definition it names, whatever the raw values (backlog 44): when the sent XML and the
    /// read-back both define the index, it is the same when the read-back's definition has the sent one's <c>name</c> and every
    /// other attribute the sent one carries with the same value (<c>index</c> aside; font and colours ignoring case), and differs
    /// otherwise, even at an equal raw index; when either definition can't be found, the raw indexes are compared. Numbers
    /// compare by value and booleans by meaning. Throws <see cref="OneNoteXmlException"/> when either XML can't be read.
    /// </summary>
    public static IReadOnlyList<ReadBackDiff> CompareReadBack(string sentXml, string afterXml, string? readXml = null)
    {
        ArgumentNullException.ThrowIfNull(sentXml);
        ArgumentNullException.ThrowIfNull(afterXml);
        var sent = OneNoteXml.RequireRoot(OneNoteXml.Parse(sentXml), "Page");
        var after = OneNoteXml.RequireRoot(OneNoteXml.Parse(afterXml), "Page");
        var afterById = ById(after);
        var diffs = new List<ReadBackDiff>();

        foreach (var outline in sent.Descendants(Outline))
        {
            if (ObjectId(outline) is not { } outlineId)
            {
                continue;
            }

            if (!afterById.TryGetValue(outlineId, out var back) || back.Name != Outline)
            {
                diffs.Add(new ReadBackDiff(ReadBackDiffKind.Missing, outlineId));
                continue;
            }

            CompareOutline(outline, back, outlineId, sent, after, diffs);
        }

        // New Outlines (sent without an objectID), with step 3's read: matched in document order to the Outlines after the
        // write whose ID neither step 3 read nor the call sent, and compared like the others under the new ID. When the
        // counts differ, only the first pairs are compared.
        if (readXml is not null)
        {
            var readIds = ById(OneNoteXml.RequireRoot(OneNoteXml.Parse(readXml), "Page")).Keys.ToHashSet(StringComparer.Ordinal);
            var sentIds = sent.Descendants().Select(ObjectId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var newSent = sent.Descendants(Outline).Where(o => ObjectId(o) is null).ToList();
            var newAfter = after.Descendants(Outline)
                .Where(o => ObjectId(o) is { } id && !readIds.Contains(id) && !sentIds.Contains(id))
                .ToList();
            for (var i = 0; i < Math.Min(newSent.Count, newAfter.Count); i++)
            {
                CompareOutline(newSent[i], newAfter[i], ObjectId(newAfter[i])!, sent, after, diffs);
            }
        }

        foreach (var element in sent.Descendants())
        {
            if (element.Name == Outline || ObjectId(element) is not { } id || (element.Name == OE && InSentOutline(element)))
            {
                continue;
            }

            if (!afterById.TryGetValue(id, out var back) || back.Name != element.Name)
            {
                diffs.Add(new ReadBackDiff(ReadBackDiffKind.Missing, id));
                continue;
            }

            CompareAttributes(element, back, id, sent, after, diffs);
        }

        return diffs;
    }

    /// <summary>
    /// Backlog 61: a restore's read-back of its text styles. <paramref name="sentXml"/> is the XML restore finally sent (the
    /// retry's when it ran), which <see cref="RestoredPage.Build"/> stripped of every <c>objectID</c>, so the new page
    /// <paramref name="afterXml"/> shares no ID with it and everything pairs by position: the title's OEs, then the top-level
    /// Outlines in document order, and within each the OEs as <see cref="CompareReadBack"/> walks them. Only an OE's
    /// <c>style</c> and <c>quickStyleIndex</c> compare, as <see cref="CompareReadBack"/> compares them (backlog 60's
    /// declaration-by-declaration style, colours by value, OneNote's added font ignored, the quick-style exemption, and
    /// backlog 44's quick-style definitions). Findings name positions (<see cref="ReadBackDiff.OutlineIndex"/> or
    /// <see cref="ReadBackDiff.InTitle"/>, and <see cref="ReadBackDiff.OeIndex"/>), with an empty
    /// <see cref="ReadBackDiff.ObjectId"/>. An Outline (or the title) whose OEs came back in another number is one
    /// <see cref="ReadBackDiffKind.OeCountDiffers"/> and none of its OEs is reported; another number of Outlines is one
    /// <see cref="ReadBackDiffKind.OutlineCountDiffers"/>, and the Outlines pair up to the shorter count. Nothing else is
    /// compared: ink, images, files, other attributes and colours inside the text keep their own checks or none. Throws
    /// <see cref="OneNoteXmlException"/> when either XML can't be read.
    /// </summary>
    public static IReadOnlyList<ReadBackDiff> CompareRestored(string sentXml, string afterXml)
    {
        ArgumentNullException.ThrowIfNull(sentXml);
        ArgumentNullException.ThrowIfNull(afterXml);
        var sent = OneNoteXml.RequireRoot(OneNoteXml.Parse(sentXml), "Page");
        var after = OneNoteXml.RequireRoot(OneNoteXml.Parse(afterXml), "Page");
        var diffs = new List<ReadBackDiff>();

        if (sent.Element(Title) is { } sentTitle)
        {
            var backTitle = after.Element(Title);
            CompareRestoredLines(sentTitle, [sentTitle.Elements(OE).ToList()], [backTitle?.Elements(OE).ToList() ?? []], null, sent, after, diffs);
        }

        var sentOutlines = sent.Elements(Outline).ToList();
        var backOutlines = after.Elements(Outline).ToList();
        if (sentOutlines.Count != backOutlines.Count)
        {
            diffs.Add(new ReadBackDiff(ReadBackDiffKind.OutlineCountDiffers, string.Empty, SentOutlines: sentOutlines.Count, OutlinesAfter: backOutlines.Count));
        }

        for (var i = 0; i < Math.Min(sentOutlines.Count, backOutlines.Count); i++)
        {
            CompareRestoredLines(sentOutlines[i], ChildLists(sentOutlines[i]), ChildLists(backOutlines[i]), i + 1, sent, after, diffs);
        }

        return diffs;
    }

    /// <summary>The OE attributes <see cref="CompareRestored"/> compares.</summary>
    private static readonly HashSet<string> RestoredStyleAttributes = new(StringComparer.Ordinal) { "style", "quickStyleIndex" };

    /// <summary>
    /// One title (<paramref name="outlineIndex"/> null) or Outline of a restore: its OEs' styles by position, or, when its OEs
    /// came back in another number, one <see cref="ReadBackDiffKind.OeCountDiffers"/> instead of anything found in it.
    /// </summary>
    private static void CompareRestoredLines(XElement sentOwner, List<List<XElement>> sentLists, List<List<XElement>> backLists, int? outlineIndex, XElement sentRoot, XElement afterRoot, List<ReadBackDiff> diffs)
    {
        var positions = sentOwner.Descendants(OE).Select((oe, i) => (oe, i)).ToDictionary(p => p.oe, p => p.i + 1);
        var found = new List<ReadBackDiff>();
        var same = Walk(sentLists, backLists, (sentOe, backOe) =>
        {
            var pair = new List<ReadBackDiff>();
            CompareAttributes(sentOe, backOe, string.Empty, sentRoot, afterRoot, pair, RestoredStyleAttributes);
            found.AddRange(pair.Select(d => d with { OutlineIndex = outlineIndex, InTitle = outlineIndex is null, OeIndex = positions[sentOe] }));
        });

        diffs.AddRange(same
            ? found
            : [new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, string.Empty, OutlineIndex: outlineIndex, InTitle: outlineIndex is null)]);
    }

    private static PageWriteValidation Refused(PageWriteProblem problem) => new(problem, []);

    private static string? ObjectId(XElement? element) => (string?)element?.Attribute("objectID") is { Length: > 0 } id ? id : null;

    /// <summary>Every element with an <c>objectID</c>, keyed by it; when an ID repeats, the first in document order keeps it.</summary>
    private static Dictionary<string, XElement> ById(XElement root)
    {
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in root.Descendants())
        {
            if (ObjectId(element) is { } id)
            {
                byId.TryAdd(id, element);
            }
        }

        return byId;
    }

    /// <summary>True when the element sits in the same container in both reads: the same Outline (by ID), the title, or the page.</summary>
    private static bool SameContainer(XElement sentOe, XElement readOe)
    {
        var (sentKind, sentId) = Container(sentOe);
        var (readKind, readId) = Container(readOe);
        return sentKind == readKind && (sentKind != Outline || (sentId is not null && string.Equals(sentId, readId, StringComparison.Ordinal)));
    }

    private static (XName Kind, string? Id) Container(XElement oe)
    {
        foreach (var ancestor in oe.Ancestors())
        {
            if (ancestor.Name == Outline || ancestor.Name == Title)
            {
                return (ancestor.Name, ObjectId(ancestor));
            }
        }

        return (Page, null);
    }

    private static bool InSentOutline(XElement oe) => ObjectId(oe.Ancestors(Outline).FirstOrDefault()) is not null;

    /// <summary>
    /// The OE lists directly under <paramref name="owner"/> (an Outline or an OE), in document order: each
    /// <c>one:OEChildren</c> whose nearest Outline-or-OE ancestor is the owner, so an OE's own children and its table
    /// cells' lists, but not lists inside its child OEs.
    /// </summary>
    private static List<List<XElement>> ChildLists(XElement owner) =>
        owner.Descendants(OEChildren)
            .Where(list => list.Ancestors().First(a => a.Name == OE || a.Name == Outline) == owner)
            .Select(list => list.Elements(OE).ToList())
            .ToList();

    /// <summary>One sent Outline against its read-back: its attributes, its OE lists positionally, its images and its media files.</summary>
    private static void CompareOutline(XElement outline, XElement back, string reportId, XElement sentRoot, XElement afterRoot, List<ReadBackDiff> diffs)
    {
        CompareAttributes(outline, back, reportId, sentRoot, afterRoot, diffs);
        if (!Walk(ChildLists(outline), ChildLists(back), (sentOe, backOe) => CompareOe(sentOe, backOe, sentRoot, afterRoot, diffs)))
        {
            diffs.Add(new ReadBackDiff(ReadBackDiffKind.OeCountDiffers, reportId));
        }

        var sentImages = ImageCount.Count(outline);
        var imagesAfter = ImageCount.Count(back);
        if (imagesAfter < sentImages)
        {
            diffs.Add(new ReadBackDiff(ReadBackDiffKind.ImageLost, reportId, SentImages: sentImages, ImagesAfter: imagesAfter));
        }

        var sentMedia = ImageCount.CountMedia(outline);
        var mediaAfter = ImageCount.CountMedia(back);
        if (mediaAfter < sentMedia)
        {
            diffs.Add(new ReadBackDiff(ReadBackDiffKind.MediaLost, reportId, SentMedia: sentMedia, MediaAfter: mediaAfter));
        }
    }

    /// <summary>One OE pair of a sent Outline and its read-back: a changed <c>objectID</c>, then its attributes.</summary>
    private static void CompareOe(XElement sentOe, XElement backOe, XElement sentRoot, XElement afterRoot, List<ReadBackDiff> diffs)
    {
        var sentId = ObjectId(sentOe);
        var backId = ObjectId(backOe);
        if (sentId is not null && !string.Equals(sentId, backId, StringComparison.Ordinal))
        {
            diffs.Add(new ReadBackDiff(ReadBackDiffKind.ObjectIdChanged, sentId, NewObjectId: backId, HoldsTable: sentOe.Element(OneNoteXml.One + "Table") is not null && backOe.Element(OneNoteXml.One + "Table") is not null));
        }

        CompareAttributes(sentOe, backOe, backId ?? sentId ?? string.Empty, sentRoot, afterRoot, diffs);
    }

    /// <summary>
    /// Walks paired OE lists positionally, calling <paramref name="visit"/> on each pair before its children; false at the
    /// first level whose list count or OE count differs.
    /// </summary>
    private static bool Walk(List<List<XElement>> sentLists, List<List<XElement>> backLists, Action<XElement, XElement> visit)
    {
        if (sentLists.Count != backLists.Count)
        {
            return false;
        }

        for (var i = 0; i < sentLists.Count; i++)
        {
            var sentList = sentLists[i];
            var backList = backLists[i];
            if (sentList.Count != backList.Count)
            {
                return false;
            }

            for (var j = 0; j < sentList.Count; j++)
            {
                visit(sentList[j], backList[j]);
                if (!Walk(ChildLists(sentList[j]), ChildLists(backList[j]), visit))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Each attribute sent on <paramref name="sent"/> against <paramref name="back"/>, reported under <paramref name="reportId"/>;
    /// with <paramref name="only"/>, only the attributes it names.
    /// </summary>
    private static void CompareAttributes(XElement sent, XElement back, string reportId, XElement sentRoot, XElement afterRoot, List<ReadBackDiff> diffs, IReadOnlySet<string>? only = null)
    {
        foreach (var attribute in sent.Attributes())
        {
            if (attribute.IsNamespaceDeclaration
                || attribute.Name.Namespace != XNamespace.None
                || attribute.Name.LocalName == "objectID"
                || ElementHash.IsExcluded(attribute)
                || (only is not null && !only.Contains(attribute.Name.LocalName)))
            {
                continue;
            }

            var name = attribute.Name.LocalName;
            var backValue = (string?)back.Attribute(name);
            if (backValue is null)
            {
                if (name == "style" && sent.Name == OE && StyleIsItsQuickStyle(attribute.Value, sent, back, afterRoot))
                {
                    continue;
                }

                diffs.Add(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, reportId, name));
            }
            else if (name == "style")
            {
                CompareStyles(attribute.Value, backValue, reportId, diffs);
            }
            else if (name == "quickStyleIndex"
                ? !SameQuickStyle(attribute.Value, backValue, sentRoot, afterRoot)
                : !SameValue(attribute.Value, backValue))
            {
                diffs.Add(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, reportId, name));
            }
        }
    }

    /// <summary>
    /// Backlog 60 (Phill, 2026-12-03, Q1–Q4): a <c>style</c> read back compares declaration by declaration, by
    /// <see cref="CssStyle.SameValue"/> (colours by value, so <c>#FF0000</c> is <c>red</c>), the last of a property listed twice
    /// winning. One diff per property that differs: sent and not read back, read back with another value, or read back and not
    /// sent, except <see cref="FilledInByOneNote"/>. A style that doesn't parse compares as raw text, one diff with no property.
    /// </summary>
    private static void CompareStyles(string sentStyle, string backStyle, string reportId, List<ReadBackDiff> diffs)
    {
        if (CssStyle.Parse(sentStyle) is not { } sent || CssStyle.Parse(backStyle) is not { } back)
        {
            if (!SameValue(sentStyle, backStyle))
            {
                diffs.Add(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, reportId, "style"));
            }

            return;
        }

        var backValues = back.ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);
        foreach (var (property, sentValue) in sent)
        {
            var readValue = backValues.GetValueOrDefault(property);
            if (readValue is null || !CssStyle.SameValue(sentValue, readValue))
            {
                diffs.Add(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, reportId, "style", Property: property, SentValue: sentValue, ReadValue: readValue));
            }
        }

        var sentProperties = sent.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (property, readValue) in back)
        {
            if (!sentProperties.Contains(property) && !FilledInByOneNote.Contains(property))
            {
                diffs.Add(new ReadBackDiff(ReadBackDiffKind.AttributeDiffers, reportId, "style", Property: property, ReadValue: readValue));
            }
        }
    }

    /// <summary>
    /// The <c>style</c> properties OneNote adds to every styled OE it writes (its default font, measured 2026-12-03), so one
    /// only in the read-back isn't reported (backlog 60, Q1).
    /// </summary>
    private static readonly HashSet<string> FilledInByOneNote = new(StringComparer.Ordinal) { "font-family", "font-size" };

    private static bool SameValue(string sent, string back)
    {
        if (string.Equals(sent, back, StringComparison.Ordinal))
        {
            return true;
        }

        if (Number(sent) is { } a && Number(back) is { } b)
        {
            return a == b;
        }

        return Boolean(sent) is { } x && Boolean(back) is { } y && x == y;
    }

    /// <summary>
    /// Backlog 44: OneNote renumbers QuickStyleDef indexes on a write, so a <c>quickStyleIndex</c> compares by the definition it
    /// names, whatever the raw values. When the sent XML's definition at <paramref name="sentIndex"/> and the read-back's at
    /// <paramref name="backIndex"/> both exist, they are the same style when the read-back one has every attribute the sent one
    /// carries (<c>index</c> aside), <c>name</c> included, with a <see cref="SameValue"/> value (<c>font</c> ignoring case, and
    /// <c>fontColor</c> and <c>highlightColor</c> by <see cref="CssStyle.SameColour"/>, as <see cref="StyleIsItsQuickStyle"/> compares them). Attributes only the read-back
    /// definition has are ignored: OneNote may fill them in; one it lacks has its XSD default. When either can't be found, the raw indexes compare by
    /// <see cref="SameValue"/>.
    /// </summary>
    private static bool SameQuickStyle(string sentIndex, string backIndex, XElement sentRoot, XElement afterRoot)
    {
        if (QuickStyleDefAt(sentRoot, sentIndex) is not { } sentDef || QuickStyleDefAt(afterRoot, backIndex) is not { } backDef)
        {
            return SameValue(sentIndex, backIndex);
        }

        foreach (var attribute in sentDef.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None || attribute.Name.LocalName == "index")
            {
                continue;
            }

            var attributeName = attribute.Name.LocalName;
            if (((string?)backDef.Attribute(attributeName) ?? QuickStyleDefDefaults.GetValueOrDefault(attributeName)) is not { } backValue
                || !(SameValue(attribute.Value, backValue)
                    || (attributeName is "fontColor" or "highlightColor" && CssStyle.SameColour(attribute.Value, backValue))
                    || (attributeName == "font" && string.Equals(attribute.Value, backValue, StringComparison.OrdinalIgnoreCase))))
            {
                return false;
            }
        }

        return sentDef.Attribute("name") is not null;
    }

    /// <summary>
    /// The QuickStyleDef attribute defaults the 2013 XSD declares (<c>OneNoteApplication_2013.xsd</c>, l.889–900): OneNote leaves
    /// out an attribute at its default, so a read-back definition without one has that value.
    /// </summary>
    private static readonly Dictionary<string, string> QuickStyleDefDefaults = new(StringComparer.Ordinal)
    {
        ["fontColor"] = "automatic",
        ["highlightColor"] = "automatic",
        ["bold"] = "false",
        ["italic"] = "false",
        ["underline"] = "false",
        ["strikethrough"] = "false",
        ["superscript"] = "false",
        ["subscript"] = "false",
        ["spaceBefore"] = "0",
        ["spaceAfter"] = "0",
    };

    /// <summary>The root's first QuickStyleDef whose <c>index</c> equals <paramref name="index"/> by <see cref="SameValue"/>, if any.</summary>
    private static XElement? QuickStyleDefAt(XElement root, string index) =>
        root.Elements(QuickStyleDef).FirstOrDefault(d => SameValue((string?)d.Attribute("index") ?? string.Empty, index));

    private static double? Number(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool? Boolean(string value) => value switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => null,
    };

    /// <summary>
    /// AD-7's <c>side-local-style-duplicate</c> exemption: OneNote drops an OE <c>style</c> equal to its QuickStyleDef. True
    /// when every declaration is <c>font-family</c>, <c>font-size</c> (in pt) or <c>color</c> and equals the read-back
    /// QuickStyleDef for the OE's <c>quickStyleIndex</c> (its read-back value, else the sent one).
    /// </summary>
    private static bool StyleIsItsQuickStyle(string style, XElement sentOe, XElement backOe, XElement afterRoot)
    {
        var index = (string?)backOe.Attribute("quickStyleIndex") ?? (string?)sentOe.Attribute("quickStyleIndex");
        if (index is null
            || QuickStyleDefAt(afterRoot, index) is not { } definition)
        {
            return false;
        }

        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                return false;
            }

            var property = declaration[..colon].Trim();
            var value = declaration[(colon + 1)..].Trim();
            var matches = property switch
            {
                "font-family" => string.Equals(value.Trim('\'', '"'), (string?)definition.Attribute("font"), StringComparison.OrdinalIgnoreCase),
                "font-size" => value.EndsWith("pt", StringComparison.Ordinal)
                    && Number(value[..^2].Trim()) is { } size
                    && Number((string?)definition.Attribute("fontSize") ?? string.Empty) is { } defined
                    && size == defined,
                "color" => (string?)definition.Attribute("fontColor") is { } fontColor && CssStyle.SameColour(value, fontColor),
                _ => false,
            };
            if (!matches)
            {
                return false;
            }
        }

        return true;
    }
}
