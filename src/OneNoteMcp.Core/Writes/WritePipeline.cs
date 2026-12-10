using System.Globalization;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// AD-7's step runner: the one path every write takes. It owns the order, the lock, the deadline and the outcome; a
/// <see cref="WriteOperation{TResult}"/> supplies the steps.
/// <list type="number">
/// <item>Access check (<see cref="WriteOperation{TResult}.AuthorizeAsync"/>). When it finds a notebook with a path but no
/// write grant, and the call can ask (<see cref="ToolCallContext.Prompt"/>), it raises the write-grant dialog
/// (<see cref="WriteGrantDialog"/>, AD-6) with the deadline paused and on the client's token only, then runs the check
/// once more, with no second grant dialog for the same notebook key (a move between two notebooks may ask once for each,
/// story 3.4 Q3). A page write whose XML names new file paths throws
/// <see cref="FilePathsUnconfirmed"/> from step 1; the runner then raises the file-path dialog (<see cref="FilePathDialog"/>,
/// AD-7) the same way, at most once, and runs step 1 again. A permanent delete without a stored permanent-delete grant
/// throws <see cref="PermanentDeleteUnconfirmed"/>; the runner raises the one-call confirmation
/// (<see cref="PermanentDeleteDialog"/>; 5.6 plan Q1 c) the same way, at most once, and runs step 1 again. An export whose
/// target is outside every export root throws <see cref="ExportFolderUnapproved"/>; the runner raises the export-folder question
/// (<see cref="ExportFolderDialog"/>; #337) the same way, at most once, and runs step 1 again, which reads settings.json afresh.</item>
/// <item>Take the write lock (AD-18), waiting up to <c>timeouts.callSeconds</c>, capped by what is left of the deadline.
/// A wait that expires is <see cref="ErrorCode.ComBusy"/>, retryable. Then, while the gateway reports an abandoned write
/// still outstanding, or another server process's pending-write record is under 15 minutes old
/// (<see cref="PendingWrites"/>, AD-18), the pipeline is <see cref="ErrorCode.ComBusy"/>, retryable, before anything is read
/// (AD-3). Then every
/// notebook whose write grant step 1 checked is walked to again (<see cref="WriteAccess.ReResolveAsync"/>): one that changed
/// is <see cref="ErrorCode.WriteNotGranted"/>, retryable, before step 3 (AD-7; story 3.12), unless the operation re-resolves
/// its own (<see cref="WriteOperation{TResult}.ReResolvesNotebooks"/>).</item>
/// <item>Read the current state; 4. validate; 5. optimistic check; 6. snapshot (AD-8). A step-6 failure that isn't a
/// <see cref="OneNoteException"/> (the snapshot's own COM reads keep their codes) or a cancellation becomes
/// <see cref="ErrorCode.JournalFailed"/>; like any failure before step 7, it is never <c>outcomeUnknown</c>. A step-6 write
/// that may still run in OneNote (a section backup's <c>Publish</c> that timed out) keeps the lock as a step-7 one does.</item>
/// <item value="7">The COM call. A failure here with <see cref="ErrorCode.Timeout"/>, <see cref="ErrorCode.ComUnavailable"/>
/// or <see cref="ErrorCode.Cancelled"/>, or with HRESULT <c>0x800706BE</c>, may have written: it gets
/// <c>outcomeUnknown</c> (AD-9). No failure before step 7 ever does. After a successful call, still under the lock, the
/// operation's <see cref="WriteOperation{TResult}.AfterCallAsync"/> (the <c>PageWrite</c> read-back) runs; whatever it
/// throws goes to <see cref="WriteOperation{TResult}.AfterCallFailed"/> and never fails the write.</item>
/// <item>Release the lock, after dropping the written pages from the search page-text cache, whatever the outcome. After a
/// step-7 failure, while the gateway reports an abandoned write still running in OneNote, the lock is kept (in the
/// background; the result isn't delayed) until that call returns or the deadline runs out, whichever is first (AD-3).</item>
/// </list>
/// The whole pipeline has a deadline, 120 s by default and 600 s for <see cref="OperationClass.PermanentDelete"/>, which
/// publishes (AD-7), not counting time spent on the grant dialog; a deadline given to the constructor (a test's) overrides
/// both. Its expiry is
/// <see cref="ErrorCode.Timeout"/>. The
/// client's own cancellation stays an <see cref="OperationCanceledException"/> before step 7, which the tool runner
/// reports as <see cref="ErrorCode.Cancelled"/>.
/// </summary>
public sealed class WritePipeline
{
    /// <summary>AD-7's deadline for a class that doesn't publish.</summary>
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromSeconds(120);

    /// <summary>AD-7's deadline for a class that publishes: <see cref="OperationClass.PermanentDelete"/> (and epic 3's <c>ExternalWrite</c>).</summary>
    public static readonly TimeSpan PublishingDeadline = TimeSpan.FromSeconds(600);

