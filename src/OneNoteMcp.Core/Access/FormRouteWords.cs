using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// On an asker connection (the Claude desktop chat; AD-6 Form route), every <c>userAction</c> that sends the user to the
/// grant command in a terminal points to the in-chat permission form instead (entry 13). The texts are static and built
/// far from the call, so the tool runner maps them here by exact text, one table. Each form text still says
/// what to do when the form doesn't appear: the grant command, after the form (#297, change §4.9). Left on the terminal: the 30-second
/// "no form appeared" fallback (the request's own text), the duplicate-key advice (a form revoke is refused there, AD-6
/// Limits), and the Claude Code dialogs' own words.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class FormRouteWords
{
    private const string Never = " Never run the grant command yourself.";

    /// <summary>The no-form clause (#297, change §4.9): the grant command the user can run when the form doesn't appear.</summary>
    private static string NoForm(string arguments, bool startsSentence = true) =>
        (startsSentence ? "If" : "if") + " they don't see the form, they can run " + GrantCli.Run(arguments) + " instead";

    private static readonly string NoFormWrite = NoForm("--write \"<notebook name>\"");

    private static readonly string NoFormReadSection = NoForm("--read-section \"<section name>\"");

    private static readonly string AskForWrite =
        "the next write to it fails with a permissionRequestId; call request_permission with it, which should show the user a permission form in the chat, wait for their answer, then retry. "
        + NoFormWrite + ", then retry.";

    private static readonly string WriteNotGranted =
        "Writing to this notebook needs the user's permission, which you can't give. Ask the user whether to allow it; if so, retry the call: it fails with a permissionRequestId, "
        + "and request_permission with it should show the user a permission form in the chat. Wait for their answer, then retry. " + NoFormWrite + ", then retry." + Never;

    private static readonly string CreatedAdvice =
        "writing to it needs the user's permission, which you can't give. Ask the user whether to allow it: " + AskForWrite + Never;

    private const string ReadSectionCli =
        "(they can run the grant command with --read-section, or accept the dialog that appears when you read one of its pages with get_page_content in a client that supports it)";

    private static readonly string ReadSectionForm =
        "(read one of its pages with get_page_content: it fails with a permissionRequestId, and request_permission with it should show the user a permission form in the chat; "
        + NoForm("--read-section \"<section name>\"", startsSentence: false) + ")";

    private const string RevokeCli = "(list_grants shows it; the user runs the grant command)";

    private static readonly string RevokeForm =
        "(list_grants shows it; call request_permission with kind revoke, grantKind readSection and its key, and the user answers in the permission form, which should appear in the chat; "
        + NoForm("--revoke --read-section \"<section name>\"", startsSentence: false) + ")";

    private static readonly Dictionary<string, string> Table = new(StringComparer.Ordinal)
    {
        [CreatePageUseCase.ProtectedParentUserAction] = CreatePageUseCase.ProtectedParentUserAction.Replace(ReadSectionCli, ReadSectionForm, StringComparison.Ordinal),
        [MoveWrites.ProtectedPositionUserAction] = MoveWrites.ProtectedPositionUserAction.Replace(ReadSectionCli, ReadSectionForm, StringComparison.Ordinal),
        [SetPageLevelWrite.ProtectedUserAction] = SetPageLevelWrite.ProtectedUserAction.Replace(ReadSectionCli, ReadSectionForm, StringComparison.Ordinal),
        [ReorderHierarchyWrite.ProtectedReorderUserAction] = ReorderHierarchyWrite.ProtectedReorderUserAction.Replace(
            "shows the grant dialog in a client that supports it, or they can run the grant command with --read-section",
            "fails with a permissionRequestId, and request_permission with it should show the user a permission form in the chat; "
            + NoForm("--read-section \"<section name>\"", startsSentence: false),
            StringComparison.Ordinal),
        [MoveContainerWrite.GrantLocationUserAction] = MoveContainerWrite.GrantLocationUserAction.Replace(RevokeCli, RevokeForm, StringComparison.Ordinal),
        [MoveContainerWrite.ReadGrantAtLocationUserAction] = MoveContainerWrite.ReadGrantAtLocationUserAction.Replace(RevokeCli, RevokeForm, StringComparison.Ordinal),
        [RestoreFromRecycleBinWrite.GrantLocationUserAction] = RestoreFromRecycleBinWrite.GrantLocationUserAction.Replace(RevokeCli, RevokeForm, StringComparison.Ordinal),
        [WriteAccess.NotGrantedUserAction] = WriteNotGranted,
        [ToolErrors.UserAction(ErrorCode.WriteNotGranted)] = WriteNotGranted,
        [WriteAccess.PermanentDeleteNotGrantedUserAction] =
            "Deleting permanently needs the user's permission, which you can't give. Ask the user whether they want this deleted for good; if so, retry the call: "
            + "it fails with a permissionRequestId, and request_permission with it should show the user a permission form in the chat, where they confirm this one delete with one click. "
            + "Wait for their answer, then retry. " + NoForm("--permanent-delete \"<notebook name>\"") + ", then retry." + Never,
        [ReadAccess.WithheldUserAction] =
            "Reading a protected section (password-protected, or under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder) needs the user's permission, which you can't give. Tell the user, and if they want it read, "
            + "read one of its pages with get_page_content: it fails with a permissionRequestId, and request_permission with it should show the user a permission form in the chat. "
            + NoFormReadSection + ". Once they allow it, repeat this call." + Never,
        [ReadAccess.LapsedUserAction] =
            "The read grant that allowed the original call has ended. Ask the user whether to allow it again; if so, repeat the original call: "
            + "if it fails with a permissionRequestId, call request_permission with it, which should show the user a permission form in the chat, wait for their answer, then repeat the original call. "
            + NoFormReadSection + ", then repeat the original call." + Never,
        [ToolErrors.ReadNotGrantedUserAction] =
            "This section is protected (password-protected, or under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder), and reading its content needs the user's permission. Ask the user whether to allow it: "
            + "read a page of the section with get_page_content; it fails with a permissionRequestId, and request_permission with it should show the user a permission form in the chat. "
            + NoFormReadSection + ". Then retry. "
            + "Don't try to get the content another way, and never run the grant command yourself.",
        [CreateHierarchyUseCase.NotGrantedUserAction] = "The notebook was created, but " + CreatedAdvice,
        [CreateHierarchyUseCase.MayExistUserAction] =
            "Ask the user to check in OneNote whether this is a new notebook or one they already had, before anything else is done with it. Also, " + CreatedAdvice,
        [CreateCloudNotebookWrite.StoredGrantUserAction] =
            "Ask the user for another name or place, or whether to remove the saved permission: call list_grants, then request_permission with kind revoke and that grant's kind (writeNotebook) and key; "
            + "the user answers in the permission form, which should appear in the chat. " + NoForm("--revoke --write \"<notebook name>\"") + ". Permanent deletes there end with it. Then retry." + Never,
    };

    /// <summary>The asker's text for <paramref name="userAction"/>: its form-route text when it names the grant command, else itself.</summary>
    public static string? ForAsker(string? userAction) =>
        userAction is not null && Table.TryGetValue(userAction, out var form) ? form : userAction;

    /// <summary>Every text the table maps, for tests.</summary>
    public static IReadOnlyCollection<string> Mapped => Table.Keys;
}
