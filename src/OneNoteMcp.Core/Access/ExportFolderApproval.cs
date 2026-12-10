using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// #337 (AD-6, AD-11): approves an export's folder as a new export root. Each approval reads OneNote's open notebooks first,
/// with one direct <c>GetHierarchy</c> outside every lock, whose failure refuses the approval (Fable F5: never the export-root
/// guard's cache); then, inside the settings lock, runs <see cref="ExportFolders.Check"/> again on the file as it is now and
/// adds the folder (<see cref="SettingsWriter.AddExportRoot"/>). The dialog route (<see cref="ExportFolderDialog"/>) and the
/// form's answer (<see cref="PermissionRequests"/>) both go through it.
/// </summary>
public sealed class ExportFolderApproval
{
    private readonly IOneNoteGateway gateway;
    private readonly SettingsWriter writer;
    private readonly TimeProvider clock;
    private readonly Func<OneDriveFolders> oneDrive;
    private readonly Func<ExportFolderEnvironment> environment;

    /// <param name="gateway">Reads the open notebooks.</param>
    /// <param name="writer">Stores the new root.</param>
    /// <param name="clock">Gives <c>grantedAt</c>.</param>
    /// <param name="oneDrive">The OneDrive folders on this machine; none known when null.</param>
    /// <param name="environment">The machine's folders (a test's made-up ones); this user's real ones when null.</param>
    public ExportFolderApproval(IOneNoteGateway gateway, SettingsWriter writer, TimeProvider? clock = null, Func<OneDriveFolders>? oneDrive = null, Func<ExportFolderEnvironment>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(writer);
        this.gateway = gateway;
        this.writer = writer;
        this.clock = clock ?? TimeProvider.System;
        this.oneDrive = oneDrive ?? (() => OneDriveFolders.None);
        var machine = new Lazy<ExportFolderEnvironment>(ExportFolderEnvironment.ForThisMachine);
        this.environment = environment ?? (() => machine.Value);
    }

    /// <summary>OneNote's open notebooks, read now; any failure throws (Fable F5: no read, no approval).</summary>
    public Task<string> OpenNotebooksAsync(CancellationToken ct) => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, ct);

    /// <summary>The checks on <paramref name="settings"/> and <paramref name="notebooksXml"/>; throws the refusal.</summary>
    public ExportFolderVerdict Check(ExportFolderCandidate candidate, SettingsSnapshot settings, string notebooksXml) =>
        ExportFolders.Check(candidate, settings, notebooksXml, oneDrive(), environment());

    /// <summary>Reads the open notebooks, then <see cref="Check"/> on <c>settings.json</c> as it is now.</summary>
    public async Task<ExportFolderVerdict> CheckAsync(ExportFolderCandidate candidate, CancellationToken ct)
    {
        var xml = await OpenNotebooksAsync(ct).ConfigureAwait(false);
        return Check(candidate, writer.Store.Read(), xml);
    }

    /// <summary>
    /// Adds the folder as an export root: <see cref="Check"/> on the file as it is now, outside the lock, then
    /// <see cref="Commit"/>. <paramref name="prompt"/> is <c>form</c> for the in-chat form.
    /// </summary>
    public void Save(ExportFolderCandidate candidate, string notebooksXml, string? prompt)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Check(candidate, writer.Store.Read(), notebooksXml);
        Commit(candidate, notebooksXml, prompt);
    }

    /// <summary>
    /// Adds the folder as an export root, after the settings-dependent checks again inside the settings lock
    /// (<see cref="ExportFolders.RecheckInLock"/>) on <paramref name="notebooksXml"/>, read before it. The caller ran
    /// <see cref="Check"/> first, outside the lock, so the notebook scan never holds it.
    /// </summary>
    public void Commit(ExportFolderCandidate candidate, string notebooksXml, string? prompt)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        writer.AddExportRoot(candidate.Folder, clock.GetUtcNow(), prompt, snapshot => ExportFolders.RecheckInLock(candidate, snapshot, notebooksXml, oneDrive(), environment()));
    }

    /// <summary>Reads the open notebooks, then <see cref="Save"/>.</summary>
    public async Task ApproveAsync(ExportFolderCandidate candidate, string? prompt, CancellationToken ct)
    {
        var xml = await OpenNotebooksAsync(ct).ConfigureAwait(false);
        Save(candidate, xml, prompt);
    }
}