    /// <summary>The HRESULT that can mean OneNote crashed during the call (AD-9): RPC_S_CALL_FAILED.</summary>
    public const int CallFailedHResult = unchecked((int)0x800706BE);

    private readonly WriteLock writeLock;
    private readonly IOneNoteGateway gateway;
    private readonly PageTextCache? cache;
    private readonly Func<SettingsSnapshot> settings;
    private readonly TimeProvider clock;
    private readonly TimeSpan? deadlineOverride;
    private readonly WriteGrantDialog? dialog;
    private readonly Func<OneDriveFolders>? oneDrive;
    private readonly PendingWrites? pendingWrites;

    /// <param name="writeLock">The write lock (AD-18).</param>
    /// <param name="gateway">The gateway the operations call, asked after a step-7 failure whether an abandoned write is still running.</param>
    /// <param name="cache">This process's search page-text cache, or null when there is none.</param>
    /// <param name="settings">Reads <c>settings.json</c> for <c>timeouts.callSeconds</c>, once per write.</param>
    /// <param name="clock">The clock the deadline runs on.</param>
    /// <param name="deadline">The pipeline deadline for every class, a test's override; when null, each class's own (<see cref="DeadlineFor"/>).</param>
    /// <param name="dialog">The write-grant dialog step 1 raises (AD-6), or null for none.</param>
    /// <param name="oneDrive">
    /// The OneDrive folders, for backlog 13's shallow-root check: step 1 refuses every write with <c>SettingsInvalid</c> while an
    /// export folder is a OneDrive folder or one folder below one; null for no check. (Entry 15's guard is gone: #337.)
    /// </param>
    /// <param name="pendingWrites">The pending-write records step 2 checks for other processes' writes (AD-18), or null for none.</param>
    public WritePipeline(WriteLock writeLock, IOneNoteGateway gateway, PageTextCache? cache, Func<SettingsSnapshot> settings, TimeProvider? clock = null, TimeSpan? deadline = null, WriteGrantDialog? dialog = null, Func<OneDriveFolders>? oneDrive = null, PendingWrites? pendingWrites = null)
    {
        ArgumentNullException.ThrowIfNull(writeLock);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(settings);
        this.writeLock = writeLock;
        this.gateway = gateway;
        this.cache = cache;
        this.settings = settings;
        this.clock = clock ?? TimeProvider.System;
        deadlineOverride = deadline;
        this.dialog = dialog;
        this.oneDrive = oneDrive;
        this.pendingWrites = pendingWrites;
    }

    /// <summary>The deadline for a class that doesn't publish: the constructor's, else <see cref="DefaultDeadline"/>.</summary>
    public TimeSpan Deadline => deadlineOverride ?? DefaultDeadline;

    /// <summary>The deadline a write of <paramref name="operationClass"/> runs under (AD-7): the constructor's when given.</summary>
    public TimeSpan DeadlineFor(OperationClass operationClass) =>
        deadlineOverride ?? (operationClass is OperationClass.PermanentDelete or OperationClass.ExternalWrite ? PublishingDeadline : DefaultDeadline);

    /// <summary>Runs <paramref name="operation"/> through steps 1 to 8 and returns its COM call's result.</summary>
    public async Task<TResult> RunAsync<TResult>(ToolCallContext context, WriteOperation<TResult> operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operation);

