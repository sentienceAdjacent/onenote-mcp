using System.Globalization;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// The words of the write and read permission questions (AD-6, AD-21), shared by the Claude Code dialog and the in-chat
/// form, so both show the same text. Each first sentence holds only what the server worked out; every model-writable name
/// follows (5.6 follow-up). Names arrive already cleaned (<see cref="DialogText.Shown"/>). One click: nothing is typed
/// (Phill, Inbox, 2026-12-06).
/// </summary>
public static class PermissionWords
{
    /// <summary>The hour counts a read grant offers (Phill, 2026-11-07); other counts go through the CLI.</summary>
    public static IReadOnlyList<(int Hours, string Title)> HourChoices { get; } = [(1, "1 hour"), (8, "8 hours"), (24, "24 hours"), (168, "7 days")];

    /// <summary>The value of an <c>hours</c> choice: <c>hours:</c> and the count.</summary>
    public static string HoursValue(int hours) => string.Create(CultureInfo.InvariantCulture, $"{ReadGrantLifetimes.Hours}:{hours}");

    /// <summary>The title of the <c>once</c> choice, which names its window (AD-21).</summary>
    public static string OnceTitle(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"This section, for {minutes} minute{(minutes == 1 ? string.Empty : "s")}");

    public const string UntilRevokedTitle = "Until I revoke it";

    /// <summary>Every lifetime a read grant offers, as (value, title), narrowest first; <c>once</c> is the default.</summary>
    public static IReadOnlyList<(string Value, string Title)> LifetimeChoices(int onceMinutes) =>
    [
        (ReadGrantLifetimes.Once, OnceTitle(onceMinutes)),
        .. HourChoices.Select(c => (HoursValue(c.Hours), c.Title)),
        (ReadGrantLifetimes.UntilRevoked, UntilRevokedTitle),
    ];

    /// <summary>
    /// A chosen lifetime value read back: one of <see cref="LifetimeChoices"/>, else null. Never widened: a caller that gets
    /// null grants the narrowest lifetime or nothing.
    /// </summary>
    public static (ReadGrantLifetime Lifetime, int? Hours)? ParseLifetime(string? value)
    {
        if (value == ReadGrantLifetimes.Once)
        {
            return (ReadGrantLifetime.Once, null);
        }

        if (value == ReadGrantLifetimes.UntilRevoked)
        {
            return (ReadGrantLifetime.UntilRevoked, null);
        }

        foreach (var (hours, _) in HourChoices)
        {
            if (value == HoursValue(hours))
            {
                return (ReadGrantLifetime.Hours, hours);
            }
        }

        return null;
    }

    /// <summary>
    /// How a lasting write grant ends, for the write and folder questions: in a dialog, the grant command (a placeholder,
    /// never the name: a name holding $(...) would run in PowerShell inside double quotes); in the form, the form's own
    /// revoke (AD-6 Removing a permission).
    /// </summary>
    private static string UntilRevoked(bool form) => form
        ? "until you remove it: ask Claude to remove the permission, and this permission form asks you"
        : "until you revoke it with " + GrantCli.Run("--revoke --write \"<notebook name>\"");

    /// <summary>
    /// The write question (AD-6). <paramref name="no"/> names the refusing button: <c>Decline</c> in a dialog, <c>Deny</c> in
    /// the form; <paramref name="form"/> says how the grant is removed there.
    /// </summary>
    public static string Write(WriteGrantQuestion question, string no = "Decline", bool form = false)
    {
        ArgumentNullException.ThrowIfNull(question);
        var where = string.IsNullOrEmpty(question.NotebookPath) ? string.Empty : $" stored at {question.NotebookPath}";
        return $"Claude wants to write to a OneNote notebook{where}: to create and change pages in it. "
            + $"Its name is \"{question.NotebookName}\". "
            + $"If you allow it, the permission lasts {UntilRevoked(form)}. "
            + $"{no} to keep Claude from writing to it. Only you can grant this: the model can't.";
    }

