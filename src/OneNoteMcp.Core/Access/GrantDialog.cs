using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// The grant dialog of a target-scoped read (AD-21): asks the user through <see cref="IGrantPrompt"/>, one click with a
/// choice of lifetime (nothing typed; Phill, Inbox, 2026-12-06), then opens a <c>once</c> window or stores an
/// <c>hours</c> or <c>untilRevoked</c> grant. On an asker connection (AD-6 Form route) the prompt answers with a pending
/// request instead, and the refusal carries its <c>permissionRequestId</c>. The section's location is read before the
/// dialog, so no gateway call is in flight and no settings lock is held while the user decides. A grant that can't be
/// saved opens a <c>once</c> window instead, with <c>grantNotSaved</c>.
/// </summary>
internal sealed class GrantDialog(HierarchyWalk walk, OnceWindows windows, SettingsWriter? writer, TimeProvider clock)
{
    internal async Task<TargetAccess> AskAsync(ToolCallContext context, HierarchyNode section, string key, ReadGrantSettings readGrants, CancellationToken ct)
    {
        if (context.Prompt is not { } prompt)
        {
            throw ReadAccess.NotGranted(section, "This client can't show the grant dialog.");
        }

        // An empty path gives an empty key, which settings.json can't hold (AD-21): no grant, and no dialog.
        if (key.Length == 0)
        {
            throw ReadAccess.NotGranted(section, "OneNote reports no path for this section, so no grant can be made for it.");
        }

        // Read before the dialog: no gateway call is in flight and no lock is held while the user decides.
        var (notebook, groups) = await walk.LocationAsync(section.Id, ct).ConfigureAwait(false);

        // Every name is model-writable (5.6 follow-up): the dialog shows each cleaned.
        var question = new GrantQuestion(
            section.Id,
            DialogText.Shown(section.Name, out _),
            DialogText.Shown(notebook?.DisplayName, out _),
            [.. groups.Select(g => DialogText.Shown(g, out _))],
            readGrants.OnceMinutes,
            key,
            notebook?.Path ?? string.Empty);
        GrantPromptResult answer;
        try
        {
            answer = await prompt.AskAsync(question, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            answer = new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        switch (answer.Status)
        {
            case GrantPromptStatus.Unsupported:
                throw ReadAccess.NotGranted(section, "This client can't show the grant dialog.");
            case GrantPromptStatus.Pending:
                throw new OneNoteException(
                    ErrorCode.ReadNotGranted,
                    $"Section {section.Id} {Access.Protection.Phrase(section.EncryptedMarker)}, and reading it needs a read grant from the user: permission request {answer.PermissionRequestId} is waiting for the user's answer.",
                    userAction: WriteGrantDialog.FormUserAction(answer.PermissionRequestId!, answer.FormNotShown, GrantCli.Run("--read-section \"<section name>\"")),
                    retryable: true,
                    permissionRequestId: answer.PermissionRequestId);
            case GrantPromptStatus.Declined when answer.InForm:
                throw new OneNoteException(
                    ErrorCode.ReadNotGranted,
                    $"Section {section.Id} {Access.Protection.Phrase(section.EncryptedMarker)}, and the user denied reading it in the permission form.",
                    userAction: "The user denied this in the permission form. Don't retry unless the user asks you to; a retry asks them again. Don't try to get the content another way.",
                    retryable: true);
            case GrantPromptStatus.Declined:
                throw ReadAccess.NotGranted(section, "The user declined the grant dialog.");
            case GrantPromptStatus.Cancelled:
                throw ReadAccess.NotGranted(section, "The grant dialog was cancelled.");
        }

        // Allow. The grant is keyed by the section's path, never by anything shown (AD-21).

        var notebookPath = notebook?.Path ?? string.Empty;
        var lifetime = answer.Lifetime ?? ReadGrantLifetime.Once;
        if (lifetime == ReadGrantLifetime.Once)
        {
            return new TargetAccess(OpenWindow(key, section, notebookPath, readGrants), []);
        }

        var hours = answer.Hours ?? ReadGrantLifetimes.DefaultHours;
        if (lifetime == ReadGrantLifetime.Hours && hours is < ReadGrantLifetimes.MinHours or > ReadGrantLifetimes.MaxHours)
        {
            throw ReadAccess.NotGranted(section, $"The grant dialog's hours must be from {ReadGrantLifetimes.MinHours} to {ReadGrantLifetimes.MaxHours}, so nothing was granted.");
        }

        var now = clock.GetUtcNow();
        var grant = ProtectedSectionGrant.Create(
            key,
            section.Name,
            section.Id,
            notebookPath,
            now,
            GrantedVia.Elicitation,
            lifetime == ReadGrantLifetime.Hours ? now.AddHours(hours) : null);

        var notSaved = Save(grant, section.Id, readGrants);
        if (notSaved is not null)
        {
            // Works like once: a window in memory only (AD-21).
            return new TargetAccess(OpenWindow(key, section, notebookPath, readGrants), [notSaved]);
        }

        return new TargetAccess(ReadAccess.Allowing(grant, section.Id, wholeResult: true), []);
    }

    /// <summary>Opens (or reopens) <paramref name="key"/>'s window from now, the moment the user's answer arrived.</summary>
    private ResultGrant OpenWindow(string key, HierarchyNode section, string notebookPath, ReadGrantSettings readGrants)
    {
        var now = clock.GetUtcNow();
        windows.Open(ProtectedSectionGrant.Create(key, section.Name, section.Id, notebookPath, now, GrantedVia.Elicitation, now + readGrants.OnceWindow));
        return new ResultGrant(key, section.Id, ReadGrantLifetime.Once, null, WholeResult: true);
    }

    /// <summary>Stores the grant; returns the <c>grantNotSaved</c> warning when it can't, or null.</summary>
    private ToolWarning? Save(ProtectedSectionGrant grant, string sectionId, ReadGrantSettings readGrants)
    {
        string reason;
        if (writer is null)
        {
            reason = "this server has nowhere to store grants";
        }
        else
        {
            try
            {
                writer.SaveReadGrant(grant);
                return null;
            }
            catch (OneNoteException ex)
            {
                reason = ex.Message;
            }
        }

        return new ToolWarning(
            ToolWarnings.GrantNotSaved,
            $"The read grant for section {sectionId} couldn't be saved ({reason}), so it works like a one-time grant: it covers that section for {readGrants.OnceMinutes} minute(s), in this server only.",
            "Fix settings.json (or update OneNoteMcp if a newer version wrote it), then grant again with " + GrantCli.Run("--read-section \"<section name>\"") + ".");
    }
}
