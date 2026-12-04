using System.Globalization;
using System.Runtime.Versioning;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>CreateNewPage</c>: adds an empty page to a section, through the write pipeline (AD-7) as a <c>Create</c>. Step 1
/// needs the write grant of the section's notebook (AD-6); in a password-protected section that grant alone suffices,
/// and no read-grant dialog is ever raised (AD-21). Step 3 reads the section at <c>self</c>; step 4 refuses an ID that
/// isn't a section, or a section in the recycle bin, with <see cref="ErrorCode.ObjectNotFound"/> (Phill, 2026-11-10, 2.4
/// plan Q8), and a locked section with <see cref="ErrorCode.SectionLocked"/>, before COM. The new page's ID is
/// <c>meta.pageId</c> (Q2). It is returned in a protected section too: the model made the page, and the ID reveals
/// nothing inside the section. Messages carry IDs only (AD-9).
/// <para>
/// With <c>parentPageId</c> (story 3.14; E10, Q5): the new page becomes a subpage of that page, which must be a live page of
/// the section below level 3, else <see cref="ErrorCode.InvalidArgument"/> before COM. In a protected section the call also
/// needs the section's read grant, held at the call's start and never prompted for (Q1 a), else
/// <see cref="ErrorCode.ReadNotGranted"/>. Step 6 takes a <c>hierarchy</c> journal entry of the section
/// (<c>meta.journalEntryId</c>), and step 7, after <c>CreateNewPage</c> and still under the lock, sends one
/// <c>UpdateHierarchy</c> that puts the new page just after the parent's subpages at the parent's level plus one. If that
/// placement fails for any reason the page stands, top-level and last, with the warning <c>subpageNotPlaced</c> (Q4). An
/// empty <c>parentPageId</c> counts as none.
/// </para>
/// <para>
/// With <c>title</c> (backlog 43): plain text, HTML-escaped by the server. Step 1 refuses, before COM and with no page made,
/// a title with <c>blankPageNoTitle</c>, one over <see cref="PageTitle.MaxLength"/> characters, and one with a line break or
/// another control or format character (<see cref="ErrorCode.InvalidArgument"/>, echoing nothing of the text; Q1 a, Q2 a).
/// An empty title counts as none. Step 7, after <c>CreateNewPage</c> and before any subpage placement, still under the lock:
/// one read of the new page for its date (the call's own page, so no read grant is needed, as restore does, AD-17), then one
/// <c>UpdatePageContent</c> of an ID-less <c>one:Title</c> (AD-16's gate first). A title already holding text (a template's, or
/// one the user typed meanwhile) is left alone (Q3 a). Any failure is the warning <c>titleNotSet</c>, never an error and never a retry (Q4 a); the page
/// stands. After step 7, one re-read: a title that differs is <c>readBackDiffers</c>, a failed re-read <c>readBackFailed</c>
/// (Q5 a). It stays a <c>Create</c> with no journal entry for the title (Q6 a). The title's text is never in a message,
/// a warning or a log.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CreatePageUseCase(IOneNoteGateway gateway, WriteAccess access, WritePipeline pipeline, ReadAccess? readAccess, HierarchySnapshot? snapshot) : IUseCase
{
    public const string OperationName = "create_page";

    /// <summary>What to do when <c>sectionId</c> isn't a live section's ID.</summary>
    public const string NotASectionUserAction =
        "create_page needs the ID of a section that isn't in the recycle bin. Read the hierarchy (get_hierarchy with scope sections) and pass a one:Section ID.";

    /// <summary>What to do about a <c>parentPageId</c> the server refuses.</summary>
    public const string ParentUserAction =
        "Pass as parentPageId the ID of a page in the section given as sectionId, at level 1 or 2 (a page at level 3 can't take a subpage). Read the section with get_hierarchy (scope children) for its pages and their levels, or leave parentPageId out to add a top-level page.";

    /// <summary>What to do about a subpage in a password-protected section without a read grant (3.14 Q1 a).</summary>
    public const string ProtectedParentUserAction =
        "Leave parentPageId out to add a top-level page to the password-protected section. Adding it as a subpage needs a read grant for that section, held when the call starts: ask the user whether to grant it (they can run the grant command with --read-section, or accept the dialog that appears when you read one of its pages with get_page_content in a client that supports it), then retry. Never run the grant command yourself.";

    /// <summary>What to do after <c>subpageNotPlaced</c> (3.14 Q4).</summary>
    public const string NotPlacedUserAction =
        "Tell the user. To make it a subpage now, read the section with get_hierarchy (scope children), then move the page after the parent's subpages with reorder_hierarchy_children and set its level with set_page_level.";

    /// <summary>What to do about a title the server refuses (backlog 43 Q1 a, Q2 a).</summary>
    public const string TitleUserAction =
        "Pass title as one line of plain text of at most 1,000 characters, with no line breaks, tabs or other control or invisible format characters, and a style that has a title line (blankPageWithTitle, the default, or default); or leave title out.";

    /// <summary>What to do after a <c>titleNotSet</c> that left the page without the title (backlog 43 Q4 a).</summary>
    public const string TitleNotSetUserAction =
        "Tell the user: the page exists, so don't create it again. They can type the title in OneNote; or, if you can read the page (get_page_content), set its title with update_page_content.";

    /// <summary>What to do after a <c>titleNotSet</c> whose write was sent and failed ambiguously.</summary>
    public const string TitleMayBeSetUserAction =
        "Tell the user: the page exists, so don't create it again. Check its title before setting it again: read the page (get_page_content), or ask the user to look at it in OneNote if you can't read it.";

    /// <summary>
    /// What to do after a <c>titleNotSet</c> because the page's title already held text, or the page changed after the server
    /// read it (OneNote's <c>StaleWrite</c>): the user may have typed a title, which must never be overwritten.
    /// </summary>
    public const string TitleKeptUserAction =
        "Tell the user: the page exists, so don't create it again, and it kept the title it has, which the user may have typed. Don't overwrite it: change the title only if the user asks, after reading the page (get_page_content) or, if you can't read it, asking the user to look at it in OneNote.";

    /// <summary>What to do after a placement skipped because the title write may still be running (backlog 43 review).</summary>
    public const string PlacementSkippedUserAction =
        "Tell the user. Once OneNote responds again, read the section with get_hierarchy (scope children), then, if the user still wants it, move the page after the parent's subpages with reorder_hierarchy_children and set its level with set_page_level.";

    /// <summary>What to do after the title read back differs or couldn't be re-read (backlog 43 Q5 a).</summary>
    public const string TitleReadBackUserAction =
        "Read the page (get_page_content), or ask the user to look at it in OneNote if you can't read it, to see the title OneNote kept.";

    /// <summary>The steps 1 to 7 of <c>create_page</c> without a parent, as before story 3.14.</summary>
    public CreatePageUseCase(IOneNoteGateway gateway, WriteAccess access, WritePipeline pipeline)
        : this(gateway, access, pipeline, null, null)
    {
    }

    public OperationClass Class => OperationClass.Create;

    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string sectionId, NewPageStyle style, CancellationToken ct) =>
        ExecuteAsync(context, sectionId, style, null, null, ct);

    /// <summary>A new page in <paramref name="sectionId"/>, as a subpage of <paramref name="parentPageId"/> when one is given.</summary>
    public Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string sectionId, NewPageStyle style, string? parentPageId, CancellationToken ct) =>
        ExecuteAsync(context, sectionId, style, parentPageId, null, ct);

    /// <summary>
    /// A new page in <paramref name="sectionId"/>, as a subpage of <paramref name="parentPageId"/> when one is given, with
    /// <paramref name="title"/> as its title when one is given (backlog 43).
    /// </summary>
    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string sectionId, NewPageStyle style, string? parentPageId, string? title, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parent = string.IsNullOrEmpty(parentPageId) ? null : parentPageId;
        // Backlog 43 Q2 a: an empty or whitespace-only title counts as none.
        var titleText = string.IsNullOrWhiteSpace(title) ? null : title;
        if (parent is not null && (readAccess is null || snapshot is null))
        {
            throw new InvalidOperationException("create_page with parentPageId needs the read access check and the hierarchy snapshot.");
        }

        var operation = new CreatePage(gateway, access, readAccess, snapshot, context.CorrelationId, sectionId ?? string.Empty, style, parent, titleText);
        var result = await pipeline.RunAsync(context, operation, ct).ConfigureAwait(false);
        return new ToolSuccess(
            null,
            new ToolMeta(context.CorrelationId, PageId: result.PageId, JournalEntryId: operation.JournalEntryId?.ToString("D", CultureInfo.InvariantCulture)),
            result.Warnings);
    }

    /// <summary>Backlog 43's step-1 refusals of a title, before COM: they echo nothing of its text (Q1 a, Q2 a).</summary>
    private static void CheckTitle(NewPageStyle style, string title)
    {
        if (style == NewPageStyle.BlankPageNoTitle)
        {
            throw TitleRefused("create_page was given a title with style blankPageNoTitle, which makes a page without a title line, so no page was created.");
        }

        var (problem, index) = PageTitle.Problem(title);
        switch (problem)
        {
            case PageTitleProblem.TooLong:
                throw TitleRefused(string.Create(CultureInfo.InvariantCulture, $"The title is longer than the {PageTitle.MaxLength} characters allowed (counted as UTF-16 code units, so a character such as most emoji counts as two), so no page was created."));
            case PageTitleProblem.ControlCharacter:
                throw TitleRefused(string.Create(CultureInfo.InvariantCulture, $"The title has a line break or another control or format character at UTF-16 position {index + 1} (counted in code units, as the length is), so no page was created."));
        }
    }

    private static OneNoteException TitleRefused(string message) =>
        new(ErrorCode.InvalidArgument, message, userAction: TitleUserAction, retryable: false);

    private static OneNoteException NotASection(string sectionId, string why) =>
        new(ErrorCode.ObjectNotFound, $"Object {sectionId} {why}, so no page was created.", userAction: NotASectionUserAction);

    /// <summary>What a create reports: the new page's ID and, with a parent, the placement's warnings.</summary>
    private sealed record Created(string PageId, IReadOnlyList<ToolWarning> Warnings);

    /// <summary>The <c>Create</c> class's steps for one <c>CreateNewPage</c>, with a title its title write, and with a parent the subpage placement.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class CreatePage(
        IOneNoteGateway gateway,
        WriteAccess access,
        ReadAccess? readAccess,
        HierarchySnapshot? snapshot,
        string correlationId,
        string sectionId,
        NewPageStyle style,
        string? parentPageId,
        string? title) : WriteOperation<Created>
    {
        private readonly DateTimeOffset callStart = readAccess?.Now() ?? DateTimeOffset.MinValue;
        private HierarchyNode? section;
        private string childrenXml = string.Empty;
        private string? createdPageId;

        /// <summary>The pages sent to place the new page (null until placed): the read-back compares against them.</summary>
        private PageLevelResult? placed;

        /// <summary>True once the title's <c>UpdatePageContent</c> returned: the read-back checks it (backlog 43 Q5 a).</summary>
        private bool titleSent;

        /// <summary>True when the title's <c>UpdatePageContent</c> was sent and failed ambiguously: it may still be running (AD-18).</summary>
        private bool titleAbandoned;

        /// <summary>The title read-back's warning, kept so a later placement read-back failure doesn't lose it.</summary>
        private ToolWarning? titleReadBack;

        public override OperationClass Class => OperationClass.Create;

        public override IReadOnlyCollection<string> WrittenPageIds => createdPageId is null ? [] : [createdPageId];

        /// <summary>With a parent, the section's <c>hierarchy</c> entry step 6 stored; null until then, and without a parent.</summary>
        public Guid? JournalEntryId { get; private set; }

        public override string? FailureNote => JournalEntryId is { } entryId
            ? string.Create(CultureInfo.InvariantCulture, $"The section's hierarchy as it was before this create is in journal entry {entryId:D}.")
            : null;

        public override async Task AuthorizeAsync(CancellationToken ct)
        {
            // Backlog 43: the arguments first, so no read, dialog or lock is spent on a call that will be refused.
            if (title is not null)
            {
                CheckTitle(style, title);
            }

            if (parentPageId is not null)
            {
                // Phill, 2026-11-17 (3.14 Fable review): locked, then the read grant, before the write grant, so the user is
                // never shown the write-grant dialog for a call that will be refused. Only the section's own attributes.
                var self = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Self, ct).ConfigureAwait(false);
                var node = XmlReads.Readable(() => HierarchyTarget.Read(self), "GetHierarchy");
                if (node.Kind == HierarchyKind.Section)
                {
                    // D182: a loose section is refused as such first, never as locked or protected (backlog 12's answer).
                    await access.RefuseLooseAsync(sectionId, ct).ConfigureAwait(false);
                    CheckLockedAndReadGrant(node);
                }
            }

            await access.CheckAsync(sectionId, () => NotASection(sectionId, "isn't a section"), ct).ConfigureAwait(false);
            if (parentPageId is not null)
            {
                // 3.14: the refusals against a read made now, so the lock is never taken for one; step 4 checks again.
                var xml = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Children, ct).ConfigureAwait(false);
                CheckParent(xml);
            }
        }

        public override async Task ReadAsync(CancellationToken ct)
        {
            var xml = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Self, ct).ConfigureAwait(false);
            section = XmlReads.Readable(() => HierarchyNode.Root(xml), "GetHierarchy");
            if (parentPageId is not null)
            {
                childrenXml = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Children, ct).ConfigureAwait(false);
            }
        }

        public override void Validate()
        {
            var node = section ?? throw new InvalidOperationException("Validate runs after ReadAsync.");
            if (node.Kind != HierarchyKind.Section)
            {
                throw NotASection(sectionId, "isn't a section");
            }

            if (node.InRecycleBin)
            {
                throw NotASection(sectionId, "is in the recycle bin");
            }

            if (node.Locked)
            {
                throw new OneNoteException(ErrorCode.SectionLocked, $"Section {sectionId} is locked, so no page was created.");
            }

            if (parentPageId is not null)
            {
                CheckParent(childrenXml);
            }
        }

        public override async Task SnapshotAsync(CancellationToken ct)
        {
            if (parentPageId is null)
            {
                return;
            }

            // Step 6 (3.14): the section's hierarchy before the create and the placement (AD-8); a protected one is encrypted.
            JournalEntryId = (await snapshot!.TakeAsync(
                new HierarchySnapshotRequest(correlationId, OperationName, OperationClass.Create, sectionId, childrenXml, readAccess!.Protection()),
                ct).ConfigureAwait(false)).EntryId;
        }

        public override async Task<Created> CallAsync(CancellationToken ct)
        {
            await CallNamingFailureNoteAsync(async () => createdPageId = await gateway.CreateNewPageAsync(sectionId, style, ct).ConfigureAwait(false)).ConfigureAwait(false);
            var created = createdPageId!;

            // Backlog 43 Q4 a: the title before the placement; each failure is its own warning.
            List<ToolWarning> warnings = title is null ? [] : [.. await SetTitleAsync(created, title, ct).ConfigureAwait(false)];
            if (parentPageId is null)
            {
                return new Created(created, warnings);
            }

            // Backlog 43 review: while the title write may still be running in OneNote, nothing more is sent (AD-18).
            if (titleAbandoned)
            {
                return new Created(created, [.. warnings, new ToolWarning(
                    ToolWarnings.SubpageNotPlaced,
                    $"Page {created} was created, but it wasn't made a subpage of page {parentPageId}: the placement was skipped because the title write may still be running in OneNote, so nothing was sent and it is at the end of section {sectionId} at level 1.",
                    PlacementSkippedUserAction)]);
            }

            // Still under the lock (3.14 design note): the placement is part of step 7, so a failure of it is visible as one.
            try
            {
                await PlaceAsync(created, ct).ConfigureAwait(false);
                return new Created(created, warnings);
            }
#pragma warning disable CA1031 // Q4: the page exists; any placement failure (the deadline and a cancel included) is a warning, never an error.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                // Sent but abandoned (a timeout, a cancel, the deadline, a failed call): OneNote may still apply it (AD-9), so
                // the warning says so; the pipeline keeps the lock until the abandoned call settles (AD-3, AD-18).
                var sent = placed is not null && (ex is OperationCanceledException || (ex is OneNoteException one && WritePipeline.IsAmbiguous(one)));
                placed = null;
                var where = sent
                    ? $"so it may or may not have been placed: re-read section {sectionId} to see whether it is a subpage or still at the end at level 1"
                    : $"so it is at the end of section {sectionId} at level 1";
                return new Created(created, [.. warnings, new ToolWarning(
                    ToolWarnings.SubpageNotPlaced,
                    $"Page {created} was created, but it couldn't be made a subpage of page {parentPageId} ({Why(ex)}), {where}.",
                    NotPlacedUserAction)]);
            }
        }

        /// <summary>
        /// Backlog 43, step 7 after the create: the new page read for its date and its title, then one <c>UpdatePageContent</c>
        /// of an ID-less <c>one:Title</c>. Returns the warnings: <c>titleNotSet</c> on any failure (never retried), else the
        /// page-background switch's. The page is this call's own, so it needs no read grant; nothing read leaves the server.
        /// </summary>
        private async Task<IReadOnlyList<ToolWarning>> SetTitleAsync(string created, string text, CancellationToken ct)
        {
            var sending = false;
            try
            {
                var basic = await gateway.GetPageContentAsync(created, PageInfo.Basic, ct).ConfigureAwait(false);
                var (date, existing) = XmlReads.Readable(() => (PageBasis.From(basic).LastModifiedTime, PageTitle.Text(basic)), "GetPageContent");
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    // Q3 a: a title already there (a template's, or one the user typed) is never overwritten.
                    return [Kept(created, $"Page {created} was created, but its title already held text when the server read it (from the section's page template, or typed meanwhile), so the title given wasn't written.")];
                }

                var xml = PageTitle.Build(created, text);

                // AD-16: the hard gate for UpdatePageContent. The XML is ours, so a failure is our bug, never sent.
                if (SchemaValidation.Problems(xml).Count > 0)
                {
                    throw new OneNoteException(ErrorCode.Internal, "The server built title XML that the 2013 schema refuses.");
                }

                sending = true;
                var colours = await gateway.UpdatePageContentAsync(xml, date ?? string.Empty, ct).ConfigureAwait(false);
                titleSent = true;
                return ColourSwitchWarnings.For(colours);
            }