    /// <summary>
    /// The permanent-delete confirmation (AD-6; 5.6 plan Q1 c). Its first sentence holds only what the server worked out
    /// (the kind, a section's page count, a same-named page's last-modified date, the notebook's path); the model-writable
    /// names (the object's, a page's section's, the notebook's) follow (fresh review, 2026-11-14). It says the delete skips
    /// the recycle bin, that the journal keeps a copy for 30 days, and that this covers this one delete only. One click:
    /// nothing is typed (changed 2026-12-06, Phill, story #255 live check). <paramref name="yes"/> and
    /// <paramref name="no"/> name the buttons (<c>Accept</c> and <c>Decline</c> in a dialog, <c>Delete for good</c> and
    /// <c>Cancel</c> in the form). The CLI command it suggests for a lasting grant holds a placeholder: only the CLI stores a
    /// permanent-delete grant (AD-6).
    /// </summary>
    public static string PermanentDelete(PermanentDeleteQuestion question, string yes = "Accept", string no = "Decline")
    {
        ArgumentNullException.ThrowIfNull(question);
        var facts = new List<string>();
        if (question.PageCount is { } count)
        {
            facts.Add(string.Create(CultureInfo.InvariantCulture, $" with {count} page{(count == 1 ? string.Empty : "s")}"));
        }

        if (question.LastModified is { } modified)
        {
            facts.Add($", last modified {modified},");
        }

        var where = question.NotebookPath.Length > 0
            ? $" from the OneNote notebook stored at {question.NotebookPath}"
            : " from a OneNote notebook";
        var what = question.Kind == "page" ? "title" : "name";
        var named = question.ObjectName.Length > 0 ? $"Its {what} is \"{question.ObjectName}\"" : $"It has no {what}";
        var section = question.SectionName is { } sectionName ? $", it is in the section \"{sectionName}\"" : string.Empty;
        return $"Claude wants to permanently delete a {question.Kind}{string.Concat(facts)}{where}. "
            + $"{named}{section}, and the notebook's name is \"{question.NotebookName}\". "
            + "It won't go to OneNote's recycle bin; the server keeps a copy in its recovery journal for 30 days. "
            + $"{yes} to delete it for good, this once. "
            + $"{no} to keep it. This covers this delete only; to allow permanent deletes in this notebook without asking, run "
            + GrantCli.Run("--permanent-delete \"<notebook name>\"") + " yourself, with the notebook's name in place of <notebook name>. "
            + "Only you can allow this: the model can't.";
    }

    /// <summary>
    /// The file-path question (AD-7 user-gated file paths; backlog 47 links): each canonical path and each new link target
    /// on its own line. <paramref name="yes"/> and <paramref name="no"/> name the buttons (<c>Accept</c> and <c>Decline</c>
    /// in a dialog, <c>Allow</c> and <c>Deny</c> in the form).
    /// </summary>
    public static string Files(FilePathQuestion question, string yes = "Accept", string no = "Decline")
    {
        ArgumentNullException.ThrowIfNull(question);
        var list = string.Join("\n", question.Paths.Select(p => "  " + p));
        var links = question.Links ?? [];
        if (links.Count == 0)
        {
            return $"Claude wants to change a OneNote page by reading {(question.Paths.Count == 1 ? "this file" : "these files")} from this PC into it:\n{list}\n"
                + $"OneNote copies each file's content into the notebook. {yes} only if you want that. "
                + $"{no} to keep the files out; nothing is written. This covers this one change only. Only you can allow this: the model can't.";
        }

        // Backlog 47 (Phill, 2026-12-02, Q2 and Q3): a new link to a file or a network share.
        var linkList = string.Join("\n", links.Select(p => "  " + p));
        var one = links.Count == 1;
        return (question.Paths.Count == 0
                ? string.Empty
                : $"Claude wants to change a OneNote page by reading {(question.Paths.Count == 1 ? "this file" : "these files")} from this PC into it:\n{list}\n"
                    + "OneNote copies each file's content into the notebook.\n")
            + $"Claude wants to {(question.Paths.Count == 0 ? "change a OneNote page by adding" : "also add")} {(one ? "a link" : "links")} to {(one ? "this file or network location" : "these files or network locations")}:\n{linkList}\n"
            + "Clicking a link opens its target; for a network location (\\\\server\\… or a network drive) Windows contacts that server and can send your sign-in to it. "
            + $"{yes} only if you want that. {no} to keep it all out; nothing is written. This covers this one change only. Only you can allow this: the model can't.";
    }

    /// <summary>
    /// The new-notebook location question (story 5.3; backlog 26). It says what will happen first and names the notebook
    /// last (5.6 follow-up). <paramref name="no"/> names the refusing button (<c>Decline</c> in a dialog, <c>Cancel</c> in the
    /// form); <paramref name="form"/> says how the automatic grant is removed there. <paramref name="name"/> is already
    /// cleaned (<see cref="DialogText.Shown"/>).
    /// </summary>
    public static string Folder(string name, bool offerOneDrive, string no = "Decline", bool form = false) =>
        "Claude wants to create a new OneNote notebook. Choose where it goes: "
        + (offerOneDrive ? "in one of the OneDrive folders listed, or in a folder on this PC, where " : string.Empty)
        + "it is created in a new folder of its own inside the folder you enter, which must not be inside another notebook; if that folder doesn't exist yet, you are asked before it is created. "
        + (offerOneDrive ? "If it is on this PC, " : string.Empty)
        + $"Claude will be able to write to this notebook {UntilRevoked(form)}. "
        + (offerOneDrive ? "If it is in OneDrive, it gets no automatic write access. " : string.Empty)
        + $"{no} to create nothing. Only you choose the location: the model can't. "
        + $"The new notebook's name, which its folder also takes, is \"{name}\".";

