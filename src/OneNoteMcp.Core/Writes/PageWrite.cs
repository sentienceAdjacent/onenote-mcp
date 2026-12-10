using System.Globalization;
using System.Runtime.Versioning;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// AD-17's basis as a write takes it: <c>{lastModifiedTime?, pageHash?, elementHashes?}</c>, passed back unchanged from a
/// read's <c>meta.basis</c>. Every field is optional; a missing one is filled from step 3's read (<c>partialBasis</c>).
/// </summary>
public sealed record PageWriteBasis(string? LastModifiedTime = null, string? PageHash = null, IReadOnlyDictionary<string, string>? ElementHashes = null);

/// <summary>
/// What a page write reports: <c>meta.basis</c> from the read-back's piBasic read (Phill, 2026-11-12, 2.9 plan Q2), null
/// when the read-back failed or the section is protected with no read grant; and the warnings, in step order.
/// </summary>
public sealed record PageWriteResult(PageBasisResult? Basis, IReadOnlyList<ToolWarning> Warnings);

/// <summary>What every <see cref="PageWrite"/> uses: the gateway, both access checks and step 6's snapshot.</summary>
[SupportedOSPlatform("windows")]
public sealed record PageWriteServices(IOneNoteGateway Gateway, WriteAccess WriteAccess, ReadAccess ReadAccess, PageSnapshot Snapshot, IssuedPathCaches? IssuedPathCaches = null);

/// <summary>
/// The <c>PageWrite</c> class's shared steps (AD-7), for <c>UpdatePageContent</c> here and <c>DeletePageContent</c> (story
/// 2.10) beside it.
/// <list type="number">
/// <item>The notebook's write grant (AD-6), also in a password-protected section; never the read dialog (AD-21).</item>
/// <item value="3">The page's section, then the page's own hierarchy node, both read fresh: a section in the recycle bin,
/// not a page, or a page in the recycle bin is <see cref="ErrorCode.ObjectNotFound"/> (as 2.4 Q8); in a protected section
/// with no read grant, <see cref="CheckWithoutReadGrant"/> runs again under the lock, before the locked-section check
/// (AD-7 step 1 as amended by 5.2); a locked section is <see cref="ErrorCode.SectionLocked"/> before the page is looked at; then the piBasic page XML.</item>
/// <item value="5">The basis check (AD-17), <see cref="CheckBasis"/>, against the elements each write targets.</item>
/// <item value="6">The page snapshot (AD-8) of step 3's piBasic read.</item>
/// <item value="8">Between 7 and 8, the read-back: a piBasic re-read compared with what was sent. It only adds warnings;
/// one that throws is <c>readBackFailed</c> (<see cref="AfterCallFailed"/>).</item>
/// </list>
/// Whether a message may name what is inside the page is decided once: with no read grant for a protected section, at
/// the call's start, a <c>once</c> grant included and never asking (AD-7, AD-21), refusals and warnings carry counts
/// only. Messages carry IDs, counts, attribute and element names only, never content (AD-9, AD-13). The page is dropped
/// from the search cache whatever the outcome.
/// </summary>
[SupportedOSPlatform("windows")]
public abstract class PageWrite : WriteOperation<PageWriteResult>
{
    /// <summary>At most this many warnings per code; the rest become one summary warning (AD-7 read-back).</summary>
    public const int MaxWarningsPerCode = 20;

    /// <summary>What to do when <c>pageId</c> isn't a live page's ID.</summary>
    public const string NotAPageUserAction =
        "Pass the ID of a page that isn't in the recycle bin. Read the hierarchy (get_hierarchy with scope pages) and use a one:Page ID.";

    /// <summary>
    /// What to do when the page, or its section, is in the notebook's recycle bin: restore first (AD-7 "Recycled pages";
    /// backlog 6). A restored page gets a new ID, so the hierarchy is read again.
    /// </summary>
    public const string RecycledPageUserAction =
        "The page is in its notebook's recycle bin. Ask the user to restore it in OneNote first, then re-read the hierarchy (get_hierarchy with scope pages) for its new ID: a restored page gets one. Or pass the ID of a page that isn't in the recycle bin.";

    /// <summary>What to do after <c>noBasis</c>, <c>partialBasis</c> or a basis date that isn't a date.</summary>
    public const string NoBasisUserAction =
        "Pass meta.basis from get_page_content (or from the previous update_page_content or delete_page_content) unchanged as basis, so a change made since your read is caught.";

    /// <summary>What to do after <c>dateMoved</c> (AD-17): nothing; the next write's basis is this result's.</summary>
    public const string DateMovedUserAction =
        "Nothing to do: the write went through. Use this result's meta.basis for the next write.";

    private readonly DateTimeOffset callStart;
    private readonly List<ToolWarning> warnings = [];
    private string? basicXml;
    private HierarchyNode? page;
    private HierarchyNode? section;

    protected PageWrite(PageWriteServices services, string correlationId, string operation, string pageId, DateTimeOffset callStart)
    {
        ArgumentNullException.ThrowIfNull(services);
        Services = services;
        CorrelationId = correlationId ?? string.Empty;
        Operation = operation;
        PageId = pageId ?? string.Empty;
        this.callStart = callStart;
    }

    public override OperationClass Class => OperationClass.PageWrite;

    public override IReadOnlyCollection<string> WrittenPageIds => [PageId];

    protected PageWriteServices Services { get; }

    protected string CorrelationId { get; }

    protected string Operation { get; }

    protected string PageId { get; }

    /// <summary>Step 3's piBasic read of the page.</summary>
    protected string BasicXml => basicXml ?? throw new InvalidOperationException("Step 3 hasn't read the page.");

    /// <summary>False in a protected section with no read grant at the call's start: messages then name nothing inside the page.</summary>
    protected bool NamesIds { get; private set; }

    /// <summary>The warnings steps 3 to 5 added (<c>noBasis</c>, <c>partialBasis</c>), in step order.</summary>
    protected IReadOnlyList<ToolWarning> Warnings => warnings;


    /// <summary>Adds a warning of steps 3 to 5 (a write's own basis check), after those added so far.</summary>
    protected void AddWarning(ToolWarning warning) => warnings.Add(warning);

    /// <summary>The notebook step 1's write-grant check found, for the in-chat form's file-path request (AD-6 Form route).</summary>
    protected WriteTarget? GrantTarget { get; private set; }

    public override async Task AuthorizeAsync(CancellationToken ct) =>
        GrantTarget = await Services.WriteAccess.CheckAsync(PageId, () => NotAPage("isn't a page"), ct).ConfigureAwait(false);