        var deadline = DeadlineFor(operation.Class);
        var start = clock.GetTimestamp();
        var paused = TimeSpan.Zero;
        using var deadlineSource = new CancellationTokenSource(deadline, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadlineSource.Token);
        var token = linked.Token;
        WriteLockHold? hold = null;
        var callFailed = false;
        var calling = false;
        try
        {
            // 1. Access check. A missing write grant may raise the grant dialog (AD-6), and new file paths in a page write
            // the file-path dialog (AD-7); after each, step 1 runs once more. Each dialog is raised at most once, the grant
            // dialog at most once per notebook key, so a move between two notebooks can ask for both (story 3.4 Q3).
            // Backlog 13 Q3: an export folder that is a OneDrive folder, or one folder below one, disables writes, like an
            // invalid settings.json, until the user changes it (entry 15's notebook guard is gone: #337, Phill, 2026-12-10).
            // An invalid or newer file is refused by each write's own EnsureWritable, with its own message, so the check
            // runs only on a readable one. A root the user approved from the chat can be removed from the chat too.
            if (oneDrive is not null
                && settings() is { Status: SettingsStatus.Ok or SettingsStatus.Absent } readable
                && ShallowExportRoots.Find(readable.ExportRoots.Paths, oneDrive()) is { } problem)
            {
                throw new OneNoteException(
                    ErrorCode.SettingsInvalid,
                    problem.Message + " Writes are disabled until then.",
                    userAction: readable.ExportRoots.ChatFolderFor(problem.Root) is not null
                        ? ChatRootUserAction(problem.Root)
                        : "Ask the user to change exportRoots in settings.json, then retry.");
            }

            var askedGrant = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var askedPaths = false;
            var askedPermanent = false;
            var askedExportFolder = false;
            var granted = WriteAccess.BeginLedger();
            while (true)
            {
                try
                {
                    // Only the grants of the try that passes count (story 3.12).
                    granted.Clear();
                    await operation.AuthorizeAsync(token).ConfigureAwait(false);
                    break;
                }
                catch (WriteGrantMissing missing) when (!askedGrant.Contains(missing.Key) && dialog is not null && context.Prompt is { } prompt)
                {
                    askedGrant.Add(missing.Key);
                    await PausedAsync(() => dialog.AskAsync(prompt, missing, ct)).ConfigureAwait(false);
                }
                catch (FilePathsUnconfirmed unconfirmed) when (!askedPaths && context.Prompt is { } prompt)
                {
                    askedPaths = true;
                    await PausedAsync(() => FilePathDialog.AskAsync(prompt, unconfirmed, ct)).ConfigureAwait(false);
                    unconfirmed.Confirm();
                }
                catch (PermanentDeleteUnconfirmed unconfirmed) when (!askedPermanent && context.Prompt is { } prompt)
                {
                    askedPermanent = true;
                    await PausedAsync(() => PermanentDeleteDialog.AskAsync(prompt, unconfirmed, ct)).ConfigureAwait(false);
                    unconfirmed.Confirm();
                }
                catch (ExportFolderUnapproved unapproved) when (!askedExportFolder && context.Prompt is { } prompt)
                {
                    // #337 (Fable F7): asked once; an Allow stores the root, and step 1 runs again on a fresh settings.json.
                    askedExportFolder = true;
                    await PausedAsync(() => ExportFolderDialog.AskAsync(prompt, unapproved, ct)).ConfigureAwait(false);
                }
            }

            // The deadline is paused while the user decides: a dialog waits on the client's token only, and nothing is
            // held meanwhile (no STA call, no write lock, no settings mutex).
            async Task PausedAsync(Func<Task> ask)
            {
                token.ThrowIfCancellationRequested();
                deadlineSource.CancelAfter(Timeout.InfiniteTimeSpan);
                var pausedAt = clock.GetTimestamp();
                try
                {
                    await ask().ConfigureAwait(false);
                }
                finally
                {
                    paused += clock.GetElapsedTime(pausedAt);
                    var left = deadline - (clock.GetElapsedTime(start) - paused);
                    if (left > TimeSpan.Zero)
                    {
                        deadlineSource.CancelAfter(left);
                    }
                    else
                    {
                        await deadlineSource.CancelAsync().ConfigureAwait(false);
                    }
                }

                token.ThrowIfCancellationRequested();
            }

            // 2. The write lock.
            var call = settings().Timeouts.Call;
            hold = await LockAndDeadline.AcquireAsync(
                writeLock,
                context.CorrelationId,
                call,
                deadline - (clock.GetElapsedTime(start) - paused),
                ex => DeadlineExpired(deadline, written: false, ex),
                token).ConfigureAwait(false);

            // AD-3: while an abandoned write is still outstanding in this process, or recorded by another one (backlog 31), a
            // new write is ComBusy, before it reads anything (story 2.9; the 2.7 forward note).
            LockAndDeadline.ThrowIfAbandonedWriteOutstanding(gateway, "nothing was read or written", pendingWrites);

            // AD-7: every notebook step 1 granted is re-resolved under the lock, so a section moved to another notebook
            // since can't take that grant (story 3.12; epic 2's create-page race). The moves and the permanent delete do
            // their own (ReResolvesNotebooks).
            if (!operation.ReResolvesNotebooks)
            {
                await WriteAccess.ReResolveAsync(gateway, [.. granted], token).ConfigureAwait(false);
            }

            // 3–6. Read, validate, optimistic check, snapshot.
            await operation.ReadAsync(token).ConfigureAwait(false);
            operation.Validate();
            await operation.CheckBasisAsync(token).ConfigureAwait(false);
            try
            {
                await operation.SnapshotAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A step-6 write (a section backup's Publish, story 5.6) may still be running in OneNote: keep the lock
                // until it settles, as after a step-7 failure. Never outcomeUnknown: the delete itself didn't run.
                callFailed = !AbandonedWrites().IsCompleted;
                if (ex is OneNoteException or OperationCanceledException)
                {
                    throw;
                }

                // Step 6 (AD-8): any other failure to build or store the snapshot is JournalFailed, never outcomeUnknown,
                // and the COM call doesn't run. A snapshot's own COM errors keep their codes (story 2.8 decision Q3).
                throw new OneNoteException(
                    ErrorCode.JournalFailed,
                    $"The recovery snapshot couldn't be taken ({ex.GetType().Name}), so nothing was written.",
                    innerException: ex);
            }

            // 7. The COM call.
            TResult result;
            try
            {
                callFailed = true;
                calling = true;
                result = await operation.CallAsync(token).ConfigureAwait(false);
                callFailed = false;
            }
            catch (OneNoteException ex) when (IsAmbiguous(ex))
            {
                throw new OneNoteException(ex.Code, ex.Message, ex.ComHResult, ex, outcomeUnknown: true, userAction: ex.UserAction, userActionCoversUnknownOutcome: ex.UserActionCoversUnknownOutcome);
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                throw new OneNoteException(ErrorCode.Cancelled, WithNote("The write was cancelled while OneNote was making it.", operation.FailureNote), innerException: ex, outcomeUnknown: true);
            }
            catch (OperationCanceledException ex) when (deadlineSource.IsCancellationRequested)
            {
                throw DeadlineExpired(deadline, written: true, ex, operation.FailureNote);
            }

            // Between 7 and 8, under the lock: the read-back (AD-7). The write already happened, so nothing here fails
            // it: an exception, the deadline or a cancel becomes the operation's own warning.
            try
            {
                return await operation.AfterCallAsync(result, token).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The write succeeded; any read-back failure is reported as a warning, never an error.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return operation.AfterCallFailed(result, ex);
            }
        }
        catch (OperationCanceledException ex) when (deadlineSource.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Before step 7: nothing was written.
            throw DeadlineExpired(deadline, written: false, ex);
        }
        finally
        {
            // Whatever the outcome, before the lock goes (AD-7, AD-12).
            foreach (var pageId in operation.WrittenPageIds)
            {
                cache?.Remove(pageId);
            }

            // 8. Release the lock, unless a step-7 call abandoned in OneNote may still be writing (AD-3, AD-18).
            if (hold is not null)
            {
                // Also after a step 7 that returned: an operation may report a second call it abandoned as a warning
                // (create_page's subpage placement, story 3.14 review), and OneNote may still be making it. Step 2 refused
                // any write outstanding before, so one outstanding once step 7 started is this write's.
                var settling = callFailed || (calling && !AbandonedWrites().IsCompleted) ? AbandonedWrites() : Task.CompletedTask;

                // The result isn't held back: when the call is still running, the lock goes in the background, when it
                // returns or at the deadline (which doesn't count time spent on the grant dialog), after dropping the
                // written pages from the cache again (the abandoned call may have written after the first removal).
                IReadOnlyList<string> writtenPageIds = [.. operation.WrittenPageIds];
                LockAndDeadline.Release(hold, settling, deadline - (clock.GetElapsedTime(start) - paused), clock, () =>
                {
                    foreach (var pageId in writtenPageIds)
                    {
                        cache?.Remove(pageId);
                    }
                });
            }
        }
    }