    /// <summary>
    /// The question whether to create a chosen folder that doesn't exist yet (Phill, 2026-12-06, story #255): the full path
    /// that would be created, with any missing folders above it, and the notebook's folder inside it, then the model-chosen
    /// name. <paramref name="yes"/> and <paramref name="no"/> name the buttons (<c>Accept</c> and <c>Decline</c> in a dialog,
    /// <c>Create folder and notebook</c> and <c>Cancel</c> in the form).
    /// </summary>
    public static string MissingFolder(MissingFolderQuestion question, string yes = "Accept", string no = "Decline")
    {
        ArgumentNullException.ThrowIfNull(question);
        return $"The folder {question.Folder} doesn't exist yet. "
            + $"{yes} creates it, with any missing folders above it, and then the new notebook in {question.NotebookFolder}. "
            + $"{no} to create nothing. Only you can allow this: the model can't. "
            + $"The new notebook's name is \"{question.NotebookName}\".";
    }

    /// <summary>The export-folder question's title (#337): the known folder's name only when it is exactly that folder.</summary>
    public static string ExportFolderTitle(ExportFolderQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return question.KnownName is { } known ? $"Allow exports to your {known} folder?" : "Allow exports to this folder?";
    }

    /// <summary>
    /// The export-folder question (#337; AD-6, AD-11): the full path the server worked out, what Allow does and for how long,
    /// and a line when the folder syncs to OneDrive or is on a removable drive. <paramref name="yes"/> and <paramref name="no"/>
    /// name the buttons (<c>Accept</c> and <c>Decline</c> in a dialog, <c>Allow</c> and <c>Deny</c> in the form);
    /// <paramref name="form"/> says how it is removed there. No model-writable name: the path comes from the file system.
    /// </summary>
    public static string ExportFolder(ExportFolderQuestion question, string yes = "Accept", string no = "Decline", bool form = false)
    {
        ArgumentNullException.ThrowIfNull(question);
        var where = question.KnownName is { } known ? $"your {known} folder" : "this folder";
        var until = form
            ? "until you remove it: ask Claude to remove the export folder, and this permission form asks you"
            : "until you remove it from exportRoots in settings.json";
        return $"Claude wants to save an export in {where}:\n  {question.Folder}\n"
            + $"If you allow it, the folder is added to your export folders, and Claude can save exports in it and in the folders inside it {until}. "
            + (question.Synced ? "This folder is synced to OneDrive, so files saved here are uploaded. " : string.Empty)
            + (question.Removable ? "This folder is on a removable drive, so files saved here go wherever the drive goes. " : string.Empty)
            + $"{yes} to allow it. {no} to keep exports out of it. Only you can allow this: the model can't.";
    }

    /// <summary>
    /// The revoke question (AD-6 Removing a permission): what the grant allows and where, from what the server read, then
    /// its stored name (model-influenced, so last, cleaned). Allow removes it as <c>grant --revoke</c> would.
    /// </summary>
    public static (string Title, string Message) Revoke(string grantKind, string name, string location)
    {
        if (grantKind == "exportFolder")
        {
            // #337: a folder has no model-writable name; files exported there keep counting as protected copies (Fable F1).
            return ("Stop Claude saving exports in this folder?",
                $"Claude asks you to remove the folder {location} from your export folders, so exports can't go there any more. "
                + "Files already saved there stay, and OneNote copies there still count as protected. "
                + "Remove to take the permission away; Keep it to leave it as it is. Only you can change this: the model can't.");
        }

        var (title, what, also) = grantKind switch
        {
            "writeNotebook" => ("Stop Claude writing to this OneNote notebook?", $"the permission to write to the OneNote notebook stored at {location}", " Any permission to delete there for good without asking ends with it."),
            "permanentDeleteNotebook" => ("Stop Claude deleting for good in this OneNote notebook without asking?", $"the permission to delete permanently, without asking each time, in the OneNote notebook stored at {location}", " Writes to it stay allowed; each permanent delete asks you again."),
            _ => ("Stop Claude reading this protected OneNote section?", $"the permission to read the protected OneNote section stored at {location}", string.Empty),
        };
        return (title, $"Claude asks you to remove {what}.{also} Its name is \"{name}\". Remove to take the permission away; Keep it to leave it as it is. Only you can change this: the model can't.");
    }

    /// <summary>The read question (AD-21), with <see cref="Write"/>'s <paramref name="no"/>.</summary>
    public static string Read(GrantQuestion question, string no = "Decline")
    {
        ArgumentNullException.ThrowIfNull(question);
        var groups = question.SectionGroups.Count > 0
            ? $", it is in the section group {string.Join(" > ", question.SectionGroups.Select(g => $"\"{g}\""))}"
            : string.Empty;
        var notebook = string.IsNullOrEmpty(question.NotebookName) ? string.Empty : $", and the notebook's name is \"{question.NotebookName}\"";
        return "Claude wants to read a protected OneNote section (password-protected, or a copy under an export or backups folder). "
            + $"Its name is \"{question.SectionName}\"{groups}{notebook}. "
            + "To allow it, choose for how long. "
            + $"{no} to keep it private. Only you can grant this: the model can't.";
    }
}
