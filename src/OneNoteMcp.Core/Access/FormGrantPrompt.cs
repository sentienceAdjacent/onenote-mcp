namespace OneNoteMcp.Core.Access;

/// <summary>
/// The <see cref="IGrantPrompt"/> of an asker connection (AD-6 Form route): instead of a dialog, it gets or makes the
/// pending permission request (a write or read grant, a permanent-delete confirmation, new file paths, an export folder), and the dialogs
/// turn that into a refusal carrying its <c>permissionRequestId</c>; or it uses the user's one-call approval from the
/// form. <paramref name="tool"/> is the calling tool's name, recorded for the form's words and matched for a delete.
/// </summary>
public sealed class FormGrantPrompt(PermissionRequests requests, string tool) : IGrantPrompt
{
    public Task<GrantPromptResult> AskAsync(GrantQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskRead(question, tool));

    public Task<GrantPromptResult> AskWriteAsync(WriteGrantQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskWrite(question, tool));

    public Task<GrantPromptResult> AskFilePathsAsync(FilePathQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskFiles(question, tool));

    public Task<GrantPromptResult> AskPermanentDeleteAsync(PermanentDeleteQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskDelete(question, tool));

    public Task<GrantPromptResult> AskExportFolderAsync(ExportFolderQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskExportFolder(question, tool));

    public bool CanAskExportFolder => true;
}

/// <summary>
/// <c>create_notebook</c>'s <see cref="INotebookLocationPrompt"/> on an asker connection (AD-6 Form route, AD-7
/// <c>Create</c>): it gets or makes the folder request, or uses the place the user chose in the form.
/// </summary>
public sealed class FormNotebookLocationPrompt(PermissionRequests requests, string tool) : INotebookLocationPrompt
{
    public Task<NotebookLocationResult> AskAsync(NotebookLocationQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskFolder(question, tool));
}