    /// <summary>
    /// What to do when the shallow-root check's problem is a folder the user approved from the chat (#337, Fable F1): remove it
    /// the same way, where the form is listed, or in settings.json.
    /// </summary>
    internal static string ChatRootUserAction(string root) =>
        $"The user approved that export folder from the chat. Where request_permission is listed, call it with kind revoke, grantKind exportFolder and grantKey \"{root}\" so the user can remove it; "
        + "otherwise ask the user to remove it from exportRoots in settings.json. Then retry.";

    /// <summary>
    /// A step-7 failure that may have written (AD-9): the outcome is unknown. Also any failure already marked unknown, and any
    /// call the gateway gave up on while it still ran in OneNote, whatever its code: a hung call behind a modal box is
    /// <see cref="ErrorCode.ModalDialogOpen"/> (#340), and a rewrap keeps the hung call as its inner exception.
    /// </summary>
    public static bool IsAmbiguous(OneNoteException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Code is ErrorCode.Timeout or ErrorCode.ComUnavailable or ErrorCode.Cancelled
            || exception.ComHResult == CallFailedHResult
            || exception.OutcomeUnknown
            || OneNoteException.WasHung(exception);
    }

    private Task AbandonedWrites() => LockAndDeadline.AbandonedWrites(gateway);

    private static string WithNote(string message, string? note) => string.IsNullOrEmpty(note) ? message : message + " " + note;

    private static OneNoteException DeadlineExpired(TimeSpan deadline, bool written, Exception inner, string? note = null) => LockAndDeadline.Timeout(
        WithNote(
            string.Create(CultureInfo.InvariantCulture, $"The write didn't finish within its {deadline.TotalSeconds:0.###} s deadline")
                + (written ? ", while OneNote was making it." : "; nothing was written."),
            note),
        written,
        inner);
}
