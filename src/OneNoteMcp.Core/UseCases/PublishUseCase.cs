using System.Runtime.Versioning;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>publish</c> (stories 3.3, 3.13 and 3.7): <c>Publish</c> of a page or a section in any <see cref="ExportFormat"/>, or of
/// a notebook as a package only (AD-7 Formats by scope), to a new file under an export root, through the write pipeline (AD-7) as one <c>ExternalWrite</c>.
/// No write grant; the one question it may raise is whether a folder outside the export roots may become one (#337).
/// <list type="number">
/// <item>Step 1, before the lock (<see cref="PublishTarget.AuthorizeAsync"/>): an empty <c>objectId</c> is
/// <see cref="ErrorCode.InvalidArgument"/>; a format outside the enum is <see cref="ErrorCode.NotSupported"/>. A page's
/// owning section is resolved through the walk first, because OneNote hides a locked section's pages from
/// <c>GetHierarchy</c>; only when there is none is the target read at <c>self</c>: a section is exported itself, a notebook
/// too but only as a package (any other format is <see cref="ErrorCode.NotSupported"/>, spike 3.1 X1), a section group is
/// <see cref="ErrorCode.NotSupported"/> (epic 3 decision Q7), anything else <see cref="ErrorCode.ObjectNotFound"/>. <c>settings.json</c> must be writable
/// (<see cref="SettingsSnapshot.EnsureWritable"/>). The path is resolved and checked by <see cref="ExportTarget.Classify"/>; a
/// target outside every export root throws <see cref="ExportFolderUnapproved"/> after every other step-1 check, so the pipeline
/// can ask the user to approve its folder as a new root (#337), then runs step 1 again.
/// A locked section, or a page in one, is <see cref="ErrorCode.SectionLocked"/> first, from the section's own attributes
/// (backlog 14, Phill 2026-11-19: publish is an exception to AD-21's grant-before-lock order). Then, in a
/// password-protected section, a read grant held at the call's start is required, never prompted for (AD-21 Exports), else
/// <see cref="ErrorCode.ReadNotGranted"/>, its advice worded for a section or a page. A notebook package needs no read grant (AD-21 Exports, 3.2 plan H1): it keeps
/// every protected section encrypted, locked or not (spike 3.1 XP1, XP2). But a notebook holding a locked section anywhere
/// is <see cref="ErrorCode.SectionLocked"/>, and one holding a section with <c>areAllPagesAvailable</c> false is
/// <see cref="ErrorCode.NotSupported"/>: packing either raises a modal dialog in OneNote that blocks the call, and a Yes to
/// it drops those pages (the 3.7 sitting, S1 and S3; Phill, 2026-11-17). The flag marks a page stub added from another
/// computer that never synced, which nothing on this PC can download (the backlog 10 sitting). After those checks, a
/// notebook with no section outside its recycle bin is <see cref="ErrorCode.NotSupported"/> too: OneNote has nothing to
/// pack and raises its modal "can't be saved as .onepkg" dialog, which blocks the call (backlog 65; Phill, 2026-12-04, Q1, Q2).</item>
/// <item value="3">Steps 3 and 4, under the lock: a page is walked to its section again, a section re-read (locked is
/// <see cref="ErrorCode.SectionLocked"/>, checked first; protected since step 1 needs the read grant too), a notebook re-read (it must
/// still be one, else <see cref="ErrorCode.ObjectNotFound"/>, and hold no locked section, no unsynced page, and at least
/// one section outside its recycle bin, as in step 1), the path is resolved again and
/// must come out the same, with nothing at it (<see cref="ErrorCode.FileExists"/>), and the target's folder is created,
/// because <c>Publish</c> into a missing folder raises a modal and blocks.</item>
/// <item value="7">Step 7: <c>Publish</c> in the format, then the landing wait (<see cref="PublishedFile"/>) within
/// <c>timeouts.publishSeconds</c> of the call's start, so the write counts as done only once the file is on disk. A wait
/// that runs out is <see cref="ErrorCode.Timeout"/>, which the pipeline makes <c>outcomeUnknown</c>. Every step-7
/// failure names the output path (AD-11), through <see cref="WriteOperation{TResult}.FailureNote"/>.</item>
/// </list>
/// The result is <c>meta.objectId</c> and <c>meta.outputPath</c> (canonical), with the warning <c>exportNotEncrypted</c> for
/// a protected section or a page in one (a section's package too: H1 relaxes only notebook packages, which never warn). A section as EMF is
/// refused with <see cref="ErrorCode.NotSupported"/> in step 1, before any write: the 3.13 sitting found that it holds only
/// the first page (Phill, 2026-11-17). Messages name IDs and the caller's own output path, never a name or content (AD-9, AD-21).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PublishUseCase : IUseCase
{
    /// <summary>The tool's name (AD-14: the COM method's).</summary>
    public const string OperationName = "publish";

    /// <summary>What to do with an empty or unknown ID.</summary>
    public const string ObjectIdUserAction =
        "Pass a page's, a section's or a notebook's ID (get_hierarchy lists them).";

    /// <summary>What to do with a section group (epic 3 decision Q7).</summary>
    public const string GroupUserAction =
        "publish can't export a section group. Export its sections one by one (get_hierarchy with scope sections lists them), into one folder if the user wants them together.";

    /// <summary>What to do with a notebook in a format other than a package (spike 3.1 X1; Phill, 3.7 plan Q1).</summary>
    public const string NotebookUserAction =
        "A notebook exports only as a OneNote package: call publish again with format onepkg and a path ending in .onepkg. For another format, export the notebook's sections one by one (get_hierarchy with scope sections lists them).";

    /// <summary>What to do with a notebook holding a locked section (the 3.7 sitting: packing one raises a blocking dialog).</summary>
    public const string NotebookLockedUserAction =
        "A notebook with a locked section can't be packaged: unlock it, or export the other sections one by one (get_hierarchy with scope sections lists them).";

    /// <summary>
    /// What to do with a notebook holding a section with <c>areAllPagesAvailable</c> false (the 3.7 sitting S3: the pack
    /// dialog): a page there was added on another computer and never synced (the backlog 10 sitting; backlog 11).
    /// </summary>
    public const string NotebookNotDownloadedUserAction =
        "A page in that section was added on another computer and hasn't synced, so this PC can't download it and packing would leave it out. Sync it from the computer that added it, or delete its placeholder page in OneNote, then try again; or export the other sections one by one (get_hierarchy with scope sections lists them).";

    /// <summary>
    /// What to do with a notebook with no section outside its recycle bin (backlog 65: packing it raises OneNote's modal
    /// "can't be saved as .onepkg" dialog, which blocks the call).
    /// </summary>
    public const string NotebookNothingToPackUserAction =
        "This notebook has no section outside its recycle bin, so there is nothing to pack. Add a section to it (create_section) "
        + "and try again, or export another notebook.";

    /// <summary>What to do with a section as EMF (the 3.13 sitting: it holds only the first page).</summary>
    public const string SectionEmfUserAction =
        "A section's EMF holds only its first page, so publish refuses it. Export each page as EMF (get_hierarchy with scope pages lists them), or the section as PDF.";

    /// <summary>
    /// What to do without the read grant a protected page's export needs (AD-21 Exports). "This section", not
    /// "password-protected": a section may be protected by its location alone (backlog 14, Fable F7).
    /// </summary>
    public const string ReadFirstUserAction =
        "Exporting a page from this section needs a read grant for the section, held when the call starts. Read the page "
        + "with get_page_content first (it asks the user for the grant), then call publish again. Never run the grant command yourself.";

    /// <summary>
    /// What to do without the read grant a protected section's export needs (AD-21 Exports; backlog 14). A read of the
    /// section itself works even when it has no pages (Fable F6).
    /// </summary>
    public const string ReadFirstSectionUserAction =
        "Exporting this section needs a read grant for it, held when the call starts. Read the section with get_hierarchy "
        + "(startNodeId = the section, scope pages), or one of its pages with get_page_content (either asks the user for the grant), "
        + "then call publish again. Never run the grant command yourself.";

    /// <summary>What to do when a notebook package holds a section protected by its location alone, with no read grant (3.15 Q3; backlog 14).</summary>
    public const string ReadFirstNotebookUserAction =
        "Packing this notebook needs a read grant for each of its sections protected by their location (the notebook is under the "
        + "opened-copies folder or the backups folder), held when the call starts: its package would hold them unencrypted. Read each "
        + "such section with get_hierarchy (startNodeId = the section, scope pages), which asks the user for the grant, then call "
        + "publish again. Never run the grant command yourself.";

    /// <summary>
    /// A locked protected target with no read grant (backlog 14, Fable F9): both steps, so the user isn't asked twice
    /// without knowing why.
    /// </summary>
    public const string UnlockThenGrantUserAction =
        "Ask the user to unlock the section in OneNote. Exporting from it also needs a read grant: after unlocking, read the section "
        + "with get_hierarchy (scope pages) or one of its pages with get_page_content (the grant dialog asks the user), then call "
        + "publish again. Never run the grant command yourself.";

    /// <summary>The <c>exportNotEncrypted</c> warning's <c>userAction</c>.</summary>
    public const string NotEncryptedUserAction =
        "Tell the user that the exported file is not password-protected, and where it is (meta.outputPath).";

    /// <summary>What to do after a step-7 failure that may have left a file (AD-11).</summary>
    public const string CheckTheFileUserAction =
        "Check whether the file at the output path is there and complete. A retry needs a new file name, or the user deletes that file first: nothing overwrites a file.";

    private readonly IOneNoteGateway gateway;
    private readonly ReadAccess readAccess;
    private readonly Func<SettingsSnapshot> settings;
    private readonly WritePipeline pipeline;
    private readonly TimeProvider clock;
    private readonly TimeSpan pollInterval;
    private readonly ExportFolderApproval? exportFolders;

    /// <param name="gateway">Reads the hierarchy and publishes.</param>
    /// <param name="readAccess">The non-prompting read-grant check for a protected page (AD-21).</param>
    /// <param name="settings">Reads <c>settings.json</c> (export roots, <c>timeouts.publishSeconds</c>), once per call.</param>
    /// <param name="pipeline">The AD-7 step runner.</param>
    /// <param name="clock">The clock the landing wait runs on; the system clock when null.</param>
    /// <param name="pollInterval">The gap between the landing wait's polls; <see cref="PublishedFile.DefaultPollInterval"/> when null.</param>
    /// <param name="exportFolders">
    /// Approves a target's folder outside every export root as a new root (#337); when null, such a target is refused as before.
    /// </param>
    public PublishUseCase(
        IOneNoteGateway gateway,
        ReadAccess readAccess,
        Func<SettingsSnapshot> settings,
        WritePipeline pipeline,
        TimeProvider? clock = null,
        TimeSpan? pollInterval = null,
        ExportFolderApproval? exportFolders = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(readAccess);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(pipeline);
        this.gateway = gateway;
        this.readAccess = readAccess;
        this.settings = settings;
        this.pipeline = pipeline;
        this.clock = clock ?? TimeProvider.System;
        this.pollInterval = pollInterval ?? PublishedFile.DefaultPollInterval;
        this.exportFolders = exportFolders;
    }

    public OperationClass Class => OperationClass.ExternalWrite;

    /// <summary>Exports page, section or notebook <paramref name="objectId"/> in <paramref name="format"/> to <paramref name="path"/>.</summary>
    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string objectId, string path, ExportFormat format, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // #337 (Phill, 2026-12-10): '~' and environment variables are refused before anything else: never expanded, never guessed.
        FilePathText.Refuse(path, "path", "nothing was exported");
        var write = new PublishTarget(this, objectId ?? string.Empty, path ?? string.Empty, format, readAccess.Now());
        var warnings = await pipeline.RunAsync(context, write, ct).ConfigureAwait(false);
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, ObjectId: objectId, OutputPath: write.OutputPath), warnings);
    }

    /// <summary>The format's name in messages and warnings.</summary>
    internal static string FormatName(ExportFormat format) => format switch
    {
        ExportFormat.OneNote => "OneNote (.one) file",
        ExportFormat.Pdf => "PDF",
        ExportFormat.Xps => "XPS file",
        ExportFormat.Word => "Word document",
        ExportFormat.Mhtml => "MHTML file",
        ExportFormat.Html => "web page",
        ExportFormat.Emf => "EMF",
        ExportFormat.OneNotePackage => "OneNote package",
        _ => "file",
    };

    /// <summary>What a <c>publish</c> exports, as step 1 found it.</summary>
    private enum TargetKind
    {
        Page,
        Section,
        Notebook,
    }

    /// <summary>One page's, section's or notebook's export as an <c>ExternalWrite</c> (AD-7), in the order the class summary gives.</summary>
    private sealed class PublishTarget(PublishUseCase owner, string objectId, string path, ExportFormat format, DateTimeOffset callStart)
        : WriteOperation<IReadOnlyList<ToolWarning>>
    {
        private readonly List<ToolWarning> warnings = [];
        private SettingsSnapshot? snapshot;
        private HierarchyNode? section;
        private HierarchyNode? current;
        private string? target;
        private TargetKind kind = TargetKind.Page;
        private bool warnedNotEncrypted;

        /// <summary>"page {id}", "section {id}" or "notebook {id}", for messages.</summary>
        private string What => kind switch
        {
            TargetKind.Section => $"section {objectId}",
            TargetKind.Notebook => $"notebook {objectId}",
            _ => $"page {objectId}",
        };

        public override OperationClass Class => OperationClass.ExternalWrite;

        /// <summary>The canonical output path, once step 1 resolved it.</summary>
        public string? OutputPath => target;

        /// <summary>Every step-7 failure, the pipeline's own deadline and cancel included, names the output path (AD-11).</summary>
        public override string? FailureNote => target is null ? null : $"The output path is {target}.";

        public override async Task AuthorizeAsync(CancellationToken ct)
        {
            if (objectId.Length == 0)
            {
                throw new OneNoteException(
                    ErrorCode.InvalidArgument,
                    "The argument objectId is empty, so nothing was read or exported.",
                    userAction: ObjectIdUserAction,
                    retryable: false);
            }

            // Only the enum's members reach COM (AD-11: pfOneNote2007 has none, and the gateway refuses it again).
            if (!Enum.IsDefined(format))
            {
                throw new OneNoteException(
                    ErrorCode.NotSupported,
                    "That export format isn't supported, so nothing was exported.",
                    userAction: "Pass one of the formats publish lists.",
                    retryable: false);
            }

            // The owning section first, through the walk (AD-6), as PageWrite does: OneNote hides a locked section's pages,
            // so GetHierarchy of the page itself fails while its parent chain still answers (the 3.3 sitting, 2026-11-17).
            // Only a page has a section as its parent, so a found section also settles the target's kind; with none, the
            // target is read at self, and only a section goes on.
            section = await owner.readAccess.OwningSectionAsync(objectId, ct).ConfigureAwait(false);
            if (section is null)
            {
                section = await TheTargetItselfAsync(ct).ConfigureAwait(false);
                kind = section.Kind == HierarchyKind.Notebook ? TargetKind.Notebook : TargetKind.Section;

                // Spike 3.1 X1: a notebook publishes only as a package; every other format failed or isn't offered.
                if (kind == TargetKind.Notebook && format != ExportFormat.OneNotePackage)
                {
                    throw new OneNoteException(
                        ErrorCode.NotSupported,
                        $"Notebook {objectId} can be exported only as a OneNote package, not as a {FormatName(format)}, so nothing was exported.",
                        userAction: NotebookUserAction,
                        retryable: false);
                }

                // The 3.7 sitting (Phill, 2026-11-17): packing a notebook with a locked section, or one with an unsynced page,
                // raises a modal dialog that blocks the call until the user answers, so such a section refuses the package first.
                if (kind == TargetKind.Notebook)
                {
                    await RefuseASectionThatWouldBlockThePackageAsync(ct).ConfigureAwait(false);
                }

                // The 3.13 sitting (Phill, 2026-11-17): a section's EMF holds only its first page, so it is refused.
                if (kind == TargetKind.Section && format == ExportFormat.Emf)
                {
                    throw new OneNoteException(
                        ErrorCode.NotSupported,
                        $"Section {objectId} can't be exported as EMF, so nothing was exported.",
                        userAction: SectionEmfUserAction,
                        retryable: false);
                }
            }

            // settings.json must be writable (AD-10), and the export roots come from the same read, made afresh each time step 1
            // runs (after an approved folder too: #337, Fable F7).
            snapshot = owner.settings();
            snapshot.EnsureWritable();
            var located = ExportTarget.Classify(path, snapshot.ExportRoots, format);

            // #337: a .one or .onepkg copy never goes into a notebook's folder, inside the export folders or not.
            ExportTarget.RefuseANotebookFolder(path, located.Target, format);

            // AD-21 Exports: a locked section first, from its own attributes (backlog 14, Phill 2026-11-19: publish is an
            // exception to AD-21's grant-before-lock order), then the section's read grant, held now, never prompted.
            // A notebook package needs none (H1), and its locked sections were refused above.
            if (kind != TargetKind.Notebook)
            {
                RefuseLocked(section);
                CheckReadGrant(section);
            }

            // #337: outside every export root, and only once every other check passed, the user may approve the folder.
            // Nothing at the target has been looked at (Fable F6); with no approval service it is refused as before.
            if (!located.InsideRoots)
            {
                if (owner.exportFolders is null)
                {
                    ExportTarget.Resolve(path, snapshot.ExportRoots, format);
                }

                throw new ExportFolderUnapproved(new ExportFolderCandidate(path, located.Folder, located.PlainFolder), owner.exportFolders!);
            }

            target = located.Target;
        }

        public override async Task ReadAsync(CancellationToken ct)
        {
            if (kind != TargetKind.Page)
            {
                // The section or notebook again under the lock: a section's ID survives a move, and it may have been
                // protected or locked since; a notebook may have been closed.
                var notebook = kind == TargetKind.Notebook;
                current = await SelfAsync(ct).ConfigureAwait(false);
                if (current.Kind != (notebook ? HierarchyKind.Notebook : HierarchyKind.Section))
                {
                    throw new OneNoteException(
                        ErrorCode.ObjectNotFound,
                        notebook ? $"Notebook {objectId} wasn't found, so nothing was exported." : $"Section {objectId} wasn't found, so nothing was exported.",
                        userAction: notebook
                            ? "Re-read the hierarchy (get_hierarchy) for a current notebook ID."
                            : "Re-read the hierarchy (get_hierarchy) for a current section ID.");
                }

                // A section of the notebook may have been locked, or gained an unsynced page, since step 1, or the notebook
                // emptied (backlog 65).
                if (notebook)
                {
                    await RefuseASectionThatWouldBlockThePackageAsync(ct).ConfigureAwait(false);
                }

                return;
            }

            // The page is walked again under the lock: it may have moved to another section since step 1.
            current = await owner.readAccess.OwningSectionAsync(objectId, ct).ConfigureAwait(false)
                ?? throw new OneNoteException(
                    ErrorCode.ObjectNotFound,
                    $"Page {objectId} isn't inside a section, so nothing was exported.",
                    userAction: "Re-read the hierarchy (get_hierarchy) for a current page ID.");
        }

        public override void Validate()
        {
            var now = current ?? throw new InvalidOperationException("Validate runs after ReadAsync.");

            // As in step 1: a section locked since then is refused first (backlog 14), and one protected since then needs
            // the grant too. A notebook has neither check on its own node: its package keeps protected sections encrypted
            // (H1), and its sections' locked state was checked in ReadAsync (the 3.7 sitting).
            if (kind != TargetKind.Notebook)
            {
                RefuseLocked(now);
                CheckReadGrant(now);
            }

            // The path again, under the lock: still inside a root, still the same file, still nothing there.
            var again = ExportTarget.Resolve(path, snapshot!.ExportRoots, format);
            ExportTarget.RefuseANotebookFolder(path, again, format);
            if (!string.Equals(again, target, StringComparison.OrdinalIgnoreCase))
            {
                throw new OneNoteException(
                    ErrorCode.ExportPathNotAllowed,
                    $"The path {path} now leads somewhere else than {target}, so nothing was exported.",
                    userAction: ExportTarget.NotAllowedUserAction,
                    retryable: false);
            }

            // Publish into a missing folder raises a modal and blocks (AD-7), so the folder is made first.
            var folder = Path.GetDirectoryName(target!) ?? throw new InvalidOperationException("The target has no folder.");
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // No path and no inner exception: Internal errors are logged in full, and paths never reach the log (AD-13).
                throw new OneNoteException(
                    ErrorCode.Internal,
                    $"The output file's folder couldn't be created ({ex.GetType().Name}), so {What} wasn't exported.",
                    userAction: "Check that the export root exists or can be created, and that the user can write to it; or choose another path under it.");
            }
        }

        public override async Task<IReadOnlyList<ToolWarning>> CallAsync(CancellationToken ct)
        {
            var file = target ?? throw new InvalidOperationException("Step 1 hasn't resolved the target.");
            var limit = snapshot!.Timeouts.Publish;
            await CallNamingFailureNoteAsync(async () =>
            {
                var started = owner.clock.GetTimestamp();
                await owner.gateway.PublishAsync(objectId, file, format, ct).ConfigureAwait(false);

                // Done means on disk (AD-7): within publishSeconds of the call's start, or Timeout (outcomeUnknown).
                if (await PublishedFile.WaitAsync(file, started, limit, owner.pollInterval, owner.clock, ct).ConfigureAwait(false) is { } failure)
                {
                    throw new OneNoteException(
                        ErrorCode.Timeout,
                        $"OneNote's {FormatName(format)} of {What} didn't land within timeouts.publishSeconds: {PublishedFile.Describe(failure)}.",
                        userAction: CheckTheFileUserAction);
                }
            }).ConfigureAwait(false);
            return warnings;
        }

        /// <summary>
        /// The target read at <c>self</c>, when the walk found no owning section: a section or a notebook is returned; a
        /// section group is <see cref="ErrorCode.NotSupported"/>; anything else (a page outside a section) is
        /// <see cref="ErrorCode.ObjectNotFound"/>.
        /// </summary>
        private async Task<HierarchyNode> TheTargetItselfAsync(CancellationToken ct)
        {
            var self = await SelfAsync(ct).ConfigureAwait(false);
            return self.Kind switch
            {
                HierarchyKind.Section or HierarchyKind.Notebook => self,
                HierarchyKind.SectionGroup => throw new OneNoteException(
                    ErrorCode.NotSupported,
                    $"Object {objectId} is a section group, which OneNote can't export, so nothing was exported.",
                    userAction: GroupUserAction,
                    retryable: false),
                _ => throw new OneNoteException(
                    ErrorCode.ObjectNotFound,
                    $"Object {objectId} isn't a page in a section, a section or a notebook, so nothing was exported.",
                    userAction: "Re-read the hierarchy (get_hierarchy) for a current page, section or notebook ID."),
            };
        }

        /// <summary>
        /// A notebook's sections, at any depth, read live. Packing a notebook raises OneNote's modal "cannot pack these
        /// sections" dialog, which blocks <c>Publish</c>, for a locked section or one with an unsynced page (the 3.7 sitting), so:
        /// the first locked section is <see cref="ErrorCode.SectionLocked"/> (S1); else the first with
        /// <c>areAllPagesAvailable</c> false is <see cref="ErrorCode.NotSupported"/> (S3: a Yes to the dialog writes the
        /// package without those pages; the flag marks a page stub that never synced from the computer that added it). Each
        /// names the section's ID only. A marked section needs no read grant (H1: the package keeps it encrypted); a section
        /// protected by its path alone is plaintext in the package, so it needs its read grant held at the call's start, and
        /// the result warns <c>exportNotEncrypted</c> (Phill, 2026-11-17, 3.15 Q3). Last, a notebook with no section outside
        /// its recycle bin (at any depth, in section groups too; an empty section counts) is <see cref="ErrorCode.NotSupported"/>:
        /// OneNote has nothing to pack and raises its modal "can't be saved as .onepkg" dialog (backlog 65; Phill, 2026-12-04, Q1, Q2).
        /// The checks above run first and keep their order, so a notebook whose only section is a locked one in the recycle
        /// bin stays <see cref="ErrorCode.SectionLocked"/> (Q4, deferred).
        /// </summary>
        private async Task RefuseASectionThatWouldBlockThePackageAsync(CancellationToken ct)
        {
            var xml = await owner.gateway.GetHierarchyAsync(objectId, HierarchyScope.Sections, ct).ConfigureAwait(false);
            var sections = XmlReads.Readable(() => HierarchyNode.Sections(xml), "GetHierarchy");
            if (sections.FirstOrDefault(s => s.Locked) is { } locked)
            {
                throw new OneNoteException(
                    ErrorCode.SectionLocked,
                    $"Section {locked.Id} in notebook {objectId} is locked, so the notebook wasn't exported.",
                    userAction: NotebookLockedUserAction);
            }

            if (sections.FirstOrDefault(s => !s.AllPagesAvailable) is { } partial)
            {
                throw new OneNoteException(
                    ErrorCode.NotSupported,
                    $"A page in section {partial.Id} of notebook {objectId} hasn't synced from the computer that added it, so packing would leave it out, and the notebook wasn't exported.",
                    userAction: NotebookNotDownloadedUserAction,
                    retryable: false);
            }

            var protection = owner.readAccess.Protection();
            foreach (var byPath in sections.Where(protection.ByPathOnly))
            {
                CheckReadGrant(byPath);
            }

            // Backlog 65: NotebookSections skips the OneNote_RecycleBin group, and the flag catches a recycled section elsewhere.
            if (!XmlReads.Readable(() => NotebookSections.Find(xml), "GetHierarchy").Any(s => !s.InRecycleBin))
            {
                throw new OneNoteException(
                    ErrorCode.NotSupported,
                    $"Notebook {objectId} has no section outside its recycle bin, so there is nothing to pack, and the notebook wasn't exported.",
                    userAction: NotebookNothingToPackUserAction,
                    retryable: false);
            }
        }

        private async Task<HierarchyNode> SelfAsync(CancellationToken ct)
        {
            var selfXml = await owner.gateway.GetHierarchyAsync(objectId, HierarchyScope.Self, ct).ConfigureAwait(false);
            return XmlReads.Readable(() => HierarchyNode.Root(selfXml), "GetHierarchy");
        }

        /// <summary>
        /// A locked section, or a page in one, is <see cref="ErrorCode.SectionLocked"/> (unlock it in OneNote). In a
        /// protected section with no read grant at the call's start, its advice names the grant too (Fable F9).
        /// </summary>
        private void RefuseLocked(HierarchyNode node)
        {
            if (node.Locked)
            {
                var grantMissing = owner.readAccess.Protection().IsProtected(node) && !owner.readAccess.HoldsReadGrant(node, callStart);
                throw new OneNoteException(
                    ErrorCode.SectionLocked,
                    kind == TargetKind.Section ? $"Section {node.Id} is locked, so it wasn't exported." : $"Section {node.Id} is locked, so page {objectId} wasn't exported.",
                    userAction: grantMissing ? UnlockThenGrantUserAction : null);
            }
        }

        /// <summary>
        /// In a protected section, the read grant held at the call's start (AD-21 Exports), never prompted for: without it
        /// <see cref="ErrorCode.ReadNotGranted"/>; with it, the <c>exportNotEncrypted</c> warning, once.
        /// </summary>
        private void CheckReadGrant(HierarchyNode node)
        {
            if (!owner.readAccess.Protection().IsProtected(node))
            {
                return;
            }

            if (!owner.readAccess.HoldsReadGrant(node, callStart))
            {
                throw new OneNoteException(
                    ErrorCode.ReadNotGranted,
                    $"Section {node.Id} {Protection.Phrase(node.EncryptedMarker)}, and exporting from it needs a read grant for it held when the call starts, so nothing was exported.",
                    userAction: kind switch
                    {
                        TargetKind.Section => ReadFirstSectionUserAction,
                        TargetKind.Notebook => ReadFirstNotebookUserAction,
                        _ => ReadFirstUserAction,
                    });
            }

            if (!warnedNotEncrypted)
            {
                warnedNotEncrypted = true;
                warnings.Add(new ToolWarning(
                    ToolWarnings.ExportNotEncrypted,
                    kind switch
                    {
                        TargetKind.Section => $"Section {objectId} {Protection.Phrase(node.EncryptedMarker)}; the exported {FormatName(format)} isn't encrypted.",
                        TargetKind.Notebook => $"Notebook {objectId} holds section {node.Id}, which {Protection.Phrase(node.EncryptedMarker)}; the exported {FormatName(format)} keeps it unencrypted.",
                        _ => $"Page {objectId} is in section {node.Id}, which {Protection.Phrase(node.EncryptedMarker)}; the exported {FormatName(format)} isn't encrypted.",
                    },
                    NotEncryptedUserAction));
            }
        }
    }
}