    public override async Task ReadAsync(CancellationToken ct)
    {
        // The section first: OneNote may not list a locked section's pages, which must read as SectionLocked.
        section = await new HierarchyWalk(Services.Gateway).OwningSectionAsync(PageId, ct).ConfigureAwait(false)
            ?? throw NotAPage("isn't in a section");
        if (section.InRecycleBin)
        {
            throw RecycledPage();
        }

        // Never asks (AD-21). Like a read's grant check, it comes before SectionLocked (AD-7 step 1 as amended by 5.2), and
        // before the page is read (AD-17): step 1 checked it already; checked again here, under the lock.
        NamesIds = Services.ReadAccess.HoldsReadGrant(section, callStart);
        if (!NamesIds)
        {
            CheckWithoutReadGrant(section.Id);
        }

        if (section.Locked)
        {
            throw new OneNoteException(ErrorCode.SectionLocked, $"Section {section.Id} is locked, so nothing was written to page {PageId}.");
        }

        CheckSection(section);

        var self = await Services.Gateway.GetHierarchyAsync(PageId, HierarchyScope.Self, ct).ConfigureAwait(false);
        page = XmlReads.Readable(() => HierarchyNode.Root(self), "GetHierarchy");
        if (page.Kind != HierarchyKind.Page)
        {
            throw NotAPage("isn't a page");
        }

        if (page.InRecycleBin)
        {
            throw RecycledPage();
        }

        basicXml = await Services.Gateway.GetPageContentAsync(PageId, PageInfo.Basic, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The no-prompt read-grant check before the page is read (Phill, 2026-11-12, story 2.9 security review; AD-17 as
    /// amended by 5.2): in a protected section with no read grant at the call's start, it throws
    /// <see cref="ErrorCode.ReadNotGranted"/> for anything a write-grant-only caller could use as an oracle. Nothing to
    /// check by default.
    /// </summary>
    protected virtual void CheckWithoutReadGrant(string sectionId)
    {
    }

    /// <summary>
    /// Step 3's check of the page's live, unlocked section, before the page itself is read: throws to refuse the write
    /// there (story 5.5: a soft delete in a password-protected section is <see cref="ErrorCode.NotSupported"/>). Nothing to
    /// check by default.
    /// </summary>
    protected virtual void CheckSection(HierarchyNode owningSection)
    {
    }

    /// <summary>The <c>userAction</c> of <c>noBasis</c>, <c>partialBasis</c> and a basis date that isn't a date; <see cref="NoBasisUserAction"/> unless a write says otherwise (a delete takes no <c>elementHashes</c>).</summary>
    protected virtual string BasisUserAction => NoBasisUserAction;

    /// <summary>What <c>noBasis</c> says could happen without a basis; an overwrite unless a write says otherwise.</summary>
    protected virtual string UnbasedRisk => "a change made since your own read could be overwritten";

    /// <summary>Step 3's read of the page's section; null until step 3 has read it.</summary>
    protected HierarchyNode? OwningSection => section;

    /// <summary>Step 3's read of the page's own hierarchy node; null until step 3 has read it.</summary>
    protected HierarchyNode? PageNode => page;

    /// <summary>The journal entry step 6 stored, with its file; null until the snapshot is taken.</summary>
    protected JournalWritten? JournalFile { get; private set; }

    /// <summary>
    /// Step 1's view of the read grant, before the page is read: true when the page's section isn't protected or a grant
    /// covered it at the call's start; also true when the walk finds no section (step 3 refuses that). Never asks.
    /// </summary>
    protected async Task<(bool Granted, string? SectionId)> ReadGrantAtStartAsync(CancellationToken ct)
    {
        var owner = await new HierarchyWalk(Services.Gateway).OwningSectionAsync(PageId, ct).ConfigureAwait(false);
        return (owner is null || Services.ReadAccess.HoldsReadGrant(owner, callStart), owner?.Id);
    }

    /// <summary>
    /// The journal entry step 6 stored, for <c>meta.journalEntryId</c> and for the message of a step-7 failure (Phill,
    /// 2026-11-12, 2.11 plan Q1); null until the snapshot is taken.
    /// </summary>
    public Guid? JournalEntryId { get; private set; }

    /// <summary>The journal entry sentence (2.11 Q1), for step-7 failures the operation or the pipeline reports.</summary>
    public override string? FailureNote => JournalEntryId is { } entryId
        ? string.Create(CultureInfo.InvariantCulture, $"The page as it was before this write is in journal entry {entryId:D} (restore_from_journal).")
        : null;

    /// <summary>
    /// Backlog 40 (Q1): whether step 6's snapshot also keeps a copy of the page's attachments and recordings. False by
    /// default (<c>update_page_content</c> never copies); a page's soft delete and a <c>delete_page_content</c> of an
    /// Outline holding one say true.
    /// </summary>
    protected virtual bool CopiesFiles => false;

    public override async Task SnapshotAsync(CancellationToken ct)
    {
        var written = await Services.Snapshot.TakeAsync(new PageSnapshotRequest(CorrelationId, Operation, Class, PageId, BasicXml, Services.ReadAccess.Protection(), CopiesFiles), ct).ConfigureAwait(false);
        JournalEntryId = written.EntryId;
        JournalFile = written;

        // Q8: what the entry didn't keep, as one warning in step order (counts only, AD-13).
        if (Services.Snapshot.Copies.Warning(written.FilesNotKept, $"of page {PageId}") is { } notKept)
        {
            warnings.Add(notKept);
        }
    }

    /// <summary>
    /// Runs step 7's COM <paramref name="call"/>; a <see cref="OneNoteException"/> it throws comes back with the same code,
    /// HRESULT, flags and userAction, and a message that also names the journal entry step 6 stored (2.11 plan Q1), so the
    /// caller can restore it with <c>restore_from_journal</c>. The pipeline still decides <c>outcomeUnknown</c> (AD-9).
    /// </summary>
    protected Task CallNamingEntryAsync(Func<Task> call) => CallNamingFailureNoteAsync(call);

    /// <summary>
    /// The read-back threw (its deadline or a cancel included): the write stands, with the warning
    /// <c>readBackFailed</c> and no <c>meta.basis</c>.
    /// </summary>
    public override PageWriteResult AfterCallFailed(PageWriteResult result, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(exception);
        var why = exception switch
        {
            OneNoteException one => one.Code.ToString(),
            OperationCanceledException => "the write's deadline or a cancel",
            _ => exception.GetType().Name,
        };
        return new PageWriteResult(null, [.. result.Warnings, new ToolWarning(
            ToolWarnings.ReadBackFailed,
            $"The write to page {PageId} succeeded, but the page couldn't be re-read afterwards ({why}), so what OneNote kept wasn't checked.",
            "Re-read the page (get_page_content) to check the change and to get a basis for the next write.")]);
    }

    /// <summary>
    /// Step 5 (AD-17): checks <paramref name="basis"/> against step 3's read and returns the date for COM, the caller's
    /// and never the live one. A basis date must be step 3's instant (compared as UTC), else
    /// <see cref="ErrorCode.StaleWrite"/>; one that isn't a date is <see cref="ErrorCode.InvalidArgument"/>. Each of
    /// <paramref name="targets"/> whose basis hash differs from step 3's is <see cref="ErrorCode.StaleWrite"/>; hashes for
    /// other elements are ignored. A missing date or target hash adds <c>partialBasis</c>; no basis takes step 3's date
    /// and adds <c>noBasis</c> (both to <see cref="Warnings"/>). With <paramref name="comparePageHash"/> (a page delete,
    /// AD-17), the basis <c>pageHash</c> must also equal step 3's, else <see cref="ErrorCode.StaleWrite"/>; a missing one
    /// adds <c>partialBasis</c>. With <paramref name="allowMovedDate"/> (<c>update_page_content</c> and
    /// <c>delete_page_content</c>; spine AD-17 "A date that moved with nothing else"), a basis date that differs from step
    /// 3's while the basis carries a <c>pageHash</c> ordinally equal to step 3's isn't stale: step 3's date, as read, goes
    /// to COM and <c>dateMoved</c> is added; the target hashes are still checked. A page delete leaves it false.
    /// </summary>
    protected string CheckBasis(PageWriteBasis? basis, IReadOnlyList<string> targets, bool comparePageHash = false, bool allowMovedDate = false)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var current = XmlReads.Readable(() => PageBasis.From(BasicXml), $"GetPageContent({PageId})");
        if (basis is null)
        {
            warnings.Add(new ToolWarning(
                ToolWarnings.NoBasis,
                $"No basis was passed, so the write to page {PageId} was checked against its current version (read internally; nothing of it is returned): {UnbasedRisk}.",
                BasisUserAction));
            return current.LastModifiedTime ?? string.Empty;
        }

        string expectedLastModified;
        var filled = new List<string>();
        if (basis.LastModifiedTime is null)
        {
            expectedLastModified = current.LastModifiedTime ?? string.Empty;
            filled.Add("it has no lastModifiedTime, so the page's current one was used");
        }
        else
        {
            var sent = OneNoteDates.ToUtc(basis.LastModifiedTime)
                ?? throw Invalid(
                    $"The basis lastModifiedTime for page {PageId} isn't a date OneNote writes, so nothing was written.",
                    BasisUserAction);
            if (OneNoteDates.ToUtc(current.LastModifiedTime) == sent)
            {
                expectedLastModified = basis.LastModifiedTime;
            }
            else if (allowMovedDate && current.LastModifiedTime is not null && basis.PageHash is not null && string.Equals(basis.PageHash, current.PageHash, StringComparison.Ordinal))
            {
                // AD-17 (change "efficient page edits" Q6, O3): OneNote moved the date with nothing on the page changed.
                expectedLastModified = current.LastModifiedTime;
                warnings.Add(new ToolWarning(
                    ToolWarnings.DateMoved,
                    $"Page {PageId}'s lastModifiedTime moved since the basis was read but its content didn't (the pageHash matched), so the write went on against its current date.",
                    DateMovedUserAction));
            }
            else
            {
                throw new OneNoteException(
                    ErrorCode.StaleWrite,
                    $"Page {PageId} changed since the basis was read (its lastModifiedTime differs), so nothing was written.");
            }
        }

        if (comparePageHash)
        {
            if (basis.PageHash is null)
            {
                filled.Add("it has no pageHash, so the page's content wasn't compared");
            }
            else if (!string.Equals(basis.PageHash, current.PageHash, StringComparison.Ordinal))
            {
                throw new OneNoteException(
                    ErrorCode.StaleWrite,
                    $"Page {PageId} changed since the basis was read (its pageHash differs), so nothing was written.");
            }
        }

        var stale = new List<string>();
        var missing = new List<string>();
        foreach (var target in targets)
        {
            if (basis.ElementHashes is { } hashes && hashes.TryGetValue(target, out var hash) && hash is not null)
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

        if (stale.Count > 0)
        {
            throw new OneNoteException(
                ErrorCode.StaleWrite,
                NamesIds
                    ? $"On page {PageId}, {IdList(stale)} changed since the basis was read, so nothing was written."
                    : string.Create(CultureInfo.InvariantCulture, $"On page {PageId}, {stale.Count} sent element(s) changed since the basis was read, so nothing was written."));
        }

        if (missing.Count > 0)
        {
            filled.Add(NamesIds
                ? $"it has no hash for {IdList(missing)}, so {(missing.Count == 1 ? "its" : "their")} check was skipped"
                : string.Create(CultureInfo.InvariantCulture, $"it has no hash for {missing.Count} sent element(s), so their check was skipped"));
        }

        if (filled.Count > 0)
        {
            warnings.Add(new ToolWarning(
                ToolWarnings.PartialBasis,
                $"The basis for page {PageId} is partial: {string.Join("; ", filled)}.",
                BasisUserAction));
        }

        return expectedLastModified;
    }

    /// <summary><see cref="ErrorCode.InvalidArgument"/> with its own <c>userAction</c>, as AD-7's refusals need (deferred-work, 2.5 review).</summary>
    protected static OneNoteException Invalid(string message, string userAction) =>
        new(ErrorCode.InvalidArgument, message, userAction: userAction, retryable: false);

    /// <summary>The IDs for a message: up to <see cref="MaxWarningsPerCode"/>, then how many more.</summary>
    protected static string IdList(IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var shown = string.Join(", ", ids.Take(MaxWarningsPerCode));
        return ids.Count > MaxWarningsPerCode
            ? string.Create(CultureInfo.InvariantCulture, $"{shown} and {ids.Count - MaxWarningsPerCode} more")
            : shown;
    }

    /// <summary>
    /// Caps <paramref name="warnings"/> at <see cref="MaxWarningsPerCode"/> per code, adding one summary warning per code
    /// that had more, in first-seen order.
    /// </summary>
    protected static IReadOnlyList<ToolWarning> Capped(IEnumerable<ToolWarning> warnings)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        var kept = new List<ToolWarning>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var summaries = new List<string>();
        foreach (var warning in warnings)
        {
            counts[warning.Code] = counts.GetValueOrDefault(warning.Code) + 1;
            if (counts[warning.Code] <= MaxWarningsPerCode)
            {
                kept.Add(warning);
            }
            else if (counts[warning.Code] == MaxWarningsPerCode + 1)
            {
                summaries.Add(warning.Code);
            }
        }

        foreach (var code in summaries)
        {
            kept.Add(new ToolWarning(
                code,
                string.Create(CultureInfo.InvariantCulture, $"{counts[code] - MaxWarningsPerCode} more {code} warnings from this write aren't listed."),
                "Re-read the page (get_page_content) to see what OneNote kept."));
        }

        return kept;
    }

    private OneNoteException NotAPage(string why) =>
        new(ErrorCode.ObjectNotFound, $"Object {PageId} {why}, so nothing was written.", userAction: NotAPageUserAction);

    private OneNoteException RecycledPage() =>
        new(ErrorCode.ObjectNotFound, $"Object {PageId} is in the recycle bin, so nothing was written.", userAction: RecycledPageUserAction);
}

/// <summary>
/// The steps <c>update_page_content</c> and <c>update_page_elements</c> share (AD-7, AD-17; #295 plan): step 1's parse,
/// read-grant, write-grant, HTML, file-path and link checks; step 4's empty-container check, XSD gate, whole-Outline checks,
/// <c>z</c> cut and added definitions (<see cref="PageWriteCheck.Validate"/>, <see cref="SentPositions.WithoutZ"/>,
/// <see cref="SentDefinitions.Complete"/>); step 7's <c>UpdatePageContent</c> with the page-background switch; and the
/// read-back. Each write says where its page XML comes from (<see cref="PageXml"/>): fixed for <c>update_page_content</c>,
/// rebuilt from a read for <c>update_page_elements</c>. Messages and constants stay on <see cref="UpdatePageContentWrite"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public abstract class PageXmlWrite : PageWrite
{
    private readonly HashSet<string> confirmedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> confirmedLinks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The text step 7 sends: the page XML with <c>z</c> cut from each <c>one:Position</c> and the definitions it lacks added (set in step 4).</summary>
    private string? sentXml;

    protected PageXmlWrite(PageWriteServices services, string correlationId, string operation, string pageId, DateTimeOffset callStart)
        : base(services, correlationId, operation, pageId, callStart)
    {
    }

    /// <summary><see cref="sentXml"/>; step 4 always runs before step 7, so unset is a bug, never a reason to send <c>z</c>.</summary>
    protected string SentXml => sentXml ?? throw new InvalidOperationException("Step 4 (Validate) must run before the COM call.");

    /// <summary>The elements step 5 compares for an <c>update_page_content</c> (<see cref="PageWriteValidation.HashTargets"/>), set in step 4.</summary>
    protected IReadOnlyList<string> ValidatedHashTargets { get; private set; } = [];

    /// <summary>The date step 7 sends <c>UpdatePageContent</c>, set in step 5.</summary>
    protected string? ExpectedLastModified { get; set; }

    /// <summary>
    /// Step 1.1: the checks of what the caller sent that need no page, before the read-grant check; throws to refuse
    /// (<see cref="ErrorCode.InvalidXml"/> for XML that doesn't parse or has a DOCTYPE).
    /// </summary>
    protected abstract void CheckSentXml();

    /// <summary>
    /// True when the page XML is built from a read of the page (<c>update_page_elements</c>): step 1 then reads the page
    /// first and checks the XML built from that read.
    /// </summary>
    protected virtual bool BuildsFromRead => false;

    /// <summary>
    /// The page XML to check and send: the caller's own for <c>update_page_content</c>; for <c>update_page_elements</c>,
    /// the touched Outlines rebuilt from <paramref name="read"/> (step 1's read, or step 3's), throwing its refusals.
    /// </summary>
    protected abstract string PageXml(string? read);

    /// <summary>The OEs the page XML leaves out on purpose (step 4's removals), known once <see cref="PageXml"/> ran on step 3's read.</summary>
    protected abstract IReadOnlyCollection<string> RemovedObjectIds { get; }

    /// <summary>The <c>userAction</c> of an <see cref="ErrorCode.InvalidXml"/> OneNote itself gave at step 7.</summary>
    protected virtual string OneNoteRefusedUserAction => UpdatePageContentWrite.RefusedByOneNoteUserAction;

    /// <summary>
    /// Step 1, in the order the 5.2 re-check sets (Phill, 2026-11-12), so the user is never asked to confirm anything for
    /// a call that will fail anyway: the sent XML parsed with DTDs prohibited (a DOCTYPE or broken XML is
    /// <see cref="ErrorCode.InvalidXml"/>); the no-prompt read-grant check (<see cref="CheckWithoutReadGrant"/>); the
    /// notebook's write grant (which may raise the grant dialog); then the file paths: each new one canonical and local
    /// (else <see cref="ErrorCode.InvalidArgument"/>), and any the user hasn't confirmed in this call is
    /// <see cref="FilePathsUnconfirmed"/>, which raises the file-path dialog. The page is read here only when the XML
    /// names a path and a read grant holds; without one every path is new.
    /// </summary>
    public override async Task AuthorizeAsync(CancellationToken ct)
    {
        CheckSentXml();

        var (granted, sectionId) = await ReadGrantAtStartAsync(ct).ConfigureAwait(false);
        if (!granted)
        {
            CheckWithoutReadGrant(sectionId ?? string.Empty);
        }

        await base.AuthorizeAsync(ct).ConfigureAwait(false);

        // update_page_elements builds the XML from the page, so it reads it now; the checks below then see the edits
        // against an unchanged rest of the page, which counts as unchanged on the same element (AD-7).
        var read = BuildsFromRead && granted ? await Services.Gateway.GetPageContentAsync(PageId, PageInfo.Basic, ct).ConfigureAwait(false) : null;
        var xml = PageXml(read);
        var hasPaths = PageWriteScan.FilePaths(xml).Count > 0;
        var hasHtml = PageWriteScan.HtmlProblems(xml, null) is not (0, 0);
        var hasLinks = PageWriteScan.LinkTargets(xml).Any(LinkTargetGate.NeedsConfirmation);
        if (!hasPaths && !hasHtml && !hasLinks)
        {
            return;
        }

        if (!BuildsFromRead)
        {
            read = granted ? await Services.Gateway.GetPageContentAsync(PageId, PageInfo.Basic, ct).ConfigureAwait(false) : null;
        }

        // The HTML stopgap before the path dialog, so the user is never asked about a call that is refused anyway.
        CheckHtml(xml, read);
        if (!hasPaths && !hasLinks)
        {
            return;
        }

        var unconfirmed = Unconfirmed(xml, read);
        var links = UnconfirmedLinks(xml, read);
        if (unconfirmed.Count > 0 || links.Count > 0)
        {
            var refusal = new FilePathsUnconfirmed(PageId, unconfirmed, links, GrantTarget?.NotebookKey ?? string.Empty, () =>
            {
                confirmedPaths.UnionWith(unconfirmed);
                confirmedLinks.UnionWith(links);
            });

            // After a confirmation, a path or link that is new now means the page changed meanwhile: retryable, not "no dialog".
            throw confirmedPaths.Count > 0 || confirmedLinks.Count > 0
                ? refusal.Because("the page changed while the user was deciding", unsupported: false, FilePathsUnconfirmed.ChangedUserAction)
                : refusal;
        }
    }

    public override void Validate()
    {
        var xml = PageXml(BasicXml);
        var validation = XmlReads.Readable(() => PageWriteCheck.Validate(xml, PageId, BasicXml, RemovedObjectIds), $"GetPageContent({PageId})");
        if (validation.Problem is { } problem)
        {
            throw Refusal(problem);
        }

        CheckHtml(xml, NamesIds ? BasicXml : null);

        // AD-7: a path that is new against step 3's read and wasn't confirmed in step 1 (the page changed in between).
        var unconfirmed = Unconfirmed(xml, NamesIds ? BasicXml : null);
        if (unconfirmed.Count > 0)
        {
            throw new OneNoteException(
                ErrorCode.WriteNotGranted,
                string.Create(CultureInfo.InvariantCulture, $"The XML for page {PageId} names {unconfirmed.Count} new file path(s) the user didn't confirm in this call, so nothing was written."),
                userAction: "Re-read the page and retry: the user is asked to confirm each new file path.",
                retryable: true);
        }

        // Backlog 47: likewise a new link to a file or a network share.
        var links = UnconfirmedLinks(xml, NamesIds ? BasicXml : null);
        if (links.Count > 0)
        {
            throw new OneNoteException(
                ErrorCode.WriteNotGranted,
                string.Create(CultureInfo.InvariantCulture, $"The XML for page {PageId} names {links.Count} new link(s) to a file or a network share the user didn't confirm in this call, so nothing was written."),
                userAction: "Re-read the page and retry: the user is asked to confirm each new link to a file or a network share.",
                retryable: true);
        }

        ValidatedHashTargets = validation.HashTargets;

        // Backlog 2 (Phill, 2026-11-15; Z probe 57): every check here ran on the caller's XML; COM gets it with z cut from
        // each one:Position, so resending an Outline doesn't re-stack the page's Outlines and change the hashes of those
        // not sent. The cut is by text span (AD-4); a failure here is a refusal, before the journal and COM.
        string withoutZ;
        try
        {
            withoutZ = SentPositions.WithoutZ(xml);
        }
        catch (OneNoteXmlException ex)
        {
            // Only if the server can't map a z attribute to its text: the XML already passed the parse and schema gates.
            throw new OneNoteException(
                ErrorCode.InvalidXml,
                $"The server couldn't remove z from a one:Position in the XML for page {PageId} ({ex.Message}), so nothing was written.",
                userAction: UpdatePageContentWrite.SentPositionsUserAction);
        }

        // Backlog 45 (spike 46; live check 2026-12-02): OneNote reads a sent quickStyleIndex or Tag index against the
        // definitions in the sent XML only, so each one the sent content uses and lacks is copied in from step 3's read, by
        // text span (AD-4). Without a read grant nothing is added (Phill, 2026-12-02, Q1): the content must bring its own.
        var definitions = XmlReads.Readable(() => SentDefinitions.Complete(withoutZ, NamesIds ? BasicXml : null), $"GetPageContent({PageId})");
        if (definitions.Undefined.Count > 0)
        {
            throw UndefinedDefinitions(definitions.Undefined);
        }

        sentXml = definitions.Xml;
    }

    /// <summary>
    /// A sent <c>quickStyleIndex</c> or <c>one:Tag</c> index that neither the sent XML nor the page defines (backlog 45):
    /// <see cref="ErrorCode.InvalidArgument"/> before the journal and COM. With a read grant the <c>userAction</c> names
    /// each missing definition; without one the message gives a count only (AD-21).
    /// </summary>
    private OneNoteException UndefinedDefinitions(IReadOnlyList<DefinitionRef> undefined)
    {
        if (!NamesIds)
        {
            return Invalid(
                string.Create(CultureInfo.InvariantCulture, $"The XML for page {PageId} uses {undefined.Count} style or tag index(es) it doesn't define, and without the section's read grant the server adds none of the page's definitions, so nothing was written."),
                UpdatePageContentWrite.UndefinedWithoutReadGrantUserAction);
        }

        var names = string.Join(", ", undefined.Take(MaxWarningsPerCode).Select(d => $"one:{d.Kind} index {d.Index}"))
            + (undefined.Count > MaxWarningsPerCode ? string.Create(CultureInfo.InvariantCulture, $" and {undefined.Count - MaxWarningsPerCode} more") : string.Empty);
        return Invalid(
            string.Create(CultureInfo.InvariantCulture, $"The XML for page {PageId} uses {undefined.Count} style or tag index(es) that neither it nor the page defines, so nothing was written."),
            $"Missing: {names}. Use a quickStyleIndex or one:Tag index that the page's one:QuickStyleDef and one:TagDef elements (in get_page_content's XML) define, or send the missing definition in the XML: one:TagDef elements first, then one:QuickStyleDef, before one:Title and the Outlines.");
    }

    /// <summary>
    /// The HTML stopgap (Phill, 2026-11-12, until the <c>html-local-ref</c> probe runs): a new or changed
    /// <c>one:HTMLBlock</c>, or a new or changed <c>one:T</c> whose HTML the deny-by-default scan refuses
    /// (<see cref="PageWriteScan.HasRefusedHtml"/>), is <see cref="ErrorCode.InvalidArgument"/>. An unchanged one on the
    /// same existing element (against <paramref name="readXml"/>; none without a read grant) is allowed, so other edits to
    /// such a page still work. Messages give counts only.
    /// </summary>
    private void CheckHtml(string xml, string? readXml)
    {
        if (UpdatePageContentWrite.HtmlRefusal(xml, readXml, $"The XML for page {PageId}") is { } refusal)
        {
            throw refusal;
        }
    }

    /// <summary>The canonical forms of the new paths not yet confirmed in this call; a network, device or relative path is refused.</summary>
    private List<string> Unconfirmed(string xml, string? readXml)
    {
        var unconfirmed = new List<string>();
        var issued = Services.IssuedPathCaches is { } memory ? p => memory.Issued(PageId, p) : (Func<SentFilePath, bool>?)null;
        foreach (var path in PageWriteScan.NewFilePaths(xml, readXml, issued))
        {
            // #337 (Phill, 2026-12-10): a new path with '~' or an environment variable is never expanded or guessed. Only
            // paths new against the read are checked, so a page that already holds such a path can be sent back unchanged.
            if (FilePathText.UsesShellShorthand(path.Value))
            {
                throw FilePathText.Refusal($"file path in the XML for page {PageId}", "nothing was written");
            }

            var canonical = FilePathGate.Canonical(path.Value, out var refusal) ?? throw Invalid(
                $"The XML for page {PageId} names a file path that is {Describe(refusal)}, which page writes never read, so nothing was written.",
                UpdatePageContentWrite.PathUserAction);
            if (!confirmedPaths.Contains(canonical) && !unconfirmed.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                unconfirmed.Add(canonical);
            }
        }

        return unconfirmed;
    }

    /// <summary>
    /// The dialog lines for the new link targets not yet confirmed in this call (backlog 47; <see cref="LinkTargetGate"/>):
    /// every new <c>file:</c> link and every new <c>onenote:</c> link to a network share, or to a local path whose links lead
    /// off the local drives (backlog 67). One whose target holds a control,
    /// invisible or text-direction character is <see cref="ErrorCode.InvalidArgument"/>. Counts only in messages.
    /// </summary>
    private List<string> UnconfirmedLinks(string xml, string? readXml)
    {
        var unconfirmed = new List<string>();
        foreach (var target in PageWriteScan.NewLinkTargets(xml, readXml).Where(LinkTargetGate.NeedsConfirmation))
        {
            var shown = LinkTargetGate.Shown(target) ?? throw Invalid(
                $"The XML for page {PageId} has a link to a file or a network share whose target is written with control, invisible or text-direction characters, so nothing was written.",
                UpdatePageContentWrite.LinkUserAction);
            if (!confirmedLinks.Contains(shown) && !unconfirmed.Contains(shown, StringComparer.OrdinalIgnoreCase))
            {
                unconfirmed.Add(shown);
            }
        }

        return unconfirmed;
    }

    private static string Describe(FilePathRefusal refusal) => refusal switch
    {
        FilePathRefusal.Network => "on the network (a UNC path, a mapped network drive, or a link to one)",
        FilePathRefusal.Device => "a device path",
        FilePathRefusal.InvalidCharacters => "written with control, invisible or wildcard characters",
        FilePathRefusal.TooManyLinks => "reached through too many links or junctions (or a loop of them)",
        _ => "not a full local path such as C:\\folder\\file.png",
    };

    /// <summary>
    /// What AD-7's page-background switch did around step 7's call (backlog 59), once it returned; <see cref="ColourSwitchOutcome.None"/>
    /// until then. The use case reads it after the pipeline for AD-11's redraw bounce (backlog 62).
    /// </summary>
    public ColourSwitchOutcome ColourSwitch { get; private set; }

    /// <summary>The page's owning section as step 3 read it (null before then), for AD-11's redraw bounce (backlog 62).</summary>
    public string? SectionId => OwningSection?.Id;

    /// <summary>False in a protected section with no read grant at the call's start (AD-21): the redraw bounce's warning then names no page ID.</summary>
    public bool NamesPageIds => NamesIds;

    public override async Task<PageWriteResult> CallAsync(CancellationToken ct)
    {
        var colours = ColourSwitchOutcome.None;
        try
        {
            await CallNamingEntryAsync(async () => colours = await Services.Gateway.UpdatePageContentAsync(SentXml, ExpectedLastModified ?? string.Empty, ct).ConfigureAwait(false)).ConfigureAwait(false);
            ColourSwitch = colours;
        }
        catch (OneNoteException ex) when (ex.Code == ErrorCode.InvalidXml)
        {
            throw new OneNoteException(ex.Code, ex.Message, ex.ComHResult, ex, ex.OutcomeUnknown, OneNoteRefusedUserAction, ex.Retryable);
        }

        // AD-7 Colours kept on a dark page background (backlog 59): what the switch around the call did, as warnings.
        return new PageWriteResult(null, [.. Warnings, .. ColourSwitchWarnings.For(colours)]);
    }

    public override async Task<PageWriteResult> AfterCallAsync(PageWriteResult result, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        var after = await Services.Gateway.GetPageContentAsync(PageId, PageInfo.Basic, ct).ConfigureAwait(false);
        var diffs = XmlReads.Readable(() => PageWriteCheck.CompareReadBack(SentXml, after, BasicXml), $"GetPageContent({PageId})");
        if (!NamesIds)
        {
            // No read grant: no basis, and the read-back's details stay inside the server; one count-free warning says so.
            return new PageWriteResult(null, [.. result.Warnings, .. ReadBackWarnings(diffs), new ToolWarning(
                ToolWarnings.ReadBackWithheld,
                $"The write to page {PageId} was checked after it was made, but the section has no read grant, so what OneNote kept and a basis for the next write are withheld.",
                UpdatePageContentWrite.ReadBackWithheldUserAction)]);
        }

        var afterBasis = PageBasisResult.From(XmlReads.Readable(() => PageBasis.From(after), $"GetPageContent({PageId})"));
        return ReadBackResult(after, afterBasis, [.. result.Warnings, .. ReadBackWarnings(diffs)]);
    }

    /// <summary>
    /// The read-back's result with a read grant: <paramref name="basis"/> is the whole re-read's basis and
    /// <paramref name="warnings"/> every warning so far. <c>update_page_content</c> returns them as they are.
    /// </summary>
    protected virtual PageWriteResult ReadBackResult(string after, PageBasisResult basis, IReadOnlyList<ToolWarning> warnings) => new(basis, warnings);

    private IReadOnlyList<ToolWarning> ReadBackWarnings(IReadOnlyList<ReadBackDiff> diffs) => UpdatePageContentWrite.ReadBackWarnings(PageId, NamesIds, diffs);

    protected OneNoteException Refusal(PageWriteProblem problem)
    {
        var ids = problem.ObjectIds;
        string Named(string named, string counted) => NamesIds ? named : counted;
        string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        return problem.Kind switch
        {
            PageWriteProblemKind.InvalidXml when problem.Schema is [{ IsDoctype: true }, ..] => new OneNoteException(
                ErrorCode.InvalidXml,
                $"The XML for page {PageId} has a DOCTYPE, which page writes never accept, so nothing was written.",
                userAction: UpdatePageContentWrite.DoctypeUserAction),
            PageWriteProblemKind.InvalidXml => new OneNoteException(
                ErrorCode.InvalidXml,
                $"The XML for page {PageId} doesn't match the OneNote 2013 schema at {SchemaPlaces(problem.Schema ?? [])}, so nothing was written."),
            PageWriteProblemKind.PageIdMismatch => Invalid(
                $"The XML's root isn't a one:Page whose ID is the pageId argument ({PageId}), so nothing was written.",
                UpdatePageContentWrite.PageIdUserAction),
            PageWriteProblemKind.UnknownObjectId => new OneNoteException(
                ErrorCode.UnknownObjectId,
                Named(
                    $"Page {PageId} has no {IdList(ids)}, which the XML sends, so nothing was written.",
                    $"{N(ids.Count)} objectID(s) the XML sends aren't on page {PageId}, so nothing was written.")),
            PageWriteProblemKind.WrongElement => Invalid(
                Named(
                    $"On page {PageId}, {IdList(ids)} is sent on a different kind of element than the page has, so nothing was written.",
                    $"On page {PageId}, {N(ids.Count)} objectID(s) are sent on a different kind of element than the page has, so nothing was written."),
                UpdatePageContentWrite.WrongElementUserAction),
            PageWriteProblemKind.RemovalNotAnOe => Invalid(
                Named(
                    $"removeObjectIds names {IdList(ids)}, which isn't an OE inside an Outline this call sends to page {PageId}, so nothing was written.",
                    $"removeObjectIds names {N(ids.Count)} objectID(s) that aren't OEs inside an Outline this call sends to page {PageId}, so nothing was written."),
                UpdatePageContentWrite.RemovalUserAction),
            PageWriteProblemKind.RemovalAlsoSent => Invalid(
                Named(
                    $"removeObjectIds names {IdList(ids)}, which the XML also sends to page {PageId}, so nothing was written.",
                    $"removeObjectIds names {N(ids.Count)} objectID(s) that the XML also sends to page {PageId}, so nothing was written."),
                UpdatePageContentWrite.RemovalUserAction),
            PageWriteProblemKind.OeMoved => Invalid(
                Named(
                    $"On page {PageId}, OE or other element {IdList(ids)} is sent under a different Outline than the one it is in, so nothing was written.",
                    $"On page {PageId}, {N(ids.Count)} OE(s) or other element(s) are sent under a different Outline than the one they are in, so nothing was written."),
                UpdatePageContentWrite.MovedUserAction),
            PageWriteProblemKind.EmptyOutline => Invalid(
                Named(
                    $"On page {PageId}, Outline {IdList(ids)} is sent with no OE, and an Outline can't be empty, so nothing was written.",
                    $"On page {PageId}, {N(ids.Count)} Outline(s) are sent with no OE, and an Outline can't be empty, so nothing was written."),
                NamesIds
                    ? $"An Outline can't be empty, so update_page_content can't remove its last OE. To delete the whole box, call delete_page_content with objectId {IdList(ids)}{(ids.Count > 1 ? " (one Outline per call)" : string.Empty)} and the read's meta.basis; to keep the box, send at least one OE in it."
                    : UpdatePageContentWrite.EmptyOutlineUserAction),
            PageWriteProblemKind.EmptyOeChildren => Invalid(
                ids.Count == 0
                    ? $"The XML for page {PageId} sends an OE with an empty one:OEChildren, so nothing was written."
                    : Named(
                        $"On page {PageId}, OE {IdList(ids)} is sent with an empty one:OEChildren, so nothing was written.",
                        $"On page {PageId}, {N(ids.Count)} OE(s) are sent with an empty one:OEChildren, so nothing was written."),
                UpdatePageContentWrite.EmptyOeChildrenUserAction),
            _ => Invalid(
                Named(
                    $"On page {PageId}, the sent Outlines leave out OE {IdList(ids)}, which removeObjectIds doesn't name, so nothing was written: an OE left out would be deleted.",
                    $"On page {PageId}, the sent Outlines leave out {N(ids.Count)} OE(s) that removeObjectIds doesn't name, so nothing was written: an OE left out would be deleted."),
                UpdatePageContentWrite.OmittedUserAction),
        };
    }

    /// <summary>Line, position and element name of up to five schema problems, then how many more (Q3).</summary>
    private static string SchemaPlaces(IReadOnlyList<SchemaProblem> problems)
    {
        var places = problems.Take(5).Select(p =>
            string.Create(CultureInfo.InvariantCulture, $"line {p.Line}, position {p.Position}") + (p.DisplayName is { } name ? $" ({name})" : string.Empty));
        var text = string.Join("; ", places);
        return problems.Count > 5 ? string.Create(CultureInfo.InvariantCulture, $"{text}; and {problems.Count - 5} more places") : text;
    }
}

/// <summary>
/// <c>UpdatePageContent</c> as a <see cref="PageWrite"/> (AD-7, AD-17; story 2.9).
/// <list type="bullet">
/// <item>Step 4 (<see cref="PageWriteCheck.Validate"/>): first, a sent Outline with an <c>objectID</c> and no OE, or an OE with an
/// empty <c>one:OEChildren</c>, is <see cref="ErrorCode.InvalidArgument"/> pointing to <c>delete_page_content</c> or to leaving the
/// list out (backlog 51); then the 2013 schema gate (<see cref="ErrorCode.InvalidXml"/>, line,
/// position and element name only; Q3); the root <c>one:Page@ID</c> is <c>pageId</c> (Q1); every sent <c>objectID</c> is
/// on the page (<see cref="ErrorCode.UnknownObjectId"/>); removals name OEs under sent Outlines and aren't also sent;
/// no OE is moved between Outlines (Q4); sent Outlines are whole. Every check runs on the caller's XML; last, the text to
/// send is made from it with <c>z</c> cut from each <c>one:Position</c> (<see cref="SentPositions.WithoutZ"/>; backlog 2) and
/// each style and tag definition its content uses and lacks copied in from step 3's read (<see cref="SentDefinitions.Complete"/>;
/// backlog 45); a reference nothing defines is <see cref="ErrorCode.InvalidArgument"/>.</item>
/// <item>Step 5 (AD-17, Q5): a basis date must be step 3's instant; each sent Outline's hash, and each sent OE's outside a
/// sent Outline (the title's), must equal step 3's, else <see cref="ErrorCode.StaleWrite"/>. A missing date or hash is
/// <c>partialBasis</c>; no basis is <c>noBasis</c>. The caller's date, never the live one, goes to COM, except a date that
/// moved while the basis <c>pageHash</c> matched step 3's: step 3's date goes, with <c>dateMoved</c> (spine AD-17).</item>
/// <item>Step 7: <c>UpdatePageContent</c> with the caller's XML less each <c>one:Position</c>'s <c>z</c> and plus the
/// definitions step 4 added, every other byte unchanged (AD-4), and <c>force: false</c>.</item>
/// <item>Read-back: <see cref="PageWriteCheck.CompareReadBack"/> against the text sent; <c>readBackDiffers</c>, <c>imageLost</c>,
/// <c>mediaLost</c>, <c>readBackFailed</c>, and <c>meta.basis</c> from the re-read (Q2).</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UpdatePageContentWrite : PageXmlWrite
{
    /// <summary>The tool's name, recorded in the journal entry.</summary>
    public const string OperationName = "update_page_content";

    public const string OmittedUserAction =
        "update_page_content replaces the whole OE list of every Outline it sends: an OE left out is deleted. Send every OE that "
        + "get_page_content shows under each Outline you send (nested and table-cell OEs too, each with its objectID), or name the "
        + "OEs to delete in removeObjectIds. Re-read the page if you don't have them all.";

    /// <summary>
    /// The userAction of an <see cref="ErrorCode.InvalidXml"/> from OneNote itself at step 7 (backlog 50): OneNote can move the
    /// page's date on a write it refuses, content unchanged (spike 46, 2 of 39 refusals), so a resend on the old basis would be
    /// <see cref="ErrorCode.StaleWrite"/>. The server's own InvalidXml gates run before step 7 and keep their own advice.
    /// </summary>
    public const string RefusedByOneNoteUserAction =
        "OneNote refused the XML. Nothing was written, but OneNote may have moved the page's lastModifiedTime even so. Re-read "
        + "the page (get_page_content), fix the XML on what it holds now, and send it with the new meta.basis.";

    public const string MovedUserAction =
        "OneNote can't move an OE from one Outline to another. Send the OE without its objectID in the Outline it should go to (it "
        + "is added as a new OE), and name its objectID in removeObjectIds while sending the Outline it was in, which removes it there.";

    public const string RemovalUserAction =
        "removeObjectIds may name only OEs inside an Outline this call sends, and never an OE the call also sends. Send the Outline "
        + "that holds each OE you remove, without that OE.";

    public const string PageIdUserAction =
        "The XML's root must be one:Page with ID equal to the pageId argument. Read the page with get_page_content and keep its ID unchanged.";

    public const string WrongElementUserAction =
        "Send each objectID on the same kind of element it has in get_page_content's XML.";

    public const string ReadFirstUserAction =
        "Read the page with get_page_content first: that asks the user for the section's read grant. Then write with its meta.basis. "
        + "Without that grant, a write here may carry only basis.lastModifiedTime and new content: no hashes, no objectIDs, no removeObjectIds, "
        + "no attribute on one:Page but ID, and directly under it only Outline, Image, InkDrawing, InsertedFile and MediaFile, with the "
        + "QuickStyleDefs and TagDefs they use, which the server can't add from the page there (so no Title, not even on a page you just created: the user can type it in OneNote).";

    public const string PathUserAction =
        "Name a file by its full local path (such as C:\\folder\\file.png), never a network, device or relative path, and with no control, invisible or wildcard characters; if you have no such path, ask the user for a local copy at a plain local path.";

    public const string LinkUserAction =
        "Write a link to a file or a network share with the target's plain characters (percent-encoding only spaces and other characters a URL can't hold), or send the text without the link.";

    public const string HtmlBlockUserAction =
        "HTML blocks can't be written yet; send the content as text (one:T) or an inline image (one:Data).";

    public const string RefusedHtmlUserAction =
        "For now text HTML may use only a, b, br, cite, code, del, em, font, i, ins, p, s, small, span, strike, strong, sub, sup and u, "
        + "with style, lang and dir (plus href on a, and face, size and color on font); no comments, except an equation in OneNote's own form, <!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\">...</math><![endif]-->, holding MathML presentation markup with no URL: one sent back as read, or a new one. "
        + "A link must be an absolute http, https or mailto URL, an in-page onenote:# link, an onenote: link to a OneDrive or SharePoint notebook, "
        + "an onenote: link to a notebook on a local drive or a network share (onenote:///C:/... or onenote:///\\\\server\\share\\..., or OneNote's copied form onenote:Section.one#...&base-path=...), "
        + "or a file link (file:///C:/... or file://server/share/...), written exactly as OneNote writes them; the user confirms a new link to a file or a network share in a dialog. "
        + "Style may use no CSS function but rgb()/hsl() colours. To insert a file or an image from disk, name it by its full local path (one:InsertedFile pathSource, or one:Image holding one:File path; the user confirms it in a dialog).";

    public const string ReadBackWithheldUserAction =
        "To see what OneNote kept, read the page with get_page_content, which asks the user for the section's read grant.";

    public const string DoctypeUserAction =
        "Send the page XML without a <!DOCTYPE ...> declaration, starting at the one:Page root as get_page_content returns it.";

    /// <summary>
    /// The userAction of an OE holding a table that came back under a new objectID (backlog 52): OneNote does that on every
    /// write of the OE's Outline, even unchanged (spike 46; live check 2026-12-03), so it isn't a failure.
    /// </summary>
    public const string TableOeUserAction =
        "Nothing is wrong: use the new objectID from now on (meta.basis has it too). No re-read is needed for this.";

    public const string ReadBackUserAction =
        "Re-read the page (get_page_content) to see what OneNote kept; a quickStyleIndex is reported only when the style it names differs from the one sent.";

    public const string UndefinedWithoutReadGrantUserAction =
        "Without the section's read grant, send a one:QuickStyleDef for every quickStyleIndex and a one:TagDef for every one:Tag index your new content uses "
        + "(one:TagDef elements first, then one:QuickStyleDef, before the Outlines), or leave those attributes out.";

    public const string EmptyOutlineUserAction =
        "An Outline can't be empty, so update_page_content can't remove its last OE. To delete the whole box, call delete_page_content "
        + "with that one:Outline's objectID as objectId and the read's meta.basis, one Outline per call; to keep the box, send at least one OE in it.";

    public const string EmptyOeChildrenUserAction =
        "A one:OEChildren can't be empty. To remove every nested OE under an OE, send that OE without its one:OEChildren and name "
        + "the nested OEs in removeObjectIds; the OE itself is kept.";

    public const string SentPositionsUserAction =
        "Send each one:Position as get_page_content returns it, or leave out its z attribute, which the server never sends; then retry.";

    private readonly string xml;
    private readonly PageWriteBasis? basis;
    private readonly IReadOnlyList<string> removeObjectIds;
    public UpdatePageContentWrite(
        PageWriteServices services,
        string correlationId,
        string pageId,
        string xml,
        PageWriteBasis? basis,
        IReadOnlyList<string>? removeObjectIds,
        DateTimeOffset callStart)
        : base(services, correlationId, OperationName, pageId, callStart)
    {
        this.xml = xml ?? string.Empty;
        this.basis = basis;
        // A null name is refused like any name that isn't an OE under a sent Outline.
        this.removeObjectIds = [.. (removeObjectIds ?? []).Select(id => id ?? string.Empty)];
    }

    /// <summary>
    /// AD-17 as amended by 5.2 (Phill, 2026-11-12, story 2.9 security review): without a read grant, a write may carry only
    /// a basis date and new content (backlog 37: the root's <c>ID</c>, new content and style and tag definitions, nothing else
    /// page-level: <see cref="PageWriteScan.SendsPageLevelItem"/>). Any element hash (<c>pageHash</c> included), any <c>objectID</c> in the XML, or any
    /// <c>removeObjectIds</c> entry is <see cref="ErrorCode.ReadNotGranted"/>, before the page is read: "existing" can't be
    /// tested then, and each would be an oracle. The message names the section's ID only (AD-21).
    /// </summary>
    protected override void CheckWithoutReadGrant(string sectionId)
    {
        var hashes = basis is { PageHash: not null } || basis?.ElementHashes is { Count: > 0 };
        if (hashes || removeObjectIds.Count > 0 || PageWriteScan.SendsObjectId(xml) || PageWriteScan.SendsPageLevelItem(xml))
        {
            throw new OneNoteException(
                ErrorCode.ReadNotGranted,
                $"Section {sectionId} is protected (password-protected, or under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder) and has no read grant, so a write to it may carry only a basis lastModifiedTime and new content: no hashes, no objectIDs, no removeObjectIds, and no title or other page-level item. Nothing was written.",
                userAction: ReadFirstUserAction);
        }
    }

    /// <summary>
    /// The HTML stopgap's refusal for <paramref name="sentXml"/>, or null when it passes (see <see cref="PageWriteScan.HtmlProblems"/>).
    /// <paramref name="subject"/> opens the message, such as "The XML for page {ID}". Shared with <c>restore_from_journal</c>
    /// (Phill, 2026-11-13), so a journal entry is refused with the same code, message and user action as a page write.
    /// </summary>
    public static OneNoteException? HtmlRefusal(string sentXml, string? readXml, string subject)
    {
        var (blocks, refused) = PageWriteScan.HtmlProblems(sentXml, readXml);
        if (blocks > 0)
        {
            return Invalid(
                string.Create(CultureInfo.InvariantCulture, $"{subject} sends {blocks} new or changed one:HTMLBlock element(s), which page writes don't accept yet, so nothing was written."),
                HtmlBlockUserAction);
        }

        if (refused > 0)
        {
            // GitHub #265: name what the scan found (the first cause in each text), each with its fix, in fixed wording only.
            // The two scans run apart, so a regex timeout in only one can leave no cause; then the sentence is left out.
            var causes = PageWriteScan.RefusedHtmlCauses(sentXml, readXml);
            var found = causes.Count == 0 ? string.Empty : " Found (the first problem in each text): " + string.Join(' ', causes.Select(HtmlRefusalFix));
            return Invalid(
                string.Create(CultureInfo.InvariantCulture, $"{subject} has {refused} new or changed text(s) whose HTML page writes don't accept yet, so nothing was written.{found}"),
                RefusedHtmlUserAction);
        }

        return null;
    }

    /// <summary>
    /// One fixed sentence per <see cref="HtmlRefusalCause"/> (GitHub #265): what the scan found and how to fix it. Never holds
    /// anything from the page.
    /// </summary>
    internal static string HtmlRefusalFix(HtmlRefusalCause cause) => cause switch
    {
        HtmlRefusalCause.Entity => "An entity reference that doesn't decode (or text that still changes after five rounds of decoding): write the character itself or a numeric reference such as &#233;.",
        HtmlRefusalCause.Equation => "An equation that isn't in OneNote's own form or holds more than MathML presentation markup: send it as OneNote wrote it, with no URL or other markup inside.",
        HtmlRefusalCause.Comment => "A comment, declaration or processing instruction (<! or <?): remove it; only an equation in OneNote's own form may stay. Markup sent escaped (&lt;...&gt;) is checked as markup too; to show a < in text, put a space after it.",
        HtmlRefusalCause.NonAsciiTagStart => "A < or </ right before a non-ASCII letter (sent as is or escaped as &lt;): put a space after the < or </.",
        HtmlRefusalCause.EndTag => "An end tag that isn't exactly an allowed tag's name followed by >: close only allowed tags, with nothing else inside the end tag. Markup sent escaped (&lt;...&gt;) is checked as markup too; to show a < in text, put a space after it.",
        HtmlRefusalCause.Tag => "A tag outside the allowed list: use only the tags the user action lists, or plain text. Markup sent escaped (&lt;...&gt;) is checked as markup too; to show a < in text, put a space after it.",
        HtmlRefusalCause.Attribute => "An attribute outside the allowed list: use only style, lang and dir, plus href on a, and face, size and color on font.",
        HtmlRefusalCause.AttributeBacktick => "An attribute value with a backtick: remove it from the value.",
        HtmlRefusalCause.FileOutsideLink => "A file: URL outside a link's href, such as a link whose visible text is its file: URL: show the path itself (a full path is fine as text) or a name as the link text instead.",
        HtmlRefusalCause.FileLinkBackslash => "A backslash in a file: link: write the path with / separators, as file:///C:/folder/file.txt or file://server/share/file.txt.",
        HtmlRefusalCause.FileLinkForm => "A file: link in a form the check doesn't allow: write file:///C:/... for a local drive or file://server/share/... for a network share, with no query, fragment or &.",
        HtmlRefusalCause.OneNoteLinkForm => "An onenote: link in a form the check doesn't allow: write it exactly as OneNote writes it, for example as get_hyperlink_to_object returns it.",
        HtmlRefusalCause.Link => "A link that isn't an absolute http, https or mailto URL: use an absolute web or mail URL, or drop the link and keep its text.",
        HtmlRefusalCause.Css => "A style with a CSS function other than an rgb()/hsl() colour, a backslash escape or an at-rule: use plain CSS values.",
        HtmlRefusalCause.ScanTimedOut => "Text the check couldn't finish scanning in time: send it shorter or simpler, or split it across texts.",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, null),
    };

    public override Task CheckBasisAsync(CancellationToken ct)
    {
        ExpectedLastModified = CheckBasis(basis, ValidatedHashTargets, allowMovedDate: true);
        return Task.CompletedTask;
    }

    /// <summary>Step 1.1: the sent XML parsed with DTDs prohibited; a DOCTYPE or broken XML is <see cref="ErrorCode.InvalidXml"/>.</summary>
    protected override void CheckSentXml()
    {
        if (PageWriteScan.ParseProblem(xml) is { } parse)
        {
            throw Refusal(new PageWriteProblem(PageWriteProblemKind.InvalidXml, [], [parse]));
        }
    }

    /// <summary>The caller's XML, whatever was read.</summary>
    protected override string PageXml(string? read) => xml;

    protected override IReadOnlyCollection<string> RemovedObjectIds => removeObjectIds;

    /// <summary><c>mediaLost</c>'s userAction: unlike an image's, a media file's bytes aren't in the journal entry (AD-8).</summary>
    private const string MediaLostUserAction =
        "Re-read the page first (get_page_content), or, if you can't read it, ask the user to look at it in OneNote, before adding the recording again: for a new Outline, if someone else changed the page, this count may be of another Outline and the recording may be there. Tell the user. If it is gone and this write added it, add it again from the original file. If it was on the page before this write, restore_from_journal may bring it back in a new page, but only while OneNote's temporary copy of it exists: the journal entry doesn't hold the audio.";

    /// <summary>
    /// A page read-back's findings as warnings, for <c>update_page_content</c> and <c>restore_from_journal</c> (backlog 61):
    /// each named, capped per code, when <paramref name="namesIds"/>; else counts only (AD-7, AD-21). A finding with a
    /// position (<see cref="ReadBackDiff.OeIndex"/>, a restore's) names it instead of an <c>objectID</c>. <paramref name="userAction"/>
    /// replaces <see cref="ReadBackUserAction"/> on <c>readBackDiffers</c> (restore's, backlog 61).
    /// </summary>
    internal static IReadOnlyList<ToolWarning> ReadBackWarnings(string pageId, bool namesIds, IReadOnlyList<ReadBackDiff> diffs, string? userAction = null)
    {
        ArgumentNullException.ThrowIfNull(diffs);
        if (diffs.Count == 0)
        {
            return [];
        }

        if (!namesIds)
        {
            return CountsOnly(pageId, diffs, userAction ?? ReadBackUserAction);
        }

        return Capped(diffs.Select(diff => diff.Kind switch
        {
            ReadBackDiffKind.AttributeDiffers => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                AttributeDiffersMessage(pageId, diff),
                userAction ?? ReadBackUserAction),
            ReadBackDiffKind.ObjectIdChanged when diff is { HoldsTable: true, NewObjectId: { } tableOeId } => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                $"On page {pageId}, OE {diff.ObjectId} holds a table and came back as {tableOeId}, as expected: OneNote gives the OE that holds a table a new objectID whenever its Outline is written. This alone doesn't mean anything was lost: anything else that differs is reported separately.",
                TableOeUserAction),
            ReadBackDiffKind.ObjectIdChanged => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                diff.NewObjectId is { } newId
                    ? $"On page {pageId}, OE {diff.ObjectId} came back as {newId}: OneNote deleted it and re-created it under a new objectID."
                    : $"On page {pageId}, OE {diff.ObjectId} came back without an objectID.",
                userAction ?? ReadBackUserAction),
            ReadBackDiffKind.Missing => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                $"On page {pageId}, {diff.ObjectId} was sent but isn't on the page after the write.",
                userAction ?? ReadBackUserAction),
            ReadBackDiffKind.OeCountDiffers when Container(diff) is { } container => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                $"On page {pageId}, {container} came back with a different number of OEs than were sent, so none of its OEs' styles were compared.",
                userAction ?? ReadBackUserAction),
            ReadBackDiffKind.OeCountDiffers => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                $"On page {pageId}, Outline {diff.ObjectId} came back with a different number of OEs than were sent, so its remaining OEs weren't compared.",
                userAction ?? ReadBackUserAction),
            ReadBackDiffKind.OutlineCountDiffers => new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                string.Create(CultureInfo.InvariantCulture, $"On page {pageId}, {diff.OutlinesAfter} Outline(s) came back where {diff.SentOutlines} were sent, so only the first {Math.Min(diff.SentOutlines, diff.OutlinesAfter)} were compared, by position."),
                userAction ?? ReadBackUserAction),
            ReadBackDiffKind.MediaLost => new ToolWarning(
                ToolWarnings.MediaLost,
                string.Create(CultureInfo.InvariantCulture, $"On page {pageId}, Outline {diff.ObjectId} was sent with {diff.SentMedia} media file(s) (recordings) and has {diff.MediaAfter} after the write."),
                MediaLostUserAction),
            _ => new ToolWarning(
                ToolWarnings.ImageLost,
                string.Create(CultureInfo.InvariantCulture, $"On page {pageId}, Outline {diff.ObjectId} was sent with {diff.SentImages} image(s) and has {diff.ImagesAfter} after the write."),
                "Re-read the page (get_page_content). The recovery journal entry for this write holds the page as it was before."),
        }));
    }

    /// <summary>A restore's finding's container (backlog 61): "the title" or "Outline n"; null for a finding with no position.</summary>
    private static string? Container(ReadBackDiff diff) => diff switch
    {
        { InTitle: true } => "the title",
        { OutlineIndex: { } outline } => string.Create(CultureInfo.InvariantCulture, $"Outline {outline}"),
        _ => null,
    };

    /// <summary>What a finding is on: a restore's position ("Outline n, line m", backlog 61), else its <c>objectID</c>.</summary>
    private static string Subject(ReadBackDiff diff) =>
        Container(diff) is { } container && diff.OeIndex is { } line
            ? string.Create(CultureInfo.InvariantCulture, $"{container}, line {line}")
            : diff.ObjectId;

    /// <summary>
    /// An <see cref="ReadBackDiffKind.AttributeDiffers"/> message: for a <c>style</c> diff, the CSS property and both values,
    /// which come from the <c>style</c> attribute and never from page text (backlog 60, AD-9); else the attribute's name.
    /// </summary>
    private static string AttributeDiffersMessage(string pageId, ReadBackDiff diff) => diff switch
    {
        { Property: { } property, SentValue: { } sent, ReadValue: { } read } =>
            $"On page {pageId}, OneNote changed the style property {property} sent on {Subject(diff)}: sent {sent}, read back {read}.",
        { Property: { } property, SentValue: { } sent } =>
            $"On page {pageId}, OneNote didn't apply the style property {property} sent on {Subject(diff)}: sent {sent}, not read back.",
        { Property: { } property, ReadValue: { } read } =>
            $"On page {pageId}, OneNote added the style property {property} on {Subject(diff)}: not sent, read back {read}.",
        _ => $"On page {pageId}, OneNote changed or didn't apply the attribute {diff.Attribute} sent on {Subject(diff)}.",
    };

    /// <summary>The read-back's findings as counts only, for a protected section with no read grant (AD-7, AD-21), or a protected restore (backlog 61).</summary>
    private static List<ToolWarning> CountsOnly(string pageId, IReadOnlyList<ReadBackDiff> diffs, string userAction)
    {
        var result = new List<ToolWarning>();
        int Count(ReadBackDiffKind kind) => diffs.Count(d => d.Kind == kind);
        var parts = new List<string>();
        void Part(int n, string what)
        {
            if (n > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{n} {what}"));
            }
        }

        Part(Count(ReadBackDiffKind.AttributeDiffers), "style or attribute difference(s) OneNote changed, added or didn't apply");
        Part(Count(ReadBackDiffKind.ObjectIdChanged), "OE(s) re-created under a new objectID");
        Part(Count(ReadBackDiffKind.Missing), "sent element(s) missing after the write");
        Part(diffs.Count(d => d is { Kind: ReadBackDiffKind.OeCountDiffers, InTitle: false }), "Outline(s) whose OEs came back in another number");
        Part(diffs.Count(d => d is { Kind: ReadBackDiffKind.OeCountDiffers, InTitle: true }), "title whose OEs came back in another number");
        Part(Count(ReadBackDiffKind.OutlineCountDiffers), "difference(s) in the number of Outlines");
        if (parts.Count > 0)
        {
            result.Add(new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                $"After the write, page {pageId} differs from what was sent: {string.Join(", ", parts)}.",
                userAction));
        }

        var lost = diffs.Where(d => d.Kind == ReadBackDiffKind.ImageLost).ToList();
        if (lost.Count > 0)
        {
            result.Add(new ToolWarning(
                ToolWarnings.ImageLost,
                string.Create(CultureInfo.InvariantCulture, $"After the write, {lost.Count} sent Outline(s) on page {pageId} have {lost.Sum(d => d.SentImages - d.ImagesAfter)} fewer image(s) than were sent."),
                "Re-read the page if you can. The recovery journal entry for this write holds the page as it was before."));
        }

        var lostMedia = diffs.Where(d => d.Kind == ReadBackDiffKind.MediaLost).ToList();
        if (lostMedia.Count > 0)
        {
            result.Add(new ToolWarning(
                ToolWarnings.MediaLost,
                string.Create(CultureInfo.InvariantCulture, $"After the write, {lostMedia.Count} sent Outline(s) on page {pageId} have {lostMedia.Sum(d => d.SentMedia - d.MediaAfter)} fewer media file(s) (recordings) than were sent."),
                MediaLostUserAction));
        }

        return result;
    }
}

