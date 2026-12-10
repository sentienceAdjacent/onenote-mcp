namespace OneNoteMcp.Core.Access;

/// <summary>
/// Backlog 13, Phill's Q3 (ii) (2026-11-18), kept by #337 (Phill, 2026-12-10): an export folder that is a OneDrive folder, or
/// one folder below one, has a tail too short to tell a loose copy's web address from the user's own cloud notebooks (the
/// loose-copy rule needs a local file for a web address, which a cloud notebook may or may not have: unmeasured). So reads
/// warn <c>settingsInvalid</c>, writes fail with <c>SettingsInvalid</c>, and the chat never offers such a folder. Reads no
/// OneNote. Entry 15's "an export root holds a notebook" guard is gone (#337): an export folder never protects a notebook.
/// </summary>
public static class ShallowExportRoots
{
    /// <summary>The first export folder that is too shallow, with the sentence naming it and why, or null.</summary>
    public static GuardProblem? Find(IReadOnlyList<string> exportRoots, OneDriveFolders oneDrive)
    {
        ArgumentNullException.ThrowIfNull(exportRoots);
        ArgumentNullException.ThrowIfNull(oneDrive);
        return exportRoots.FirstOrDefault(r => oneDrive.ShallowRoot(r) is not null) is { } root
            ? new(root, $"The export root {root} {OneDriveFolders.ShallowRootReason}")
            : null;
    }

    /// <summary><see cref="Find"/>'s sentence, or null.</summary>
    public static string? Problem(IReadOnlyList<string> exportRoots, OneDriveFolders oneDrive) => Find(exportRoots, oneDrive)?.Message;
}

/// <summary>A problem with an export folder: the root it names, and the sentence saying why.</summary>
public sealed record GuardProblem(string Root, string Message);
