namespace OneNoteMcp.Core.Access;

/// <summary>
/// The <see cref="IGrantPrompt"/> of an asker connection (AD-6 Form route): instead of a dialog, it gets or makes the
/// pending permission request for the write or read grant, and the dialogs turn that into a refusal carrying its
/// <c>permissionRequestId</c>. Deletes, file paths and folders aren't on the form yet (entry 13), so those ask nothing and
/// fall back to today's CLI outcome. <paramref name="tool"/> is the calling tool's name, recorded for the form's words.
/// </summary>
public sealed class FormGrantPrompt(PermissionRequests requests, string tool) : IGrantPrompt
{
    public Task<GrantPromptResult> AskAsync(GrantQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskRead(question, tool));

    public Task<GrantPromptResult> AskWriteAsync(WriteGrantQuestion question, CancellationToken ct) =>
        Task.FromResult(requests.AskWrite(question, tool));
}
