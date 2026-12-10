using System.Globalization;
using System.Runtime.Versioning;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>restore_from_journal</c> (AD-8; story 2.11): brings back a page from a recovery-journal entry as a new page, through
/// the write pipeline (AD-7) as a <c>Create</c>. It never overwrites: its only content write goes to the page it created.
/// <list type="number">
/// <item>Step 1, before the lock: the entry is found by its ID in the journal folder and read (a protected entry is
/// decrypted; no read grant is ever asked for, AD-21); a <c>hierarchy</c> or <c>onenoteBackup</c> entry is
/// <see cref="ErrorCode.NotSupported"/> before any COM call; the notebook is found among the open notebooks by its
/// <c>NotebookKey</c> equal to the entry's <c>notebookPath</c>, never by <c>notebookId</c>; then the notebook's write grant
/// (the grant dialog as for <c>create_page</c>).</item>
/// <item value="3">Steps 3 and 4, under the lock: the notebook's sections, read live, and the target. A protected entry
/// goes only to the live section whose <c>SectionKey</c> is its marker and that is still protected. Any other goes to the
/// live section with its <c>parentId</c>, else the one whose group/name path is its <c>parentNamePath</c> (ignoring case),
/// else a <c>Recovered</c> section directly under the notebook, made in step 7 if there is none. A locked target is
/// <see cref="ErrorCode.SectionLocked"/> (Q6). The page XML is built (<see cref="RestoredPage.Build"/>) and gated (AD-16).</item>
/// <item value="7">Step 7: the <c>Recovered</c> section if needed, the page, the template objects deleted (Q4), the
/// content written with the new page's own date. A write that carried kept attachments and was refused gets one more
/// try without them, into the page only if it is still empty (Q2). A failure after the page exists names it (Q3).</item>
/// <item>Between 7 and 8, under the lock (backlog 35): the new page is re-read, whatever was written (backlog 61), and what it lacks of the
/// images, attachments and media files written is added to <c>binaryMissing</c>; the same read's OE styles are compared with
/// those sent, by position, as <c>readBackDiffers</c> (backlog 61). Nothing is ever written because of it.</item>
/// </list>
/// Messages carry IDs, counts and the entry's file name only: never a title, page content or a protected entry's
/// <c>parentNamePath</c> (AD-9, AD-13, AD-21).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RestoreFromJournalUseCase : IUseCase
{
    /// <summary>The section a page goes to when neither its section nor one at its name path is left (AD-8).</summary>
    public const string RecoveredSectionName = "Recovered";

    /// <summary>What to do with an <c>entryId</c> that isn't a GUID.</summary>
    public const string EntryIdUserAction =
        "Pass entryId: the meta.journalEntryId that update_page_content, delete_page_content or delete_hierarchy_object returned, or the ID their failure message names.";

    /// <summary>What to do when no entry has that ID.</summary>
    public const string UnknownEntryUserAction =
        "Check the entry ID. Journal entries are kept for 30 days (journal.retentionDays), then pruned; an older entry can't be restored.";

    /// <summary>The wait before a temporary copy that couldn't be deleted is tried once more (backlog 40).</summary>
    public static readonly TimeSpan TemporaryCopyRetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>The wait before the new page is re-read a second time, only when the first re-read holds fewer binaries than were sent (backlog 35).</summary>
    public static readonly TimeSpan RecheckDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// <c>readBackDiffers</c>' userAction after a restore (backlog 61): the restore stands, so look rather than restore again.
    /// </summary>
    public const string StyleUserAction =
        "Don't restore the entry again: the new page exists and the restore stands. Re-read the page (get_page_content) to see what OneNote kept, or ask the user to look at it in OneNote if you can't read it, and tell the user what differs.";

    /// <summary>
    /// Backlog 61: the new page's OE styles, from the last re-read that answered, against the XML finally sent (the retry's
    /// when it ran), by position (<see cref="PageWriteCheck.CompareRestored"/>), as <c>readBackDiffers</c>; counts only for
    /// a protected entry (AD-21, <paramref name="namesIds"/> false). Nothing is written because of it, and the restore stands:
    /// XML the comparison can't read gives no style warning, and leaves the re-read's other findings as they are.
    /// </summary>
    internal static IReadOnlyList<ToolWarning> StyleWarnings(string pageId, bool namesIds, string sentXml, string afterXml)
    {
        IReadOnlyList<ReadBackDiff> diffs;
        try
        {
            diffs = XmlReads.Readable(() => PageWriteCheck.CompareRestored(sentXml, afterXml), $"GetPageContent({pageId})");
        }
        catch (OneNoteException)
        {
            return [];
        }

        return UpdatePageContentWrite.ReadBackWarnings(pageId, namesIds, diffs, StyleUserAction);
    }

    private readonly IOneNoteGateway gateway;
    private readonly WriteAccess access;
    private readonly WritePipeline pipeline;
    private readonly Func<SettingsSnapshot> settings;
    private readonly Func<string, bool> keepPathCache;
    private readonly Func<OneDriveFolders> oneDrive;
    private readonly Func<TimeSpan, CancellationToken, Task> recheckDelay;
    private readonly AttachmentCopies copies;
    private readonly Func<string> tempFolder;

    /// <param name="gateway">The gateway.</param>
    /// <param name="access">The write-grant check (AD-6).</param>
    /// <param name="pipeline">The write pipeline (AD-7).</param>
    /// <param name="settings">Reads <c>settings.json</c> for <c>journal.path</c>, at every call.</param>
    /// <param name="keepPathCache">Which attachment <c>pathCache</c>s may be sent (Q2); <see cref="RestoreAttachments.Keeps(string)"/> when null.</param>
    /// <param name="oneDrive">The OneDrive folders on this machine, for the protected-by-path rule (backlog 13); none known when null.</param>
    /// <param name="recheckDelay">The wait before the second re-read (<see cref="RecheckDelay"/>); <see cref="Task.Delay(TimeSpan, CancellationToken)"/> when null.</param>
    /// <param name="copies">Reads an entry's kept copies back (backlog 40); the default limits when null.</param>
    /// <param name="tempFolder">Where a kept copy's temporary file is made (backlog 40); <see cref="Path.GetTempPath"/> when null.</param>
    public RestoreFromJournalUseCase(IOneNoteGateway gateway, WriteAccess access, WritePipeline pipeline, Func<SettingsSnapshot> settings, Func<string, bool>? keepPathCache = null, Func<OneDriveFolders>? oneDrive = null, Func<TimeSpan, CancellationToken, Task>? recheckDelay = null, AttachmentCopies? copies = null, Func<string>? tempFolder = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(settings);
        this.gateway = gateway;
        this.access = access;
        this.pipeline = pipeline;
        this.settings = settings;
        this.keepPathCache = keepPathCache ?? RestoreAttachments.Keeps;
        this.oneDrive = oneDrive ?? (() => OneDriveFolders.None);
        this.recheckDelay = recheckDelay ?? Task.Delay;
        this.copies = copies ?? new AttachmentCopies();
        this.tempFolder = tempFolder ?? Path.GetTempPath;
    }

    public OperationClass Class => OperationClass.Create;

    public async Task<ToolSuccess> ExecuteAsync(ToolCallContext context, string entryId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // A bad argument reads nothing.
        if (string.IsNullOrWhiteSpace(entryId) || !Guid.TryParse(entryId.Trim(), out var id))
        {
            throw new OneNoteException(
                ErrorCode.InvalidArgument,
                string.IsNullOrWhiteSpace(entryId)
                    ? "The argument entryId is empty, so nothing was read or restored."
                    : "The argument entryId isn't a GUID, so nothing was read or restored.",
                userAction: EntryIdUserAction,
                retryable: false);
        }

        var restore = new Restore(gateway, access, settings, keepPathCache, oneDrive, recheckDelay, copies, tempFolder, id);
        Restored result;
        try
        {
            result = await pipeline.RunAsync(context, restore, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var stuck = await DeleteAfterFailureAsync(gateway, restore).ConfigureAwait(false);
            if (ex is OneNoteException one && stuck > 0 && restore.IsProtectedEntry)
            {
                // Phill, Inbox, 2026-12-04 (backlog 40, B): a protected entry's decrypted copy left behind is said in the
                // error's message, counts only; the code, userAction and flags stay as they were.
                throw new OneNoteException(
                    one.Code,
                    $"{one.Message} {CopyLeftNote(stuck.Value)}",
                    one.ComHResult,
                    one,
                    one.OutcomeUnknown,
                    one.UserAction,
                    one.Retryable);
            }

            throw;
        }

        // Backlog 40 (Phill, Inbox, 2026-12-04, A): the temporary copies go only after the re-read, which the pipeline has
        // run by now; any that can't are tried once more. A protected entry's copy still there is plaintext:
        // fileCopyMayRemain, counts only (AD-21).
        var left = await restore.DeleteTemporaryCopiesWithRetryAsync().ConfigureAwait(false);
        var warnings = left > 0 && restore.IsProtectedEntry
            ? [.. result.Warnings, CopyLeftWarning(result.PageId, left)]
            : result.Warnings;
        return new ToolSuccess(null, new ToolMeta(context.CorrelationId, ParentId: result.SectionId, PageId: result.PageId), warnings);
    }

    /// <summary>
    /// Backlog 40 review: after a failed restore, its temporary copies go at once, unless a write the pipeline abandoned
    /// (its deadline, a cancel) may still be running in OneNote and reading them; then they go once
    /// <see cref="IOneNoteGateway.WaitForAbandonedWritesAsync"/> settles, without holding up the caller.
    /// </summary>
    /// <returns>How many copies couldn't be deleted after a retry; null when the deletion waits for an abandoned write.</returns>
    private static async Task<int?> DeleteAfterFailureAsync(IOneNoteGateway gateway, Restore restore)
    {
        Task pending;
        try
        {
            pending = gateway.WaitForAbandonedWritesAsync(CancellationToken.None);
        }
#pragma warning disable CA1031 // Whatever stops the wait, the copies still go.
        catch (Exception)
#pragma warning restore CA1031
        {
            pending = Task.CompletedTask;
        }

        if (pending.IsCompleted)
        {
            return await restore.DeleteTemporaryCopiesWithRetryAsync().ConfigureAwait(false);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
#pragma warning disable CA1031 // However the abandoned write ends, the copies go.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            await restore.DeleteTemporaryCopiesWithRetryAsync().ConfigureAwait(false);
        });
        return null;
    }

    /// <summary>Decision B's sentence for a failed protected restore: a count only, never a path or a file name.</summary>
    private static string CopyLeftNote(int count) =>
        string.Create(CultureInfo.InvariantCulture, $"Also, {count} unencrypted temporary cop{(count == 1 ? "y" : "ies")} of the page's attached files or recordings, made by this server for the restore, couldn't be deleted and may stay on this PC, outside the section's encryption; tell the user, who can delete {(count == 1 ? "it" : "them")} ({{GUID}}.bin files in their temp folder).");

    /// <summary>
    /// Backlog 40 review: a protected entry's decrypted temporary copy that couldn't be deleted, as backlog 42's
    /// <c>fileCopyMayRemain</c>: the new page's ID and a count only, never a path or a file name (AD-13, AD-21).
    /// </summary>
    private static ToolWarning CopyLeftWarning(string pageId, int count) => new(
        ToolWarnings.FileCopyMayRemain,
        string.Create(CultureInfo.InvariantCulture, $"Page {pageId} was restored into a protected section, but {count} unencrypted temporary cop{(count == 1 ? "y" : "ies")} of its attached files or recordings, made by this server for the restore, couldn't be deleted. {(count == 1 ? "It" : "They")} may stay on this PC, outside the section's encryption."),
        "Tell the user. Don't look for, open or delete the copies yourself. The user can delete them: they are {GUID}.bin files in the user's temp folder, made at the time of this restore.");

    /// <summary>What a restore made: the new page, the section it is in, and its warnings.</summary>
    private sealed record Restored(string PageId, string SectionId, IReadOnlyList<ToolWarning> Warnings);

    /// <summary>The <c>Create</c> class's steps for one restore.</summary>
    private sealed class Restore(IOneNoteGateway gateway, WriteAccess access, Func<SettingsSnapshot> settings, Func<string, bool> keepPathCache, Func<OneDriveFolders> oneDrive, Func<TimeSpan, CancellationToken, Task> recheckDelay, AttachmentCopies copies, Func<string> tempFolder, Guid entryId) : WriteOperation<Restored>
    {
        private const string FileName = RecoveredSectionName + SectionFileNames.Extension;

        private JournalEntry? entry;
        private string entryFile = string.Empty;
        private string entryFolder = string.Empty;

        // Backlog 40: each kept copy's temporary file, by its element's index, made in step 7 and deleted after the call.
        private readonly Dictionary<int, string> temporaryCopies = [];
        private OpenNotebook? notebook;
        private NotebookSection? target;
        private string? fallback;
        private string? createdPageId;
        private RestoredPageXml? written;
        private int refused;

        // AD-7 (backlog 59): what the page-background switch did around each UpdatePageContent call that returned, merged,
        // so each warning is reported once whichever of the two calls raised it.
        private ColourSwitchOutcome colours;

        public override OperationClass Class => OperationClass.Create;

        public override IReadOnlyCollection<string> WrittenPageIds => createdPageId is null ? [] : [createdPageId];

        /// <summary>Q3 for every step-7 failure once the page exists, the pipeline's cancel and deadline included.</summary>
        public override string? FailureNote => createdPageId is { } pageId
            ? $"Page {pageId} was created for journal entry {entryId:D} but its content may not have been written. {EmptyPageUserAction(pageId)}"
            : null;

        private static string EmptyPageUserAction(string pageId) =>
            $"Ask the user to delete the empty page {pageId} in OneNote before retrying.";

        private JournalEntry Entry => entry ?? throw new InvalidOperationException("Step 1 hasn't read the entry.");

        private bool IsProtected => Entry.SectionKey is not null;

        public override async Task AuthorizeAsync(CancellationToken ct)
        {
            // The entry once, even when step 1 runs again after the grant dialog.
            entry ??= ReadEntry();

            var open = OpenNotebooks.Find(await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Sections, ct).ConfigureAwait(false));
            notebook = open.FirstOrDefault(n => n.Key.Length > 0 && GrantKeys.Comparer.Equals(n.Key, Entry.NotebookPath))
                ?? throw new OneNoteException(
                    ErrorCode.ObjectNotFound,
                    $"The notebook of journal entry {entryId:D} ({entryFile}) isn't open in OneNote, so nothing was restored.",
                    userAction: $"Ask the user to open the notebook at {Entry.NotebookPath} in OneNote, then retry.",
                    retryable: true); // AD-9: retryable once the user opens it (AD-8)

            access.CheckNotebook(notebook);
        }

        /// <summary>Whether a <c>hierarchy</c> entry's XML is a section group's (its root); false when it isn't readable.</summary>
        private static bool IsGroup(JournalEntry entry)
        {
            try
            {
                return entry.Xml is { } xml && HierarchyTarget.Read(xml).Kind == HierarchyKind.SectionGroup;
            }
            catch (OneNoteXmlException)
            {
                return false;
            }
        }

        /// <summary>The entry in the old default journal, a best-effort second source: one that can't be searched has none (AD-10).</summary>
        private string? FindInOld(string? old)
        {
            if (old is null)
            {
                return null;
            }

            try
            {
                return JournalFiles.Find(old, entryId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        private JournalEntry ReadEntry()
        {
            string? path;
            try
            {
                // The journal first, then the old default journal, read in place as a second source (AD-10 Where the files live).
                var snapshot = settings();
                path = JournalFiles.Find(snapshot.Journal.Path, entryId) ?? FindInOld(snapshot.OldJournalPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new OneNoteException(ErrorCode.JournalFailed, $"The journal folder couldn't be searched for entry {entryId:D} ({ex.GetType().Name}).", innerException: ex);
            }

            if (path is null)
            {
                throw new OneNoteException(
                    ErrorCode.ObjectNotFound,
                    $"No journal entry has the ID {entryId:D}, so nothing was restored.",
                    userAction: UnknownEntryUserAction);
            }

            entryFile = Path.GetFileName(path);
            entryFolder = Path.GetDirectoryName(path) ?? string.Empty;
            var read = JournalStore.Read(path);

            // Found by name only: a renamed or copied file must not restore another snapshot under this ID.
            if (read.EntryId != entryId)
            {
                throw new OneNoteException(
                    ErrorCode.JournalFailed,
                    $"The journal file {entryFile} found for entry {entryId:D} holds entry {read.EntryId:D}, not that entry, so nothing was restored.");
            }

            switch (read.SnapshotKind)
            {
                case JournalEntry.PageKind:
                    break;
                case "onenoteBackup":
                    throw new OneNoteException(
                        ErrorCode.NotSupported,
                        $"Journal entry {entryId:D} ({entryFile}) holds a OneNote backup of a section, which restore_from_journal doesn't restore, so nothing was restored.",
                        userAction: string.IsNullOrEmpty(read.BackupFile)
                            ? $"The entry file {entryFile} is in the journal folder (journal.path in settings.json) for its 30 days."
                            : $"The backup file {Path.GetFileName(read.BackupFile)} is in the backups folder inside the journal folder (journal.path in settings.json), kept for 30 days. "
                                + "The user can copy it outside the journal folder and open the copy in OneNote (File > Open), though that may not bring the section back; never open the file where it is, since the journal's pruning and uninstall --purge delete it, edits included.");
                case JournalEntry.HierarchyKind when read.OperationClass == nameof(OperationClass.SoftDelete):
                    // Q4 (Phill, 2026-11-13, 5.5 plan): say where a soft-deleted section or section group went.
                    throw new OneNoteException(
                        ErrorCode.NotSupported,
                        $"Journal entry {entryId:D} ({entryFile}) records a soft-deleted {(IsGroup(read) ? "section group" : "section")}, which restore_from_journal doesn't restore, so nothing was restored.",
                        userAction: IsGroup(read)
                            ? $"The section group dissolved when it was deleted: its sections are in its notebook's recycle bin one by one. The user can restore each from the Recycle Bin in OneNote, and the entry file {entryFile} (journal.path in settings.json, kept 30 days) records how the group was laid out, to rebuild it."
                            : $"Section {read.ObjectId} is in its notebook's recycle bin under the same ID. The user can restore it from the Recycle Bin in OneNote.");
                default:
                    throw new OneNoteException(
                        ErrorCode.NotSupported,
                        $"Journal entry {entryId:D} ({entryFile}) is a {(read.SnapshotKind.Length == 0 ? "non-page" : read.SnapshotKind)} snapshot, and restore_from_journal restores pages only, so nothing was restored.",
                        userAction: $"The entry file {entryFile} is in the journal folder (journal.path in settings.json) for its 30 days; restore it by hand from there.");
            }

            if (read.Xml is null)
            {
                throw new OneNoteException(ErrorCode.JournalFailed, $"Journal entry {entryId:D} ({entryFile}) holds no page XML.");
            }

            return read;
        }

        public override async Task ReadAsync(CancellationToken ct)
        {
            var nb = notebook ?? throw new InvalidOperationException("Step 1 hasn't found the notebook.");
            var xml = await gateway.GetHierarchyAsync(nb.Id, HierarchyScope.Sections, ct).ConfigureAwait(false);
            var live = XmlReads.Readable(() => NotebookSections.Find(xml), "GetHierarchy").Where(s => !s.InRecycleBin).ToList();
            target = IsProtected ? ProtectedTarget(live) : Target(live);
        }

        /// <summary>A protected entry's only target: the live section with its <c>SectionKey</c>, still protected (AD-8; 2.3 Q6).</summary>
        private NotebookSection ProtectedTarget(IReadOnlyList<NotebookSection> live)
        {
            var section = live.FirstOrDefault(s => s.Path.Length > 0 && GrantKeys.Comparer.Equals(GrantKeys.SectionKey(s.Path), Entry.SectionKey!));
            if (section is null)
            {
                throw new OneNoteException(
                    ErrorCode.ObjectNotFound,
                    $"The password-protected section journal entry {entryId:D} came from is gone, so nothing was restored.",
                    userAction: $"A protected page goes back only into its own protected section. The entry file {entryFile} stays in the journal folder (journal.path in settings.json) for its 30 days.",
                    retryable: false);
            }

            if (!Protection.From(settings(), oneDrive()).IsProtected(section))
            {
                // AD-9: retryable once the user protects the section again at the same path (entry 15: or it is under the
                // opened-copies or backups folder, or a loose copy in an export folder, again).
                throw new OneNoteException(
                    ErrorCode.ObjectNotFound,
                    $"The section journal entry {entryId:D} came from is no longer protected (password-protected, or under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder), so nothing was restored.",
                    userAction: $"A protected page goes back only into its own section while it is protected. Ask the user to password-protect that section again in OneNote (same path), then retry; an export folder no longer protects a notebook's sections. The entry file {entryFile} stays in the journal folder (journal.path in settings.json) for its 30 days.",
                    retryable: true);
            }

            return section;
        }

        /// <summary>An unprotected entry's target: its <c>parentId</c>, else its <c>parentNamePath</c>, else <c>Recovered</c> (null: made in step 7).</summary>
        private NotebookSection? Target(IReadOnlyList<NotebookSection> live)
        {
            if (Entry.ParentId.Length > 0 && live.FirstOrDefault(s => string.Equals(s.Id, Entry.ParentId, StringComparison.Ordinal)) is { } own)
            {
                return own;
            }

            var byPath = JournalTargets.SectionsAt(live, Entry.ParentNamePath);
            if (byPath.Count == 1)
            {
                fallback = "parentNamePath";
                return byPath[0];
            }

            fallback = RecoveredSectionName;
            return live.FirstOrDefault(s => s.Groups.Count == 0 && string.Equals(s.Name, RecoveredSectionName, StringComparison.OrdinalIgnoreCase));
        }

        public override void Validate()
        {
            if (target is { Locked: true } locked)
            {
                throw new OneNoteException(ErrorCode.SectionLocked, $"Section {locked.Id} is locked, so journal entry {entryId:D} wasn't restored.");
            }

            // Both variants step 7 may send (with kept files, and Q2's retry without them), built with a stand-in ID and
            // gated before COM; step 7 gates the exact XML it sends again.
            var standIn = Entry.ObjectId.Length > 0 ? Entry.ObjectId : "{00000000-0000-0000-0000-000000000000}{1}{B0}";
            Gate(Build(standIn, keepFiles: true, standInCopies: true));
            Gate(Build(standIn, keepFiles: false));
        }

        /// <summary>
        /// Backlog 40: the entry's kept copies (<see cref="JournalEntry.KeptFiles"/>), each written to a new <c>{GUID}.bin</c>
        /// in the temp folder. A copy that is gone, altered or can't be decrypted makes none; its element then falls back to
        /// the 2026-11-12 temp rule (Q7). Only indices of the entry's own XML count, one copy each.
        /// </summary>
        private void MakeTemporaryCopies()
        {
            if (Entry.KeptFiles is not { Count: > 0 } kept || entryFolder.Length == 0)
            {
                return;
            }

            var files = XmlReads.Readable(() => ImageCount.Files(Entry.Xml!), "The journal entry");
            var temp = tempFolder();
            foreach (var file in kept.Where(k => k.Index >= 0 && k.Index < files.Count && Matches(k, files[k.Index])).DistinctBy(k => k.Index))
            {
                if (copies.Materialise(entryFolder, entryFile, Entry.EntryId, IsProtected, file, temp) is { } path)
                {
                    temporaryCopies[file.Index] = path;
                }
            }
        }

        /// <summary>
        /// Backlog 40 review: a kept copy is used only for an element of its kind, and of its <c>objectID</c> when both have
        /// one; an entry whose <c>keptFiles</c> don't match its XML falls back to the temp rule (Q7) for that element.
        /// </summary>
        private static bool Matches(KeptFile kept, PageFile element) =>
            string.Equals(kept.Kind, element.Kind, StringComparison.Ordinal)
            && (kept.ObjectId is null || element.ObjectId is null || string.Equals(kept.ObjectId, element.ObjectId, StringComparison.Ordinal));

        /// <summary>True for an entry from a protected section, whose temporary copies are decrypted plaintext.</summary>
        public bool IsProtectedEntry => entry?.SectionKey is not null;

        /// <summary>
        /// Deletes the temporary copies step 7 made (backlog 40) and returns how many couldn't be: those stay listed for one
        /// more try, and are otherwise left to the temp folder's own cleanup. Safe to call from another thread once the
        /// pipeline is done with this restore.
        /// </summary>
        /// <summary>
        /// <see cref="DeleteTemporaryCopies"/>, and once more after a short wait when some couldn't be deleted (backlog 40,
        /// Phill, 2026-12-04); returns how many still couldn't.
        /// </summary>
        public async Task<int> DeleteTemporaryCopiesWithRetryAsync()
        {
            if (DeleteTemporaryCopies() == 0)
            {
                return 0;
            }

            await Task.Delay(TemporaryCopyRetryDelay).ConfigureAwait(false);
            return DeleteTemporaryCopies();
        }

        public int DeleteTemporaryCopies()
        {
            lock (temporaryCopies)
            {
                foreach (var (index, path) in temporaryCopies.ToList())
                {
                    try
                    {
                        File.Delete(path);
                        temporaryCopies.Remove(index);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        // Held open by OneNote or a scanner: kept for the next try.
                    }
                }

                return temporaryCopies.Count;
            }
        }

        /// <summary>The AD-16 gate on XML about to be sent: a schema problem is <see cref="ErrorCode.InvalidXml"/>, naming positions and element names only; HTML a page write refuses is <see cref="ErrorCode.InvalidArgument"/>, as for a page write.</summary>
        private void Gate(RestoredPageXml built)
        {
            var problems = SchemaValidation.Problems(built.Xml);
            if (problems.Count > 0)
            {
                throw new OneNoteException(
                    ErrorCode.InvalidXml,
                    string.Create(CultureInfo.InvariantCulture, $"The page in journal entry {entryId:D} ({entryFile}) doesn't match the OneNote 2013 schema at {problems.Count} place(s) (first: line {problems[0].Line}, position {problems[0].Position}{(problems[0].DisplayName is { } name ? ", " + name : string.Empty)}), so it wasn't written."),
                    userAction: $"The entry file {entryFile} stays in the journal folder (journal.path in settings.json) for its 30 days.");
            }

            // Phill, 2026-11-13: the page-write HTML check on the text runs too, with no read to compare against, so a
            // forged entry never carries what a page write refuses. Runs in step 3, before the page is created.
            if (UpdatePageContentWrite.HtmlRefusal(built.Xml, null, $"The page in journal entry {entryId:D} ({entryFile})") is { } refusal)
            {
                throw refusal;
            }
        }

        private RestoredPageXml Build(string pageId, bool keepFiles, bool standInCopies = false)
        {
            // Backlog 40: a kept copy's temporary file in place of pathCache; else Q7, the 2026-11-12 temp rule.
            var kept = standInCopies
                ? (Entry.KeptFiles ?? []).Select(k => k.Index).ToHashSet()
                : [];
            string? PathCacheFor(int index, string? pathCache) =>
                temporaryCopies.TryGetValue(index, out var copy) ? copy
                : kept.Contains(index) ? Path.Combine(Path.GetTempPath(), "{00000000-0000-0000-0000-000000000000}.bin")
                : pathCache is not null && keepPathCache(pathCache) ? pathCache
                : null;

            try
            {
                return RestoredPage.Build(Entry.Xml!, pageId, PathCacheFor, keepFiles);
            }
            catch (OneNoteXmlException ex)
            {
                // The parse message carries positions and element names only (AD-13).
                throw new OneNoteException(ErrorCode.JournalFailed, $"The page in journal entry {entryId:D} ({entryFile}) can't be read: {ex.Message}");
            }
        }

        public override async Task<Restored> CallAsync(CancellationToken ct)
        {
            // Backlog 40: before anything is created, so a copy that can't be made changes nothing but what is sent.
            MakeTemporaryCopies();
            var sectionId = target?.Id ?? await gateway.CreateSectionAsync(notebook!.Id, FileName, ct).ConfigureAwait(false);
            var style = XmlReads.Readable(() => RestoredPage.HasTitle(Entry.Xml!), "The journal entry") ? NewPageStyle.BlankPageWithTitle : NewPageStyle.BlankPageNoTitle;
            createdPageId = await gateway.CreateNewPageAsync(sectionId, style, ct).ConfigureAwait(false);
            var pageId = createdPageId;

            RestoredPageXml sent;
            try
            {
                var date = await ClearTemplateAsync(pageId, ct).ConfigureAwait(false);
                sent = Build(pageId, keepFiles: true);
                Gate(sent);
                try
                {
                    colours |= await gateway.UpdatePageContentAsync(sent.Xml, date, ct).ConfigureAwait(false);
                }
                catch (OneNoteException ex) when (sent.KeptFiles > 0 && OneNoteMayHaveRefusedFiles(ex))
                {
                    // Q2: one more try without the files, into this call's own page, only while it is still empty.
                    var basic = await gateway.GetPageContentAsync(pageId, PageInfo.Basic, ct).ConfigureAwait(false);
                    if (XmlReads.Readable(() => RestoredPage.HasContent(basic), "GetPageContent"))
                    {
                        throw;
                    }

                    refused = sent.KeptFiles;
                    sent = Build(pageId, keepFiles: false);
                    Gate(sent);
                    colours |= await gateway.UpdatePageContentAsync(sent.Xml, LastModified(basic), ct).ConfigureAwait(false);
                }
            }
            catch (OneNoteException ex)
            {
                // Q3: the page exists but may be empty; the step's own code and retry rule stand (outcomeUnknown is the pipeline's).
                throw new OneNoteException(
                    ex.Code,
                    $"{ex.Message} {FailureNote}",
                    ex.ComHResult,
                    ex,
                    ex.OutcomeUnknown,
                    EmptyPageUserAction(pageId) + " " + (ex.UserAction ?? ToolErrors.UserAction(ex.Code)),
                    ex.Retryable,
                    userActionCoversUnknownOutcome: ex.UserAction is not null && ex.UserActionCoversUnknownOutcome);
            }

            written = sent;
            return new Restored(pageId, sectionId, Warnings(sent, RestoredPage.NoBinaries));
        }

        /// <summary>
        /// Backlog 35: compares the new page's images, attachments and media files with those in the XML finally sent, so
        /// what restore left out or OneNote refused isn't counted again. A shortfall is re-read once more after
        /// <see cref="RecheckDelay"/>, in case OneNote hadn't settled the page; the last read that answered decides. Reads
        /// only: the write is never repeated. In a protected section it runs under the write grant (AD-7, AD-21). Every
        /// restored page is re-read, binaries sent or not, so its styles are compared too (backlog 61).
        /// </summary>
        public override async Task<Restored> AfterCallAsync(Restored result, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(result);
            var sent = written ?? throw new InvalidOperationException("Step 7 hasn't written the page.");
            // Backlog 61 (Phill): every restored page is re-read once, for its styles; with no binary sent, nothing is lost
            // and there is no second read.
            var binaries = RestoredPage.Binaries(sent.Xml);
            var (lost, after) = await LostAsync(result.PageId, binaries, ct).ConfigureAwait(false);
            if (lost.Count == 0)
            {
                return result with { Warnings = [.. result.Warnings, .. StyleWarnings(result.PageId, !IsProtected, sent.Xml, after)] };
            }

            var confirmed = true;
            try
            {
                await recheckDelay(RecheckDelay, ct).ConfigureAwait(false);
                (lost, after) = await LostAsync(result.PageId, binaries, ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The first re-read answered: whatever stops the second, its counts are reported (AD-8).
            catch (Exception)
#pragma warning restore CA1031
            {
                // The first re-read's counts stand: it did answer. The message says they weren't confirmed.
                confirmed = false;
            }

            return result with { Warnings = [.. Warnings(sent, lost, confirmed), .. StyleWarnings(result.PageId, !IsProtected, sent.Xml, after)] };
        }

        /// <summary>The re-read threw (its deadline or a cancel included): the restore stands, with <c>readBackFailed</c>.</summary>
        public override Restored AfterCallFailed(Restored result, Exception exception)
        {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(exception);
            var why = exception switch
            {
                OneNoteException one => one.Code.ToString(),
                OperationCanceledException => "the write's deadline or a cancel",
                _ => exception.GetType().Name,
            };
            var binaries = written is { } sent && RestoredPage.Binaries(sent.Xml).Count > 0;
            return result with
            {
                Warnings = [.. result.Warnings, new ToolWarning(
                    ToolWarnings.ReadBackFailed,
                    $"The page was restored as {result.PageId}, but it couldn't be re-read afterwards ({why}), so whether OneNote kept the {(binaries ? "images, attachments, media and styles" : "styles")} sent wasn't checked.",
                    $"Don't restore the entry again: the new page exists. Read the page (get_page_content), or ask the user to look at it in OneNote if you can't read it, to check that its {(binaries ? "images, attachments, recordings and styles are there" : "styles are as they were")}.")],
            };
        }

        /// <summary>One re-read of the new page: what it lacks of <paramref name="binaries"/>, and the XML read, for the style check (backlog 61).</summary>
        private async Task<(IReadOnlyDictionary<string, int> Lost, string After)> LostAsync(string pageId, IReadOnlyDictionary<string, int> binaries, CancellationToken ct)
        {
            var after = await gateway.GetPageContentAsync(pageId, PageInfo.Basic, ct).ConfigureAwait(false);
            return (XmlReads.Readable(() => RestoredPage.Lost(binaries, after), $"GetPageContent({pageId})"), after);
        }

        /// <summary>Q4: deletes each top-level object a template put on the new page, then returns the page's date for the content write.</summary>
        private async Task<string> ClearTemplateAsync(string pageId, CancellationToken ct)
        {
            var basic = await gateway.GetPageContentAsync(pageId, PageInfo.Basic, ct).ConfigureAwait(false);
            var template = XmlReads.Readable(() => RestoredPage.TemplateObjectIds(basic), "GetPageContent");
            foreach (var objectId in template)
            {
                await gateway.DeletePageContentAsync(pageId, objectId, LastModified(basic), ct).ConfigureAwait(false);
                basic = await gateway.GetPageContentAsync(pageId, PageInfo.Basic, ct).ConfigureAwait(false);
            }

            return LastModified(basic);
        }

        private static string LastModified(string pageXml) =>
            XmlReads.Readable(() => PageBasis.From(pageXml), "GetPageContent").LastModifiedTime ?? string.Empty;

        /// <summary>
        /// Q2's retry condition: a definite failure (not AD-9's ambiguous ones) that isn't about the page or OneNote's state
        /// (<c>ModalDialogOpen</c>, <c>ComBusy</c>, <c>SectionLocked</c>, <c>StaleWrite</c>), nor the server's own <c>Internal</c>
        /// with no HRESULT (a write whose pending-write record couldn't be created, AD-18): that one never reached OneNote.
        /// </summary>
        private static bool OneNoteMayHaveRefusedFiles(OneNoteException ex) =>
            !WritePipeline.IsAmbiguous(ex)
            && ex.Code is not (ErrorCode.ModalDialogOpen or ErrorCode.ComBusy or ErrorCode.SectionLocked or ErrorCode.StaleWrite)
            && ex is not { Code: ErrorCode.Internal, ComHResult: null };

        private List<ToolWarning> Warnings(RestoredPageXml sent, IReadOnlyDictionary<string, int> lost, bool confirmed = true)
        {
            var warnings = new List<ToolWarning>();
            var counts = new Dictionary<string, int>(sent.Dropped, StringComparer.Ordinal);
            var missingImages = Entry.MissingBinary.Count(m => m.Kind == MissingBinary.ImageKind);
            if (missingImages > 0)
            {
                counts[RestoredPage.ImageKind] = counts.GetValueOrDefault(RestoredPage.ImageKind) + missingImages;
            }

            // The advice for what was never sent, before the re-read's shortfall joins the counts: that has its own.
            var advice = MissingBinaryAdvice(counts);
            foreach (var (kind, count) in lost)
            {
                counts[kind] = counts.GetValueOrDefault(kind) + count;
            }

            if (counts.Values.Sum() > 0)
            {
                var message = $"The page was restored without some of its binaries ({ByKind(counts)}).";
                if (refused > 0)
                {
                    message += string.Create(CultureInfo.InvariantCulture, $" OneNote refused the {refused} attachment or media file(s) sent from their temporary copies, so the page was written without them.");
                }

                if (lost.Count > 0)
                {
                    message += $" Sent, but not on the new page when it was re-read after the write: {ByKind(lost)}.";
                    if (!confirmed)
                    {
                        message += " A second re-read, to confirm that, didn't complete.";
                    }

                    advice = advice.Length == 0 ? LostAdvice : $"{advice} {LostAdvice}";
                }

                warnings.Add(new ToolWarning(ToolWarnings.BinaryMissing, message, advice));
            }

            if (fallback is { } used)
            {
                warnings.Add(new ToolWarning(
                    ToolWarnings.RestoredElsewhere,
                    used == RecoveredSectionName
                        ? $"The entry's section is gone, so the page was restored into the notebook's {RecoveredSectionName} section."
                        : "The entry's section ID is gone, so the page was restored into the section at the entry's parentNamePath.",
                    "meta.parentId is the section the page is in now."));
            }

            warnings.AddRange(ColourSwitchWarnings.For(colours));
            return warnings;
        }

        /// <summary>binaryMissing's userAction for what the re-read didn't find (backlog 35): a re-read can be early, so look first.</summary>
        private const string LostAdvice =
            "For what was sent but wasn't on the re-read page, look at the new page first (get_page_content, or ask the user to look in OneNote if you can't read it): it may be there by now. Tell the user; if it's gone, add it again only from the original file.";

        private static string ByKind(IReadOnlyDictionary<string, int> counts)
        {
            string[] order = [RestoredPage.ImageKind, RestoredPage.InkKind, RestoredPage.AttachmentKind, RestoredPage.MediaKind, RestoredPage.OtherKind];
            return string.Join(", ", order.Where(k => counts.GetValueOrDefault(k) > 0).Select(k => string.Create(CultureInfo.InvariantCulture, $"{counts[k]} {k}")));
        }

        /// <summary>binaryMissing's userAction: one sentence per group of kinds left out or refused, so the advice matches the counts.</summary>
        private string MissingBinaryAdvice(Dictionary<string, int> counts)
        {
            var keptAny = Entry.KeptFiles is { Count: > 0 } || Entry.MissingBinary.Any(m => m.Reason is not null);
            bool Any(params string[] kinds) => kinds.Any(k => counts.GetValueOrDefault(k) > 0);
            var advice = new List<string>();
            if (Any(RestoredPage.ImageKind, RestoredPage.InkKind))
            {
                advice.Add("Images and ink missing from the snapshot weren't on this PC when it was taken; re-insert any you still have.");
            }

            if (Any(RestoredPage.AttachmentKind, RestoredPage.MediaKind))
            {
                advice.Add(keptAny
                    ? "Attachments and media the journal didn't keep a copy of (too large, the copies full, or unreadable when the page was deleted) come back only while OneNote's temporary copy still exists; re-insert any that are missing from the original files."
                    : "Attachments and media come back only while OneNote's temporary copy still exists; re-insert any that are missing from the original files.");
            }

            if (Any(RestoredPage.OtherKind))
            {
                advice.Add("Other embedded content, such as HTML blocks and printouts, isn't restored; add it back by hand if you need it.");
            }

            return string.Join(" ", advice);
        }
    }
}
