namespace OneNoteMcp.Core;

/// <summary>
/// Creating a notebook in the user's personal OneDrive, by URL (backlog 26; AD-7 <c>Create</c>): which URLs the server may
/// send, and the checks they pass. The URL is always one the server built, <c>https://d.docs.live.net/&lt;cid&gt;/…/&lt;name&gt;/</c>,
/// from a folder that holds an open notebook of the user's and that the user chose in <c>create_notebook</c>'s dialog; a URL
/// in its <c>folder</c> is <see cref="ErrorCode.NotSupported"/>. Problems are phrases that never quote a URL, a name or the
/// account ID (AD-9, AD-13).
/// </summary>
public static class CloudNotebookCreate
{
    /// <summary>How every personal OneDrive address starts; the account's <c>cid</c> follows.</summary>
    public const string PersonalPrefix = "https://d.docs.live.net/";

    /// <summary>The <c>userAction</c> for a URL given as the new notebook's folder.</summary>
    public const string UrlFolderUserAction =
        "Don't pass a web address as the folder. To create a notebook in the user's OneDrive, call create_notebook without folder: the dialog offers the user their OneDrive folders that hold an open notebook. Otherwise ask the user to create it in OneNote (File > New), or to choose a folder on this PC.";

    /// <summary>What to do about a name OneDrive can't take (<see cref="NameProblem"/>).</summary>
    public const string NameUserAction =
        "Use a name without # or % for a notebook in OneDrive, or ask the user to choose a folder on this PC.";

    /// <summary>Longer than any real account ID (16 hex digits), so an ID that isn't one is refused.</summary>
    private const int MaxAccountIdLength = 32;

    private static readonly char[] RefusedInSegment = ['#', '%', '?', '\\', '*', ':', '"', '<', '>', '|'];

    /// <summary>True when <paramref name="folder"/> looks like a URL (a scheme followed by <c>://</c>), such as a OneDrive notebook folder.</summary>
    public static bool IsUrl(string? folder) =>
        folder is not null && folder.Contains("://", StringComparison.Ordinal);

    /// <summary>
    /// Why <paramref name="name"/> (already past <see cref="SectionFileNames.NameProblem"/>) can't be a OneDrive notebook's, or
    /// null: <c>#</c> and <c>%</c> are ambiguous in a URL, which OneNote reports unencoded.
    /// </summary>
    public static string? NameProblem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.IndexOfAny(['#', '%']) >= 0 ? "contains a # or %, which a notebook in OneDrive can't have" : null;
    }

    /// <summary>
    /// Why <paramref name="url"/> can't be sent to OneNote as a new OneDrive notebook's, or null when it is
    /// <see cref="PersonalPrefix"/>, a hex account ID, any number of folders and a valid notebook name, ending in one
    /// <c>/</c>: no query, fragment, escape, backslash, empty or dot segment, user info or port. The prefix is matched
    /// exactly, so nothing can come before the first <c>/</c> but the host.
    /// </summary>
    public static string? UrlProblem(string? url)
    {
        if (Segments(url) is not { } segments)
        {
            return "isn't a personal OneDrive folder's address";
        }

        if (segments.Length < 2)
        {
            return "names no notebook";
        }

        var name = segments[^1];
        return (SectionFileNames.NameProblem(name) ?? NameProblem(name)) is { } problem ? "has a last segment that " + problem : null;
    }

    /// <summary>
    /// The OneDrive folder the open notebook at <paramref name="notebookPath"/> is in, as a URL ending in <c>/</c> (the
    /// account's root included) with its segments after the account ID, when the notebook is in the personal account
    /// <paramref name="accountId"/> (compared ignoring case) and every segment passes <see cref="UrlProblem"/>'s rules;
    /// null otherwise (another account, a business or SharePoint address, a local path, a folder with a <c>%</c> or
    /// <c>#</c> in it).
    /// </summary>
    public static (string Url, IReadOnlyList<string> Folders)? ParentOf(string? notebookPath, string? accountId)
    {
        if (string.IsNullOrEmpty(accountId)
            || notebookPath is null
            || !notebookPath.StartsWith(PersonalPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // The notebook's own name may hold anything; only the folder it is in is used.
        var trimmed = notebookPath.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        if (slash < PersonalPrefix.Length)
        {
            return null;
        }

        var url = PersonalPrefix + trimmed[PersonalPrefix.Length..(slash + 1)];
        return Segments(url) is { } segments && string.Equals(segments[0], accountId, StringComparison.OrdinalIgnoreCase)
            ? (url, segments[1..])
            : null;
    }

    /// <summary>The account ID and folder segments of <paramref name="url"/>, or null when any of them breaks the rules.</summary>
    private static string[]? Segments(string? url)
    {
        if (url is null || !url.StartsWith(PersonalPrefix, StringComparison.Ordinal) || !url.EndsWith('/') || url.Length == PersonalPrefix.Length)
        {
            return null;
        }

        var segments = url[PersonalPrefix.Length..^1].Split('/');
        return segments[0].Length is > 0 and <= MaxAccountIdLength
            && segments[0].All(char.IsAsciiHexDigit)
            && segments.All(SafeSegment)
            ? segments
            : null;
    }

    private static bool SafeSegment(string segment) =>
        segment.Trim(' ', '.').Length > 0
        && segment.Trim() == segment
        && segment.IndexOfAny(RefusedInSegment) < 0
        && !SectionFileNames.HasHiddenOrControl(segment);
}