/// <summary>
/// #337: an export whose target is outside every export root throws this from AD-7 step 1, after every other step-1 check
/// passed. <see cref="Writes.WritePipeline"/> then raises the export-folder question (<see cref="ExportFolderDialog"/>) once,
/// with the deadline paused, and runs step 1 again on a fresh <c>settings.json</c> (Fable F7). Uncaught (no way to ask, or no
/// approval service), it is today's <see cref="ErrorCode.ExportPathNotAllowed"/>, not retryable.
/// </summary>
public sealed class ExportFolderUnapproved : OneNoteException
{
    public ExportFolderUnapproved(ExportFolderCandidate candidate, ExportFolderApproval approval)
        : base(
            ErrorCode.ExportPathNotAllowed,
            $"The path {candidate?.Raw} isn't allowed: it isn't inside an export root, so nothing was exported.",
            userAction: ExportTarget.NotAllowedUserAction,
            retryable: false)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(approval);
        Candidate = candidate;
        Approval = approval;
    }

    public ExportFolderCandidate Candidate { get; }

    public ExportFolderApproval Approval { get; }

    /// <summary>What to do when the user declined or dismissed the question.</summary>
    public const string DeclinedUserAction =
        "The user didn't allow exports to that folder. Ask the user where to save the export, and retry only if they want that folder; "
        + "a retry asks them again. A file name alone lands in the first export folder.";

    /// <summary>The refusal after the question: retryable, since the user may still agree.</summary>
    internal OneNoteException Because(string why, string? userAction = null) => new(
        ErrorCode.ExportPathNotAllowed,
        $"The path {Candidate.Raw} isn't inside an export root, and {why}, so nothing was exported.",
        userAction: userAction ?? DeclinedUserAction,
        retryable: true);

    /// <summary>The refusal while the in-chat form's request <paramref name="requestId"/> waits (AD-6 Form route): retryable, with its ID.</summary>
    internal OneNoteException Pending(string requestId, bool formNotShown) => new(
        ErrorCode.ExportPathNotAllowed,
        $"The path {Candidate.Raw} isn't inside an export root: permission request {requestId} is waiting for the user's answer, so nothing was exported.",
        userAction: WriteGrantDialog.FormUserActionWith(requestId, formNotShown, "If no permission form appeared in the chat, export under an existing export folder, or ask the user to add the folder to exportRoots in settings.json themselves."),
        retryable: true,
        permissionRequestId: requestId);
}

/// <summary>
/// #337: the export-folder question (AD-6, AD-11), raised by the write pipeline for an <see cref="ExportFolderUnapproved"/>.
/// The folder is checked first (<see cref="ExportFolders.Check"/>; a folder never offered is refused without a question); then
/// the user is asked through <see cref="IGrantPrompt.AskExportFolderAsync"/>, one click. Allow adds the folder through
/// <see cref="ExportFolderApproval"/>, which checks it again inside the settings lock; a decline, a cancel or a Deny in the form
/// is <see cref="ErrorCode.ExportPathNotAllowed"/>, retryable; a client that can't ask gets today's refusal; on an asker
/// connection the refusal carries the form's <c>permissionRequestId</c>. The caller holds no STA call, no write lock and no
/// settings mutex while the user decides, and passes the client's token.
/// </summary>
public static class ExportFolderDialog
{
    public static async Task AskAsync(IGrantPrompt prompt, ExportFolderUnapproved unapproved, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(unapproved);
        var candidate = unapproved.Candidate;

        // A client that can't ask gets today's refusal, without a read of OneNote that could only fail it another way.
        if (!prompt.CanAskExportFolder)
        {
            throw unapproved;
        }

        var verdict = await unapproved.Approval.CheckAsync(candidate, ct).ConfigureAwait(false);

        GrantPromptResult answer;
        try
        {
            answer = await prompt.AskExportFolderAsync(
                new ExportFolderQuestion(candidate.Folder, candidate.PlainFolder, verdict.KnownName, verdict.Synced, verdict.Removable),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            answer = new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        switch (answer.Status)
        {
            case GrantPromptStatus.Accepted:
                await unapproved.Approval.ApproveAsync(candidate, prompt: null, ct).ConfigureAwait(false);
                return;
            case GrantPromptStatus.Pending:
                throw unapproved.Pending(answer.PermissionRequestId!, answer.FormNotShown);
            case GrantPromptStatus.Declined when answer.InForm:
                throw unapproved.Because("the user denied that folder in the permission form", "The user denied this in the permission form. Don't retry unless the user asks you to; a retry asks them again.");
            case GrantPromptStatus.Unsupported:
                throw unapproved;
            case GrantPromptStatus.Declined:
                throw unapproved.Because("the user declined to add its folder to the export folders");
            default:
                throw unapproved.Because("the question was cancelled");
        }
    }
}
