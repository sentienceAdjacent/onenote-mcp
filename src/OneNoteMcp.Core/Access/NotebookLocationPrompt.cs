namespace OneNoteMcp.Core.Access;

/// <summary>Where the user chose to put a new notebook (Phill, 2026-11-13, 5.3 plan Q3).</summary>
public enum NotebookLocation
{
    /// <summary>A folder on this PC.</summary>
    Local,

    /// <summary>One of the OneDrive folders the dialog offered (backlog 26), as a cloud notebook.</summary>
    OneDrive,
}

/// <summary>
/// The values of the dialog's location list: <see cref="Local"/>, and for each OneDrive folder its index in the list the
/// server made for that dialog (<see cref="OneDriveFolder"/>), never an address.
/// </summary>
public static class NotebookLocations
{
    public const string Local = "local";

    /// <summary>The value of the OneDrive folder at <paramref name="index"/>.</summary>
    public static string OneDriveFolder(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// What the notebook-location dialog shows the user (story 5.3): the new notebook's name, the folder to prefill (the
/// caller's proposal, else OneNote's default notebook folder when that is local; null for a blank field), and the labels of the
/// OneDrive folders to offer, if any (backlog 26; no address or account ID). The name, folder and labels go to the user's client only, never into a tool result or a log (AD-9, AD-13).
/// </summary>
public sealed record NotebookLocationQuestion(string NotebookName, string? Folder, IReadOnlyList<string> OneDriveFolders, string? ProposedFolder = null);

/// <summary>
/// How the location dialog ended. With <see cref="GrantPromptStatus.Accepted"/>, where the user chose and, for
/// <see cref="NotebookLocation.Local"/>, the folder the notebook goes in (its parent folder, as typed), or for
/// <see cref="NotebookLocation.OneDrive"/>, the index of the OneDrive folder in the question's list (null for an answer the
/// dialog didn't offer, which Core refuses).
/// </summary>
public sealed record NotebookLocationResult(
    GrantPromptStatus Status,
    NotebookLocation Location = NotebookLocation.Local,
    string? Folder = null,
    int? OneDriveFolder = null,
    string? PermissionRequestId = null,
    bool FormNotShown = false,
    bool InForm = false)
{
    public static NotebookLocationResult Unsupported { get; } = new(GrantPromptStatus.Unsupported);
}

/// <summary>
/// The port through which <c>create_notebook</c> asks the user where a new notebook goes (Phill, 2026-11-13, 5.3 plan Q3).
/// The user picks the location, which is what makes a new local notebook's no-dialog write grant (AD-6 <c>grantedVia:
/// created</c>) safe. The Server adapts MCP elicitation to it, so Core stays free of the SDK. The caller holds no STA call,
/// no write lock and no settings mutex while it waits, and the wait counts against no timeout. A client that can't show
/// the dialog gives <see cref="GrantPromptStatus.Unsupported"/>.
/// </summary>
public interface INotebookLocationPrompt
{
    Task<NotebookLocationResult> AskAsync(NotebookLocationQuestion question, CancellationToken ct);
}
