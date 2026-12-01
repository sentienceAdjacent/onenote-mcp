namespace OneNoteMcp.Core.Access;

/// <summary>
/// One OneDrive folder <c>create_notebook</c>'s dialog offers: its URL, which stays in the server, and the label the user
/// sees, which holds no account ID.
/// </summary>
internal sealed record OneDriveNotebookFolder(string Url, string Label);

/// <summary>
/// Backlog 26 (Phill, 2026-11-30): the OneDrive folders a new notebook can go in are the parents of the open notebooks in
/// the signed-in personal account, each once (<see cref="GrantKeys"/>' comparison), in the order OneNote lists them.
/// </summary>
internal static class OneDriveNotebookFolders
{
    public const string LabelSeparator = " > ";

    /// <param name="open">The open notebooks.</param>
    /// <param name="accountId">The personal account's <c>cid</c>, or null when there is none.</param>
    public static IReadOnlyList<OneDriveNotebookFolder> Find(IEnumerable<OpenNotebook> open, string? accountId)
    {
        ArgumentNullException.ThrowIfNull(open);
        var found = new List<OneDriveNotebookFolder>();
        var seen = new HashSet<string>(GrantKeys.Comparer);
        foreach (var notebook in open)
        {
            if (CloudNotebookCreate.ParentOf(notebook.Path, accountId) is { } parent && seen.Add(GrantKeys.NotebookKey(parent.Url)))
            {
                found.Add(new OneDriveNotebookFolder(parent.Url, Label(parent.Folders)));
            }
        }

        return found;
    }

    /// <summary>"OneDrive > Documents". A folder's name is the user's or a sharer's, so each is cleaned for the dialog.</summary>
    private static string Label(IReadOnlyList<string> folders) =>
        DialogText.Shown(
            string.Join(LabelSeparator, folders.Select(f => DialogText.Shown(f, out _)).Prepend("OneDrive")),
            out _,
            DialogText.MaxPathLength);
}