#pragma warning disable CA1031 // Q4 a: the page exists; any title failure (the deadline and a cancel included) is a warning, never an error.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                // Backlog 43 review: OneNote refused the date, so the page changed after the read; the user may have typed a title.
                if (sending && ex is OneNoteException { Code: ErrorCode.StaleWrite })
                {
                    return [Kept(created, $"Page {created} was created, but the page changed after the server read it (perhaps a title was typed), so the title given wasn't written.")];
                }

                // Sent but abandoned: OneNote may still apply it (AD-9); the pipeline keeps the lock until it settles (AD-3, AD-18).
                var ambiguous = sending && (ex is OperationCanceledException || (ex is OneNoteException one && WritePipeline.IsAmbiguous(one)));
                titleAbandoned = ambiguous;
                return [ambiguous
                    ? new ToolWarning(
                        ToolWarnings.TitleNotSet,
                        $"Page {created} was created, but its title write failed after it was sent ({Why(ex)}), so the title may or may not have been set.",
                        TitleMayBeSetUserAction)
                    : new ToolWarning(
                        ToolWarnings.TitleNotSet,
                        $"Page {created} was created, but its title couldn't be set ({Why(ex)}), so the title given wasn't written.",
                        TitleNotSetUserAction)];
            }
        }

        /// <summary>
        /// Backlog 43 Q3 a and review: <c>titleNotSet</c> when the page's own title must be kept. In a protected section the
        /// message doesn't say which reason held, so nothing from inside the page is returned (AD-21).
        /// </summary>
        private ToolWarning Kept(string created, string plainMessage) => new(
            ToolWarnings.TitleNotSet,
            InProtectedSection
                ? $"Page {created} was created, but the title given wasn't written: the page may have changed after the server read it (for example, a title typed in OneNote), or its title line may already have held text (from the section's page template)."
                : plainMessage,
            TitleKeptUserAction);

        /// <summary>Whether step 3's section is protected, by marker or by path (AD-21); by its marker without the read access check.</summary>
        private bool InProtectedSection => section is { } node && (readAccess?.Protection().IsProtected(node) ?? node.EncryptedMarker);

        /// <summary>Backlog 43 Q5 a: one re-read of the new page after its title write; its title compared, never returned.</summary>
        private async Task<ToolWarning?> CheckTitleAsync(string pageId, CancellationToken ct)
        {
            try
            {
                var after = await gateway.GetPageContentAsync(pageId, PageInfo.Basic, ct).ConfigureAwait(false);
                var kept = XmlReads.Readable(() => PageTitle.Text(after), "GetPageContent");
                return PageTitle.Matches(kept, title!)
                    ? null
                    : new ToolWarning(
                        ToolWarnings.ReadBackDiffers,
                        $"Page {pageId}'s title was sent, but the title it reads back is different.",
                        TitleReadBackUserAction);
            }
#pragma warning disable CA1031 // The write succeeded; a read-back failure is a warning, never an error.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return new ToolWarning(
                    ToolWarnings.ReadBackFailed,
                    $"Page {pageId} was created and its title sent, but the page couldn't be re-read afterwards ({Why(ex)}), so the title OneNote kept wasn't checked.",
                    TitleReadBackUserAction);
            }
        }

        /// <summary>Between 7 and 8: the placed page must read back where it was sent, at the level sent.</summary>
        public override async Task<Created> AfterCallAsync(Created result, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(result);
            if (titleSent)
            {
                titleReadBack = await CheckTitleAsync(result.PageId, ct).ConfigureAwait(false);
                if (titleReadBack is { } warning)
                {
                    result = result with { Warnings = [.. result.Warnings, warning] };
                }
            }

            if (placed is not { } sent)
            {
                return result;
            }

            var xml = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Children, ct).ConfigureAwait(false);
            var after = XmlReads.Readable(() => HierarchyTarget.Read(xml), "GetHierarchy").Children;
            var index = after.ToList().FindIndex(p => string.Equals(p.Id, result.PageId, StringComparison.Ordinal));
            var expected = sent.Pages[sent.Index];
            if (index == sent.Index && after[index].PageLevel == expected.PageLevel)
            {
                return result;
            }

            var found = index < 0
                ? "isn't in the section"
                : string.Create(CultureInfo.InvariantCulture, $"is at position {index + 1} at level {after[index].PageLevel}");
            return result with
            {
                Warnings = [.. result.Warnings, new ToolWarning(
                    ToolWarnings.ReadBackDiffers,
                    string.Create(CultureInfo.InvariantCulture, $"Page {result.PageId} was sent to position {sent.Index + 1} of section {sectionId} at level {expected.PageLevel}, but it reads back {found}."),
                    "Read the section with get_hierarchy (scope children) to see where OneNote kept the page.")],
            };
        }

        /// <summary>The read-back threw (its deadline or a cancel included): the page and its placement stand, with <c>readBackFailed</c>.</summary>
        public override Created AfterCallFailed(Created result, Exception exception)
        {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(exception);

            // The title's read-back ran first and never throws; what it found stands beside the placement's failure.
            if (titleReadBack is { } warning)
            {
                result = result with { Warnings = [.. result.Warnings, warning] };
            }

            if (placed is null)
            {
                return result;
            }

            return result with
            {
                Warnings = [.. result.Warnings, new ToolWarning(
                    ToolWarnings.ReadBackFailed,
                    $"Page {result.PageId} was created and placed under page {parentPageId}, but section {sectionId} couldn't be re-read afterwards ({Why(exception)}), so where OneNote kept it wasn't checked.",
                    "Read the section with get_hierarchy (scope children) to check the page's place and level.")],
            };
        }

        /// <summary>Step 7's placement: the section re-read, the new page moved after the parent's block one level deeper, one call.</summary>
        private async Task PlaceAsync(string created, CancellationToken ct)
        {
            var xml = await gateway.GetHierarchyAsync(sectionId, HierarchyScope.Children, ct).ConfigureAwait(false);
            var pages = XmlReads.Readable(() => HierarchyTarget.Read(xml), "GetHierarchy").Children;
            var plan = PageLevels.PlaceSubpage(pages, parentPageId!, created);
            if (plan.Problem != PageLevelProblem.None)
            {
                throw new OneNoteException(ErrorCode.ObjectNotFound, $"The section's re-read found {plan.Problem}.");
            }

            var changes = HierarchyUpdate.Reorder(HierarchyKind.Section, sectionId, plan.Pages);

            // AD-16: the hard gate for UpdateHierarchy. The XML is ours, so a failure is our bug, never sent.
            if (SchemaValidation.Problems(changes).Count > 0)
            {
                throw new OneNoteException(ErrorCode.Internal, "The server built UpdateHierarchy XML that the 2013 schema refuses.");
            }

            placed = plan;
            await gateway.UpdateHierarchyAsync(changes, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// 3.14's refusals for <paramref name="sectionChildrenXml"/>, after the section's own (kind, recycle bin, locked): a
        /// protected section without the read grant held at the call's start (Q1 a), then a parent that isn't a live page
        /// of the section or is at level 3. IDs and levels only.
        /// </summary>
        private void CheckParent(string sectionChildrenXml)
        {
            var read = XmlReads.Readable(() => HierarchyTarget.Read(sectionChildrenXml), "GetHierarchy");
            if (read.Kind != HierarchyKind.Section)
            {
                throw NotASection(sectionId, "isn't a section");
            }

            if (read.IsRecycleBin || read.InRecycleBin)
            {
                throw NotASection(sectionId, "is in the recycle bin");
            }

            CheckLockedAndReadGrant(read);

            switch (PageLevels.ParentProblem(read.Children, parentPageId!))
            {
                case PageLevelProblem.ParentNotListed:
                    throw Invalid($"Object {parentPageId} isn't a live page of section {sectionId}, so no page was created.");
                case PageLevelProblem.ParentAtDeepest:
                    throw Invalid(string.Create(CultureInfo.InvariantCulture, $"Page {parentPageId} is at level {PageLevels.Deepest}, the deepest a page can be, so it can't take a subpage, and no page was created."));
            }
        }

        /// <summary>Locked first, then a protected section's read grant held at the call's start, never prompted for (3.14 Q1 a).</summary>
        private void CheckLockedAndReadGrant(HierarchyTarget section)
        {
            if (section.Locked)
            {
                throw new OneNoteException(ErrorCode.SectionLocked, $"Section {sectionId} is locked, so no page was created.");
            }

            if (readAccess!.Protection().IsProtected(section) && !readAccess.HoldsReadGrantGivenBy(GrantKeys.SectionKey(section.Path), callStart))
            {
                throw new OneNoteException(
                    ErrorCode.ReadNotGranted,
                    $"Section {sectionId} {Protection.Phrase(section.EncryptedMarker)}, and adding a subpage to it needs a read grant for it held when the call starts, so no page was created.",
                    userAction: ProtectedParentUserAction);
            }
        }

        private static OneNoteException Invalid(string message) =>
            new(ErrorCode.InvalidArgument, message, userAction: ParentUserAction, retryable: false);

        private static string Why(Exception exception) => exception switch
        {
            OneNoteException one => one.Code.ToString(),
            OperationCanceledException => "the write's deadline or a cancel",
            _ => exception.GetType().Name,
        };
    }
}
