using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// The write-grant dialog (AD-6), raised by AD-7 step 1 through <see cref="Writes.WritePipeline"/> when a write's
/// notebook has a path but no write grant (<see cref="WriteGrantMissing"/>). It asks the user through
/// <see cref="IGrantPrompt.AskWriteAsync"/>, one click with Allow and Deny: nothing is typed (Phill, Inbox, 2026-12-06,
/// superseding the typed name of 2.6 plan Q2). Allow stores <c>{write: true, grantedVia: elicitation}</c> for the
/// notebook's key through <see cref="SettingsWriter.SaveWriteGrant"/>, which keeps an existing <c>permanentDelete</c>.
/// Anything else makes no grant and is <see cref="ErrorCode.WriteNotGranted"/>, retryable, with
/// <see cref="WriteAccess.NotGrantedUserAction"/>; the message says why and carries the notebook's ID only (AD-9). On an
/// asker connection (AD-6 Form route) the prompt answers with a pending request instead: the refusal carries its
/// <c>permissionRequestId</c> and a <c>userAction</c> to show the form, wait and retry. A save that fails keeps its own
/// error (<see cref="ErrorCode.SettingsInvalid"/> or <see cref="ErrorCode.ComBusy"/>); there is no <c>once</c> fallback for
/// writes. The caller holds no STA call, no write lock and no settings mutex while the user decides (AD-6, AD-10, AD-18),
/// and passes the client's token, never the deadline's.
/// </summary>
public sealed class WriteGrantDialog
{
    private readonly SettingsWriter writer;
    private readonly TimeProvider clock;

    /// <param name="gateway">Kept for the registration's shape; the one-click dialog reads nothing after the answer.</param>
    /// <param name="writer">Stores the grant.</param>
    /// <param name="clock">Gives <c>grantedAt</c>.</param>
    public WriteGrantDialog(IOneNoteGateway gateway, SettingsWriter writer, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(writer);
        this.writer = writer;
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// The refusal of a write whose grant is waiting on the in-chat form (AD-6 Form route): retryable, with the request's ID
    /// and what to do. When the form was asked for and hasn't fetched the request within 30 seconds, the CLI route is added.
    /// </summary>
    internal static OneNoteException Pending(string notebookId, string requestId, bool formNotShown) => new(
        ErrorCode.WriteNotGranted,
        $"Notebook {notebookId} has no write grant from the user yet: permission request {requestId} is waiting for the user's answer.",
        userAction: FormUserAction(requestId, formNotShown, GrantCli.Run("--write \"<notebook name>\"")),
        retryable: true,
        permissionRequestId: requestId);

    /// <summary>The <c>userAction</c> of a refusal waiting on the form, for <see cref="Pending"/> and the read grant's.</summary>
    internal static string FormUserAction(string requestId, bool formNotShown, string cli) =>
        FormUserActionWith(requestId, formNotShown, "If no permission form appeared in the chat, ask the user to run " + cli + " in a terminal instead, then retry.");

    /// <summary>
    /// <see cref="FormUserAction"/> with <paramref name="noForm"/>, the whole sentence of what to do when the form was asked for
    /// and hasn't fetched the request within 30 seconds (for a kind with no grant command: file paths, a new notebook).
    /// </summary>
    internal static string FormUserActionWith(string requestId, bool formNotShown, string noForm) =>
        $"Call request_permission with permissionRequestId \"{requestId}\": it should show the user a permission form in the chat. "
        + "Wait for the user's answer, then retry this same call. Never run the grant command yourself."
        + (formNotShown
            ? " " + noForm + " The request stays open for 10 minutes, so a late form still works."
            : " If the user doesn't see the form, wait about 30 seconds, then retry this same call: once the form hasn't appeared for 30 seconds, its userAction says what they can do instead.");

    /// <summary>
    /// Asks for the grant <paramref name="missing"/> lacks and stores it, or throws. Returns only when the grant was
    /// stored; the caller then runs step 1 once more, with no second dialog. A cancel of <paramref name="ct"/> (the
    /// client's) stays an <see cref="OperationCanceledException"/>; any other cancellation of the dialog is a cancel.
    /// </summary>
    internal async Task AskAsync(IGrantPrompt prompt, WriteGrantMissing missing, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(missing);

        GrantPromptResult answer;
        try
        {
            // The name is model-writable (5.6 follow-up): the dialog shows it cleaned.
            var question = new WriteGrantQuestion(
                missing.NotebookId,
                DialogText.Shown(missing.DisplayName, out _),
                DialogText.Shown(missing.Path, out _, DialogText.MaxPathLength),
                missing.Key);
            answer = await prompt.AskWriteAsync(question, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            answer = new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        switch (answer.Status)
        {
            case GrantPromptStatus.Unsupported:
                throw WriteAccess.NotGranted(missing.NotebookId, "this client can't show the grant dialog.");
            case GrantPromptStatus.Pending:
                throw Pending(missing.NotebookId, answer.PermissionRequestId!, answer.FormNotShown);
            case GrantPromptStatus.Declined when answer.InForm:
                throw new OneNoteException(
                    ErrorCode.WriteNotGranted,
                    $"Notebook {missing.NotebookId} has no write grant from the user: the user denied it in the permission form.",
                    userAction: "The user denied this in the permission form. Don't retry unless the user asks you to; a retry asks them again.",
                    retryable: true);
            case GrantPromptStatus.Declined:
                throw WriteAccess.NotGranted(missing.NotebookId, "the user declined the grant dialog.");
            case GrantPromptStatus.Cancelled:
                throw WriteAccess.NotGranted(missing.NotebookId, "the grant dialog was cancelled.");
        }

        // Allow: the grant is keyed by the notebook's live path, read in step 1 (AD-6), never by anything shown.
        writer.SaveWriteGrant(new NotebookGrant(
            missing.Key,
            missing.DisplayName,
            missing.NotebookId,
            Write: true,
            PermanentDelete: false,
            clock.GetUtcNow(),
            GrantedVia.Elicitation));
    }
}