/// <summary>
/// <c>DeletePageContent</c> as a <see cref="PageWrite"/> (AD-7, AD-17; story 2.10): deletes one Outline from a page.
/// <list type="bullet">
/// <item>Steps 1 and 3: in a password-protected section, a read grant for it held at the call's start (a <c>once</c>
/// grant included, never asking) is required; without one, <see cref="ErrorCode.ReadNotGranted"/> before the write-grant
/// dialog and before the page is read (Phill, 2026-11-12, 2.10 plan Q1). So every message here may name IDs.</item>
/// <item>Step 4 (<see cref="PageWriteCheck.DeleteTarget"/>): an <c>objectId</c> not on the page is
/// <see cref="ErrorCode.UnknownObjectId"/>; one on the page that isn't a <c>one:Outline</c> is
/// <see cref="ErrorCode.InvalidArgument"/> with <see cref="NotAnOutlineUserAction"/> (AD-7).</item>
/// <item>Step 5 (AD-17): the basis date and the deleted Outline's hash only; the caller's date goes to COM, except a date
/// that moved while the basis <c>pageHash</c> matched step 3's: step 3's date goes, with <c>dateMoved</c>.</item>
/// <item>Step 7: <c>DeletePageContent</c> with that date and <c>force: false</c>.</item>
/// <item>Read-back: the Outline is gone, else <c>readBackDiffers</c>; <c>readBackFailed</c>; and <c>meta.basis</c> from
/// the re-read (Q3).</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DeletePageContentWrite : PageWrite
{
    /// <summary>The tool's name, recorded in the journal entry.</summary>
    public const string OperationName = "delete_page_content";

    public const string NotAnOutlineUserAction =
        "delete_page_content deletes whole Outlines only: pass the objectID of a one:Outline from get_page_content. To delete an OE, "
        + "send its Outline with update_page_content and name the OE in removeObjectIds. Images and ink can't be deleted in this version.";

    public const string ReadFirstUserAction =
        "In a protected section, delete_page_content needs a read grant for the section. Read the page with get_page_content first "
        + "(it asks the user for the grant), then call delete_page_content again with the meta.basis from that read.";

    public const string StillThereUserAction =
        "Re-read the page (get_page_content) to see whether the Outline is still there.";

    private readonly string objectId;
    private readonly PageWriteBasis? basis;
    private string? expectedLastModified;

    public DeletePageContentWrite(
        PageWriteServices services,
        string correlationId,
        string pageId,
        string objectId,
        PageWriteBasis? basis,
        DateTimeOffset callStart)
        : base(services, correlationId, OperationName, pageId, callStart)
    {
        this.objectId = objectId ?? string.Empty;
        this.basis = basis;
    }

    /// <summary>
    /// Step 1 in the order AD-7 sets (as amended by 5.2): the no-prompt read-grant check first, so the user is never asked
    /// for a write grant for a delete that would fail without the read grant; then the notebook's write grant.
    /// </summary>
    public override async Task AuthorizeAsync(CancellationToken ct)
    {
        var (granted, sectionId) = await ReadGrantAtStartAsync(ct).ConfigureAwait(false);
        if (!granted)
        {
            CheckWithoutReadGrant(sectionId ?? string.Empty);
        }

        await base.AuthorizeAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Q1 (Phill, 2026-11-12): in a protected section with no read grant at the call's start, a delete is always
    /// <see cref="ErrorCode.ReadNotGranted"/>, before the page is read: it names an existing <c>objectID</c> and compares
    /// that Outline's hash, so it would be an oracle. Never asks.
    /// </summary>
    protected override void CheckWithoutReadGrant(string sectionId) =>
        throw new OneNoteException(
            ErrorCode.ReadNotGranted,
            $"Section {sectionId} is protected (password-protected, or under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder), and {Operation} there needs a read grant for it held when the call starts, so nothing was read or written.",
            userAction: ReadFirstUserAction);

    public override void Validate()
    {
        switch (XmlReads.Readable(() => PageWriteCheck.DeleteTarget(BasicXml, objectId), $"GetPageContent({PageId})"))
        {
            case DeleteTargetKind.Unknown:
                throw new OneNoteException(
                    ErrorCode.UnknownObjectId,
                    $"Page {PageId} has no {objectId}, so nothing was deleted.");
            case DeleteTargetKind.NotAnOutline:
                throw Invalid($"On page {PageId}, {objectId} isn't an Outline, so nothing was deleted.", NotAnOutlineUserAction);
        }
    }

    public override Task CheckBasisAsync(CancellationToken ct)
    {
        expectedLastModified = CheckBasis(basis, [objectId], allowMovedDate: true);
        return Task.CompletedTask;
    }

    /// <summary>Q1 (b), backlog 40: when the Outline deleted holds an attachment or recording, the whole page's files are kept.</summary>
    protected override bool CopiesFiles =>
        XmlReads.Readable(() => PageWriteCheck.HoldsFiles(BasicXml, objectId), $"GetPageContent({PageId})");

    public override async Task<PageWriteResult> CallAsync(CancellationToken ct)
    {
        await CallNamingEntryAsync(() => Services.Gateway.DeletePageContentAsync(PageId, objectId, expectedLastModified ?? string.Empty, ct)).ConfigureAwait(false);
        return new PageWriteResult(null, [.. Warnings]);
    }

    public override async Task<PageWriteResult> AfterCallAsync(PageWriteResult result, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        var after = await Services.Gateway.GetPageContentAsync(PageId, PageInfo.Basic, ct).ConfigureAwait(false);
        var stillThere = XmlReads.Readable(() => PageWriteCheck.StillPresent(after, objectId), $"GetPageContent({PageId})");
        var afterBasis = NamesIds ? PageBasisResult.From(XmlReads.Readable(() => PageBasis.From(after), $"GetPageContent({PageId})")) : null;
        return new PageWriteResult(afterBasis, stillThere
            ? [.. result.Warnings, new ToolWarning(
                ToolWarnings.ReadBackDiffers,
                $"On page {PageId}, Outline {objectId} is still on the page after the delete.",
                StillThereUserAction)]
            : result.Warnings);
    }
}
