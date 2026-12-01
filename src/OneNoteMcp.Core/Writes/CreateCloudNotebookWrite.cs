using System.Globalization;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// What a OneDrive create returned: the notebook's ID; its read-back path, only when that is the place asked for; and why it
/// may be an existing notebook rather than a new one, as a sentence (null when nothing says so).
/// </summary>
internal sealed record CloudNotebookCreated(string Id, string? Path = null, string? MayExist = null);

/// <summary>
/// The <c>Create</c> class's steps for one notebook in the user's personal OneDrive (backlog 26; AD-6, AD-7). It never saves
/// a write grant: nothing proves the notebook is new (<c>cftNotebook</c> opens what is already there, a reopened notebook
/// lists as empty for seconds, and offline <c>cftNone</c> reports "doesn't exist" for one that does). It holds no settings
/// writer, so no path through it can save one.
/// <list type="bullet">
/// <item>Under the lock, before COM: an open notebook at the target's key is <see cref="ErrorCode.FileExists"/>, a target
/// inside or around one <see cref="ErrorCode.InvalidArgument"/>, as is a target whose key already holds a stored write grant: a
/// grant belongs to the place, so the new notebook would have write access without the user being asked (Phill, 2026-12-01).</item>
/// <item>Step 7 makes two calls. The check (<c>cftNone</c>): only HRESULT <c>0x80042006</c> goes on; success is
/// <see cref="ErrorCode.FileExists"/> with what it opened left open; any other error ends the call with nothing created, and
/// an ambiguous one is <c>outcomeUnknown</c>, since the check may have opened something. Then the create
/// (<c>cftNotebook</c>), sent once. Either one, abandoned, keeps the write lock as any step-7 call does.</item>
/// <item>After it, the lock is held for <see cref="CloudSettle.Time"/> and the notebook's children are read, all inside the
/// pipeline's deadline; a settle the deadline or a cancel cuts short leaves the create standing, unread.</item>
/// </list>
/// </summary>
/// <param name="url">The target, built by the server and ending in <c>/</c>.</param>
/// <param name="settle">Waits the settle out; a test passes its own.</param>
/// <param name="caller">The client's own token, to tell its cancel from the pipeline's deadline.</param>
internal sealed class CreateCloudNotebookWrite(
    IOneNoteGateway gateway,
    Func<SettingsSnapshot> settings,
    string url,
    Func<TimeSpan, CancellationToken, Task> settle,
    CancellationToken caller) : WriteOperation<CloudNotebookCreated>
{
    /// <summary>What to do when the check found something at the target.</summary>
    internal const string ExistsUserAction =
        "Something is already at that place in OneDrive, and the check opened it in OneNote, where it was left open. If it was a plain folder, it may now be a notebook (OneNote adds a notebook file to it). Tell the user, who can close it in OneNote, and ask for another name or place.";

    /// <summary>What to do about a target an open notebook holds or is in.</summary>
    internal const string TakenUserAction =
        "Choose another name or place: a new notebook goes where nothing exists yet, outside every open notebook.";

    /// <summary>What to do about a target whose key already holds a write grant. The notebook is a placeholder (AD-9).</summary>
    internal static string StoredGrantUserAction { get; } =
        "Ask the user for another name or place, or whether to remove the saved permission. Only they can remove it, by running "
        + GrantCli.Run("--revoke --write \"<notebook name>\"")
        + ", with the name the permission was saved under (list_grants shows it); permanent deletes there end with it. Then retry. Never run the grant command yourself.";

    private const string NotSentNote = "It was only checking whether something is already there: the create wasn't sent, and if something is there, OneNote may have opened it.";

    private HashSet<string> openIds = new(StringComparer.Ordinal);
    private IReadOnlyList<string> openKeys = [];

    public override OperationClass Class => OperationClass.Create;

    public override string? FailureNote => "If a notebook was created, no write grant was saved for it.";

    private string Key => GrantKeys.NotebookKey(url);

    public override Task AuthorizeAsync(CancellationToken ct)
    {
        // No grant is needed or saved. An invalid or newer settings.json still disables every write (AD-10).
        settings().EnsureWritable();
        return Task.CompletedTask;
    }

    public override async Task ReadAsync(CancellationToken ct)
    {
        var open = OpenNotebooks.Find(await gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, ct).ConfigureAwait(false));
        openIds = new HashSet<string>(open.Select(n => n.Id), StringComparer.Ordinal);
        openKeys = [.. open.Select(n => n.Key).Where(k => k.Length > 0)];
    }

    public override void Validate()
    {
        var key = Key;
        if (openKeys.Contains(key, GrantKeys.Comparer))
        {
            throw new OneNoteException(ErrorCode.FileExists, "An open notebook is already at the new notebook's place in OneDrive, so nothing was created.", userAction: TakenUserAction, retryable: false);
        }

        if (openKeys.Any(k => IsInside(key, k) || IsInside(k, key)))
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "The new notebook's place in OneDrive is inside an open notebook, or holds one, so nothing was created.", userAction: TakenUserAction, retryable: false);
        }

        // Read fresh, under the lock. A permanent-delete grant counts only beside a write grant (AD-6), so this covers both.
        var snapshot = settings();
        snapshot.EnsureWritable();
        if (snapshot.Notebooks.TryGetValue(key, out var grant) && grant.Write)
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "A write grant is already saved for the new notebook's place in OneDrive, so a notebook there could be written to without asking the user. Nothing was created.", userAction: StoredGrantUserAction, retryable: false);
        }
    }

    public override async Task<CloudNotebookCreated> CallAsync(CancellationToken ct)
    {
        await CheckNothingThereAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            throw Stopped("OneNote found nothing there, and the create wasn't sent.", new OperationCanceledException(ct));
        }

        try
        {
            return new CloudNotebookCreated(await gateway.CreateCloudNotebookAsync(url, ct).ConfigureAwait(false));
        }
        catch (OneNoteException ex) when (WritePipeline.IsAmbiguous(ex))
        {
            // The pipeline still decides outcomeUnknown (AD-9).
            throw Rethrown(ex, WithNote(ex.Message), ex.OutcomeUnknown);
        }
    }

    public override async Task<CloudNotebookCreated> AfterCallAsync(CloudNotebookCreated result, CancellationToken ct)
    {
        await settle(CloudSettle.Time, ct).ConfigureAwait(false);
        var xml = await gateway.GetHierarchyAsync(result.Id, HierarchyScope.Children, ct).ConfigureAwait(false);
        var node = XmlReads.Readable(() => HierarchyNode.Root(xml), "GetHierarchy");
        var holdsAnything = XmlReads.Readable(() => HierarchyChildren.HoldsAnything(xml), "GetHierarchy");
        if (node.Kind != HierarchyKind.Notebook || node.Path.Length == 0 || !GrantKeys.Comparer.Equals(GrantKeys.NotebookKey(node.Path), Key))
        {
            // meta.path is only ever the place the user chose (AD-9), so a path elsewhere isn't reported.
            return result with { MayExist = "OneNote didn't report it at the place that was asked for." };
        }

        var read = result with { Path = node.Path };
        if (openIds.Contains(result.Id))
        {
            return read with { MayExist = AlreadyOpen };
        }

        return holdsAnything ? read with { MayExist = "It already holds something." } : read;
    }

    /// <summary>The settle or the read-back failed (the deadline or a cancel included): the create stands, unread.</summary>
    public override CloudNotebookCreated AfterCallFailed(CloudNotebookCreated result, Exception exception) => result with
    {
        Path = null,
        MayExist = openIds.Contains(result.Id)
            ? AlreadyOpen
            : string.Create(CultureInfo.InvariantCulture, $"It couldn't be read back ({MoveReadBack.Why(exception)})."),
    };

    private const string AlreadyOpen = "OneNote returned a notebook that was already open.";

    /// <summary>The check. Returns only when OneNote answered <c>0x80042006</c>, recognised by its HRESULT alone.</summary>
    private async Task CheckNothingThereAsync(CancellationToken ct)
    {
        string id;
        try
        {
            id = await gateway.CheckCloudNotebookAsync(url, ct).ConfigureAwait(false);
        }
        catch (OneNoteException ex) when (ex.ComHResult == OneNoteHResults.FileDoesNotExist)
        {
            return;
        }
        catch (OneNoteException ex) when (WritePipeline.IsAmbiguous(ex))
        {
            throw Rethrown(ex, $"{ex.Message} {NotSentNote}", outcomeUnknown: true);
        }
        catch (OneNoteException ex)
        {
            throw Rethrown(ex, $"{ex.Message} It was checking whether something is already there, so nothing was created.", outcomeUnknown: false);
        }
        catch (OperationCanceledException ex)
        {
            throw Stopped(NotSentNote, ex);
        }

        throw new OneNoteException(
            ErrorCode.FileExists,
            $"Something is already at the new notebook's place in OneDrive, so nothing was created. The check opened it in OneNote{(string.IsNullOrEmpty(id) ? string.Empty : $" as {id}")}, and it was left open. If it was a plain folder, it may have become a notebook.",
            userAction: ExistsUserAction,
            retryable: false);
    }

    /// <summary>The client's cancel or the pipeline's deadline, before the create was sent.</summary>
    private OneNoteException Stopped(string note, Exception inner) => caller.IsCancellationRequested
        ? new OneNoteException(ErrorCode.Cancelled, "The call was cancelled before the create. " + note, innerException: inner, outcomeUnknown: true)
        : new OneNoteException(ErrorCode.Timeout, "The call's deadline ran out before the create. " + note, innerException: inner, outcomeUnknown: true);

    private static OneNoteException Rethrown(OneNoteException ex, string message, bool outcomeUnknown) =>
        new(ex.Code, message, ex.ComHResult, ex, outcomeUnknown, ex.UserAction, ex.Retryable);

    private static bool IsInside(string key, string container) =>
        key.StartsWith(container + "/", StringComparison.OrdinalIgnoreCase);
}
