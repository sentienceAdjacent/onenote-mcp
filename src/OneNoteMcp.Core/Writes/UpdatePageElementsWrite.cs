using System.Globalization;
using System.Runtime.Versioning;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// <c>update_page_elements</c> as a <see cref="PageXmlWrite"/> (spine AD-7 Element edits, AD-17; #295). The caller names
/// elements by <c>objectID</c>; <see cref="ElementEdits"/> applies the edits in order to a read of the page and rebuilds
/// each touched Outline from it by text span, and only those Outlines are sent, through every other step
/// <c>update_page_content</c> takes.
/// <list type="bullet">
/// <item>Step 1: the edits' shape (<see cref="ElementEdits.CheckShape"/>), then, since every edit names an <c>objectID</c>,
/// <see cref="ErrorCode.ReadNotGranted"/> in a protected section with no read grant, before the page is read (AD-21). The
/// HTML, path and link checks run on the page rebuilt from step 1's read, so only the edits count as new.</item>
/// <item>Step 4: the rebuild from step 3's read, then <see cref="PageWriteCheck.Validate"/> and the rest, as for
/// <c>update_page_content</c>.</item>
/// <item>Step 5 (AD-17): only the basis hash of each element replaced or removed is compared; one the basis lacks is
/// <see cref="ErrorCode.InvalidArgument"/>. The date isn't compared: one that differs from step 3's gives <c>dateMoved</c>.
/// Step 3's date always goes to COM; a <c>pageHash</c> is ignored; an insert-only call with no basis gives no warning
/// (#295 plan D4).</item>
/// <item>Read-back: the result's basis carries only the elements the write changed or created, their ancestors and the
/// elements re-created under new IDs; <see cref="NewObjectIds"/> and <see cref="ReplacedObjectIds"/> are set.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UpdatePageElementsWrite : PageXmlWrite
{
    /// <summary>The tool's name, recorded in the journal entry.</summary>
    public const string OperationName = "update_page_elements";

    public const string ShapeUserAction =
        "Send edits as an array of {op, target, xml}: op is replace, insertBefore, insertAfter, append or remove; target is an objectID "
        + "from get_page_content; xml (every op but remove) is one one:OE or one:Row element that declares the OneNote 2013 namespace "
        + "itself, such as <one:OE xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\">...</one:OE>.";

    public const string FragmentUserAction =
        "Each edit's xml must be one well-formed one:OE or one:Row element, with no DOCTYPE, that declares the OneNote 2013 namespace "
        + "(xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\") on its root; a replace's root may not rebind a prefix the page uses.";

    public const string SentObjectIdUserAction =
        "Send new content without objectID attributes: only a replace's root may carry its target's objectID. OneNote can't move an element; "
        + "to move one, remove it and insert a copy without objectIDs.";

    public const string ReplaceNestedLinesUserAction =
        "A replace keeps the OE's nested lines as they are: send the OE without one:OEChildren, and add nested lines with append on that OE.";

    public const string UnknownTargetUserAction =
        "Re-read the page (get_page_content) and use objectIDs from it. Elements this call inserts have no ID yet, so later edits in the same call can't name them.";

    public const string WrongKindUserAction =
        "replace takes an OE (with an OE); insertBefore and insertAfter take an OE (with an OE) or a row (with a row); append takes an "
        + "Outline, an OE or a cell (with an OE) or a table (with a row); remove takes an OE or a row.";

    public const string InTitleUserAction =
        "The page title can't be edited with update_page_elements: change it with update_page_content.";

    public const string ReplaceTableOeUserAction =
        "The OE that holds a table can't be replaced: edit the table's rows and cells, or remove that OE (which removes the table) and insert a new one.";

    public const string TwoEditsUserAction =
        "Name each element in at most one replace or remove: put the whole change in one replace, or just remove it.";

    public const string UnderRemovedUserAction =
        "An edit can't name an element an earlier edit in the call removed, or anything inside it: drop that edit, or reorder the edits.";

    public const string EmptyOutlineUserAction =
        "An Outline can't be empty, so update_page_elements can't remove its last OE. To delete the whole box, call delete_page_content with "
        + "the Outline's objectID and the read's meta.basis; to keep it, insert or append another OE in the same call, in an edit before the remove.";

    public const string EmptyCellUserAction =
        "A table cell can't be empty: replace its last line with an empty line (an OE with an empty one:T) instead of removing it.";

    public const string LastRowUserAction =
        "A table needs at least one row: to delete the table, remove the OE that holds the one:Table.";

    public const string CellCountUserAction =
        "Send a new row with one one:Cell per column of its table, each holding a one:OEChildren with at least one OE.";

    public const string MissingHashUserAction =
        "Pass the hash of every element a replace or remove names: read it (get_page_content, or read_result with expand on a large page) and "
        + "send its meta.basis.elementHashes entry, keyed by the objectID, in basis.elementHashes.";

    /// <summary>
    /// The userAction of an <see cref="ErrorCode.InvalidXml"/> OneNote itself gave (backlog 50): the server built the XML, so the
    /// caller fixes the edits (spine AD-9's page-write notes).
    /// </summary>
    public const string RefusedByOneNoteUserAction =
        "OneNote refused the XML built from these edits. Nothing was written, but OneNote may have moved the page's lastModifiedTime even so. "
        + "Re-read the page (get_page_content), fix the edits (their xml) on what it holds now, and send them with the new meta.basis.";

    public const string SchemaUserAction =
        "The page XML the server built from these edits doesn't fit the OneNote 2013 schema at the places named, so one edit's xml doesn't fit where it goes. "
        + "Check each xml against get_page_content's XML for that kind of element: an OE holds its content (one:T, one:Table, one:Image ...) before any one:OEChildren, and a row's every one:Cell holds a one:OEChildren with at least one OE.";

    public const string NotFoundUserAction =
        "Re-read the page (get_page_content) to see where OneNote put the new element and what ID it has.";

    private readonly IReadOnlyList<ElementEdit> edits;
    private readonly PageWriteBasis? basis;
    private ElementEditsResult? built;

    public UpdatePageElementsWrite(
        PageWriteServices services,
        string correlationId,
        string pageId,
        IReadOnlyList<ElementEdit>? edits,
        PageWriteBasis? basis,
        DateTimeOffset callStart)
        : base(services, correlationId, OperationName, pageId, callStart)
    {
        this.edits = edits ?? [];
        this.basis = basis;
    }

    /// <summary>One entry per inserting edit, in edit order, once the read-back ran: null when the element wasn't found.</summary>
    public IReadOnlyList<NewObjectIdEntry?>? NewObjectIds { get; private set; }

    /// <summary>The elements OneNote re-created under a new ID at the same position, old to new, once the read-back ran (#295 plan D3).</summary>
    public IReadOnlyDictionary<string, string>? ReplacedObjectIds { get; private set; }

    protected override bool BuildsFromRead => true;

    protected override string OneNoteRefusedUserAction => RefusedByOneNoteUserAction;

    protected override string BasisUserAction => MissingHashUserAction;

    protected override IReadOnlyCollection<string> RemovedObjectIds => built?.RemovedObjectIds ?? [];

    protected override void CheckSentXml()
    {
        if (ElementEdits.CheckShape(edits) is { } problem)
        {
            throw Refusal(problem);
        }
    }

    /// <summary>Every edit names an <c>objectID</c>, so without the section's read grant the call is always refused (AD-7, AD-21).</summary>
    protected override void CheckWithoutReadGrant(string sectionId) =>
        throw new OneNoteException(
            ErrorCode.ReadNotGranted,
            $"Section {sectionId} is protected (password-protected, or under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder) and has no read grant, and update_page_elements names elements by objectID, so nothing was written.",
            userAction: "Read the page with get_page_content first: that asks the user for the section's read grant. Then call update_page_elements again.");

    protected override string PageXml(string? read)
    {
        if (read is null)
        {
            throw new InvalidOperationException("update_page_elements builds its XML from a read of the page.");
        }

        var outcome = XmlReads.Readable(() => ElementEdits.Apply(read, PageId, edits), $"GetPageContent({PageId})");
        if (outcome.Problem is { } problem)
        {
            throw Refusal(problem);
        }

        built = outcome.Result!;
        return built.PageXml;
    }

    /// <summary>
    /// Step 4 as for <c>update_page_content</c>, on the rebuilt page; a schema refusal there points at the edits, since the
    /// caller never saw the XML the server built (AD-9).
    /// </summary>
    public override void Validate()
    {
        try
        {
            base.Validate();
        }
        catch (OneNoteException ex) when (ex.Code == ErrorCode.InvalidXml)
        {
            throw new OneNoteException(ErrorCode.InvalidXml, ex.Message, userAction: SchemaUserAction, retryable: false);
        }
    }

    public override Task CheckBasisAsync(CancellationToken ct)
    {
        var result = built ?? throw new InvalidOperationException("Step 4 (Validate) must run before the basis check.");
        var current = XmlReads.Readable(() => PageBasis.From(BasicXml), $"GetPageContent({PageId})");

        var missing = new List<string>();
        var stale = new List<string>();
        foreach (var target in result.HashTargets.Distinct(StringComparer.Ordinal))
        {
            if (basis?.ElementHashes is { } hashes && hashes.TryGetValue(target, out var hash) && hash is not null)
            {
                if (!current.ElementHashes.TryGetValue(target, out var now) || !string.Equals(hash, now, StringComparison.Ordinal))
                {
                    stale.Add(target);
                }
            }
            else
            {
                missing.Add(target);
            }
        }

        if (missing.Count > 0)
        {
            throw Invalid(
                $"On page {PageId}, the basis has no hash for {IdList(missing)}, which this call replaces or removes, so nothing was written.",
                MissingHashUserAction);
        }

        if (stale.Count > 0)
        {
            throw new OneNoteException(
                ErrorCode.StaleWrite,
                $"On page {PageId}, {IdList(stale)} changed since the basis was read, so nothing was written.");
        }

        if (basis?.LastModifiedTime is { } sentDate)
        {
            var sent = OneNoteDates.ToUtc(sentDate) ?? throw Invalid(
                $"The basis lastModifiedTime for page {PageId} isn't a date OneNote writes, so nothing was written.",
                NoBasisUserAction);
            if (OneNoteDates.ToUtc(current.LastModifiedTime) != sent)
            {
                // AD-17: update_page_elements never compares the date; step 3's goes to COM.
                AddWarning(new ToolWarning(
                    ToolWarnings.DateMoved,
                    $"Page {PageId}'s lastModifiedTime moved since the basis was read; update_page_elements doesn't compare it (the elements it changes matched), so the write went on against its current date.",
                    DateMovedUserAction));
            }
        }

        ExpectedLastModified = current.LastModifiedTime ?? string.Empty;
        return Task.CompletedTask;
    }

    /// <summary>
    /// The result's basis (AD-17): <c>lastModifiedTime</c>, <c>pageHash</c>, and <c>elementHashes</c> only for the elements
    /// replaced or inserted with their descendants, the hashed elements above each edit, and the elements re-created under
    /// new IDs. Sets <see cref="NewObjectIds"/> (an inserted element not found is null, with <c>readBackDiffers</c>) and
    /// <see cref="ReplacedObjectIds"/>.
    /// </summary>
    protected override PageWriteResult ReadBackResult(string after, PageBasisResult basis, IReadOnlyList<ToolWarning> warnings)
    {
        ArgumentNullException.ThrowIfNull(basis);
        var result = built ?? throw new InvalidOperationException("Step 4 (Validate) must run before the read-back.");
        var replaced = XmlReads.Readable(() => ElementEdits.ReplacedIds(SentXml, after), $"GetPageContent({PageId})");
        var located = XmlReads.Readable(() => ElementEdits.Locate(after, result.Inserted), $"GetPageContent({PageId})");

        var added = new List<ToolWarning>();
        var entries = new List<NewObjectIdEntry?>();
        for (var i = 0; i < result.Inserted.Count; i++)
        {
            if (located[i] is { } found)
            {
                entries.Add(new NewObjectIdEntry(found.ObjectId, found.DescendantIds.Count > 0 ? found.DescendantIds : null));
            }
            else
            {
                entries.Add(null);
                if (result.Inserted[i] is not null)
                {
                    added.Add(new ToolWarning(
                        ToolWarnings.ReadBackDiffers,
                        string.Create(CultureInfo.InvariantCulture, $"After the write, the element inserted by an edit on page {PageId} wasn't found where it was sent (insert {i + 1} of {result.Inserted.Count})."),
                        NotFoundUserAction));
                }
            }
        }

        var anchors = result.AnchorIds.Select(id => replaced.TryGetValue(id, out var now) ? now : id).Concat(replaced.Values);
        var newRoots = entries.OfType<NewObjectIdEntry>().Select(e => e.ObjectId);
        var keep = XmlReads.Readable(() => ElementEdits.ResultIds(after, anchors, newRoots), $"GetPageContent({PageId})");
        var hashes = (basis.ElementHashes ?? new Dictionary<string, string>())
            .Where(pair => keep.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        NewObjectIds = entries.Count > 0 ? entries : null;
        ReplacedObjectIds = replaced.Count > 0 ? replaced : null;
        return new PageWriteResult(basis with { ElementHashes = hashes }, Capped([.. warnings, .. added]));
    }

    private OneNoteException Refusal(ElementEditProblem problem)
    {
        var edit = problem.Edit < 0 ? "The call" : string.Create(CultureInfo.InvariantCulture, $"Edit {problem.Edit + 1}");
        var on = problem.ObjectId is { } id ? $" ({id})" : string.Empty;
        string Not(string why) => $"{edit}{on} for page {PageId} {why}, so nothing was written.";
        return problem.Kind switch
        {
            ElementEditProblemKind.NoEdits => Invalid($"The call for page {PageId} sends no edit, so nothing was written.", ShapeUserAction),
            ElementEditProblemKind.MissingOp => Invalid(Not("has no op"), ShapeUserAction),
            ElementEditProblemKind.MissingTarget => Invalid(Not("has no target"), ShapeUserAction),
            ElementEditProblemKind.MissingXml => Invalid(Not("has no xml, which its op needs"), ShapeUserAction),
            ElementEditProblemKind.XmlOnRemove => Invalid(Not("is a remove that sends xml, which remove doesn't take"), ShapeUserAction),
            ElementEditProblemKind.FragmentDoctype => new OneNoteException(ErrorCode.InvalidXml, Not("sends xml with a DOCTYPE"), userAction: FragmentUserAction),
            ElementEditProblemKind.FragmentNotXml => new OneNoteException(ErrorCode.InvalidXml, Not("sends xml that isn't one well-formed element"), userAction: FragmentUserAction),
            ElementEditProblemKind.FragmentRoot => new OneNoteException(ErrorCode.InvalidXml, Not("sends xml whose root isn't a one:OE or one:Row in the OneNote 2013 namespace"), userAction: FragmentUserAction),
            ElementEditProblemKind.FragmentNamespace => new OneNoteException(ErrorCode.InvalidXml, Not("sends xml that binds a prefix of the page to another namespace"), userAction: FragmentUserAction),
            ElementEditProblemKind.SentObjectId => Invalid(Not("sends an objectID inside its xml"), SentObjectIdUserAction),
            ElementEditProblemKind.ReplaceNestedLines => Invalid(Not("is a replace whose OE holds one:OEChildren"), ReplaceNestedLinesUserAction),
            ElementEditProblemKind.UnknownTarget => new OneNoteException(ErrorCode.UnknownObjectId, Not("names a target the page doesn't have"), userAction: UnknownTargetUserAction),
            ElementEditProblemKind.WrongKind => Invalid(Not("names a target, or sends an element, of the wrong kind for its op"), WrongKindUserAction),
            ElementEditProblemKind.InTitle => Invalid(Not("names an element of the page title"), InTitleUserAction),
            ElementEditProblemKind.ReplaceTableOe => Invalid(Not("replaces the OE that holds a table"), ReplaceTableOeUserAction),
            ElementEditProblemKind.TwoEdits => Invalid(Not("replaces or removes an element an earlier edit already replaces or removes"), TwoEditsUserAction),
            ElementEditProblemKind.UnderRemoved => Invalid(Not("names an element an earlier edit removed, or one inside it"), UnderRemovedUserAction),
            ElementEditProblemKind.EmptyOutline => Invalid(Not("removes the last OE of its Outline"), EmptyOutlineUserAction),
            ElementEditProblemKind.EmptyCell => Invalid(Not("removes the last OE of a table cell"), EmptyCellUserAction),
            ElementEditProblemKind.LastRow => Invalid(Not("removes the last row of a table"), LastRowUserAction),
            ElementEditProblemKind.CellCount => Invalid(
                Not(string.Create(CultureInfo.InvariantCulture, $"sends a row with {problem.Actual} cell(s) for a table of {problem.Expected} column(s)")),
                CellCountUserAction),
            _ => throw new ArgumentOutOfRangeException(nameof(problem), problem.Kind, null),
        };
    }
}
