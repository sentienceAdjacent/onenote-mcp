using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// AD-21 "What's protected" for one call (entry 15): a section is protected when OneNote marks it <c>encrypted</c>, or when
/// its <c>path</c> (or, where the XML shows it, its notebook's) lies under a protected root: the journal's <c>backups</c>
/// folder, the opened-copies folder and the old locations kept after the move. An opened backup or package carries no
/// trustworthy marker, so its location decides (epic 3 Q11, H1).
/// <para>
/// #337 (Phill, 2026-12-10): an export folder (<see cref="ExportRoots"/>: every <c>exportRoots</c> entry, the default, and the
/// folders approved from the chat and since revoked) protects only <b>loose</b> OneNote copies: a <c>.one</c> or <c>.onepkg</c>
/// path under it, by the same prefix test as the roots (<see cref="PathUnder"/>: canonical and plain forms, segment
/// boundary, ignoring case), that isn't inside a notebook within that folder: no folder from the file's own up to the export
/// folder (and no further) holds a <c>.onetoc2</c>; a folder that can't be listed counts as holding none. A section of a real
/// notebook in the export folder, in a section group's subfolder too, is never protected by it, and a notebook's own path
/// never is. A web address under an export folder's tail is protected unless it maps back to a local file that exists and
/// sits inside a notebook there (fails closed).
/// </para> Every check that decides "protected", for reads, writes and journal snapshots alike
/// (Phill, 2026-11-17, 3.8 Q4), goes through this one value; the Xml layer takes <see cref="UnderRoot"/> as a required test.
/// <see cref="Warnings"/> carries what the rule ran on, when the reader should know (an invalid <c>settings.json</c>, an
/// export folder too close to a OneDrive folder).
/// <para>
/// Backlog 13 (Phill, 2026-11-18): OneNote may report a notebook in OneDrive by web address, so a root also covers URLs.
/// A root inside a known OneDrive folder (<see cref="OneDriveFolders"/>) has a <i>tail</i>, its path below that folder;
/// with no OneDrive folder known, its own last two segments are its tail (Q2 (ii)). An <c>http</c>/<c>https</c> path
/// (<see cref="UrlPath"/>) is under the root when it holds the tail as whole segments with at least one segment after it,
/// whatever the host or account (Q1 (ii): the tail always applies; an account's exact address is always covered by it).
/// It fails closed: a same-named folder in another OneDrive counts too. A root outside every known OneDrive folder keeps
/// the local rule only.
/// </para>
/// </summary>
public sealed class Protection
{
    /// <summary>Appended to a refusal's message when the section is protected by its path only, so the caller learns why.</summary>
    public const string ByPathReason =
        " It is under the opened-copies folder or the backups folder, or is a loose OneNote copy in an export folder, so it is treated as password-protected.";

    /// <param name="roots">The protected roots; an empty list leaves the marker as the only rule.</param>
    /// <param name="warnings">Warnings about the roots themselves, attached to reads.</param>
    /// <param name="oneDrive">The OneDrive folders on this machine; null for <see cref="OneDriveFolders.None"/>.</param>
    /// <param name="exportRoots">The export folders, which protect loose OneNote copies only (#337); null for none.</param>
    /// <param name="holdsNotebookToc">
    /// Whether one folder itself holds a <c>.onetoc2</c> (the walk up to the export folder is this class's);
    /// <see cref="NotebookFolders.HoldsANotebookToc"/> when null, which answers false for a folder it can't list (a seam for tests).
    /// </param>
    /// <param name="fileExists">Whether a file exists, for a web address mapped back to a local copy; the file system when null.</param>
    public Protection(
        IEnumerable<string> roots,
        IReadOnlyList<ToolWarning>? warnings = null,
        OneDriveFolders? oneDrive = null,
        IEnumerable<string>? exportRoots = null,
        Func<string, bool>? holdsNotebookToc = null,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(roots);
        Roots = [.. roots.Where(r => !string.IsNullOrWhiteSpace(r))];
        ExportRoots = [.. (exportRoots ?? []).Where(r => !string.IsNullOrWhiteSpace(r))];
        Warnings = warnings ?? [];
        OneDrive = oneDrive ?? OneDriveFolders.None;
        this.holdsNotebookToc = holdsNotebookToc ?? NotebookFolders.HoldsANotebookToc;
        this.fileExists = fileExists ?? File.Exists;

        // Made canonical once here, not once per section (a broad read tests every section of every notebook).
        var forms = Roots.Select(r => (Root: r, Prefixes: PathUnder.Prefixes(r))).ToList();
        prefixes = [.. forms.SelectMany(f => f.Prefixes).Distinct(StringComparer.OrdinalIgnoreCase)];
        tails = Tails(forms, OneDrive);
        var exportForms = ExportRoots.Select(r => (Root: r, Prefixes: PathUnder.Prefixes(r))).ToList();
        exportPrefixes = [.. exportForms.SelectMany(f => f.Prefixes).Distinct(StringComparer.OrdinalIgnoreCase)];
        exportTails = Tails(exportForms, OneDrive);
    }

    private readonly IReadOnlyList<string> prefixes;
    private readonly IReadOnlyList<(string Root, IReadOnlyList<string> Tail)> tails;
    private readonly IReadOnlyList<string> exportPrefixes;
    private readonly IReadOnlyList<(string Root, IReadOnlyList<string> Tail)> exportTails;
    private readonly Func<string, bool> holdsNotebookToc;
    private readonly Func<string, bool> fileExists;
    private readonly Dictionary<string, bool> notebookFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock notebookFoldersGate = new();

    /// <summary>The roots that protect everything under them: the journal's <c>backups</c> folder, the opened-copies folder, the old locations.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>The export folders, which protect only loose <c>.one</c> and <c>.onepkg</c> copies under them (#337).</summary>
    public IReadOnlyList<string> ExportRoots { get; }

    /// <summary>Warnings about the roots this value was built from (<c>settingsInvalid</c>).</summary>
    public IReadOnlyList<ToolWarning> Warnings { get; }

    /// <summary>The OneDrive folders this rule was built with, so a copy with more warnings keeps them.</summary>
    public OneDriveFolders OneDrive { get; }

    /// <summary>
    /// The local path below a protected root that the web address <paramref name="url"/> stands for, by the first root
    /// whose tail it holds (the root plus the segments after the tail), or null when it is under no root's tail or the
    /// result would leave the root.
    /// </summary>
    public string? LocalPathOfUrl(string? url) => LocalPathOfUrl(url, tails);

    private static string? LocalPathOfUrl(string? url, IReadOnlyList<(string Root, IReadOnlyList<string> Tail)> tails)
    {
        foreach (var segments in UrlPath.Readings(url))
        {
            foreach (var (root, tail) in tails)
            {
                if (UrlPath.IndexOfTail(segments, tail) is var at and >= 0)
                {
                    return UrlPath.Below(root, segments.Skip(at + tail.Count));
                }
            }
        }

        return null;
    }

    /// <summary>Copies this rule with <paramref name="warnings"/> in place of its own.</summary>
    public Protection WithWarnings(IReadOnlyList<ToolWarning> warnings) => new(Roots, warnings, OneDrive, ExportRoots, holdsNotebookToc, fileExists);

    /// <summary>
    /// The roots <paramref name="settings"/> names that protect everything under them: its journal's <c>backups</c> folder and
    /// the opened-copies folder (story 3.8 Q3); then the old locations kept after the move (AD-10, AD-21; <see cref="LegacyRoots"/>).
    /// </summary>
    public static IReadOnlyList<string> RootsOf(SettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return [Path.Combine(settings.Journal.Path, JournalFiles.BackupsFolderName), settings.OpenedCopies, .. LegacyRoots(settings)];
    }

    /// <summary>
    /// The export folders <paramref name="settings"/> names, which protect loose OneNote copies only (#337): its export roots
    /// (the default included) and the folders approved from the chat and since revoked or removed (Fable F1: they keep
    /// protecting the copies already there).
    /// </summary>
    public static IReadOnlyList<string> ExportRootsOf(SettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return [.. settings.ExportRoots.Paths, .. settings.ExportRoots.RetiredFolders];
    }

    /// <summary>
    /// The old locations that stay protected after the move (AD-21; spike #253): the old default journal's <c>backups</c>
    /// folder, which stays a read-only journal source, and the old opened-copies folder. None when the snapshot has no old
    /// locations (an overridden settings path).
    /// </summary>
    public static IReadOnlyList<string> LegacyRoots(SettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Legacy is not { } legacy)
        {
            return [];
        }

        var oldJournal = settings.OldJournalPath ?? legacy.JournalFolder;
        return [.. oldJournal is null ? [] : new[] { Path.Combine(oldJournal, JournalFiles.BackupsFolderName) }, legacy.OpenedFolder];
    }

    /// <summary>The rule on <paramref name="settings"/>'s roots and the OneDrive folders <paramref name="oneDrive"/>, as the grant CLI and other one-off readers build it.</summary>
    public static Protection From(SettingsSnapshot settings, OneDriveFolders? oneDrive = null) => new(RootsOf(settings), oneDrive: oneDrive, exportRoots: ExportRootsOf(settings));

    /// <summary>
    /// True when <paramref name="path"/> is protected by its location: under a protected root (a local path by
    /// <see cref="PathUnder"/>, a web address by a root's tail, backlog 13), or a loose OneNote copy in an export folder (#337).
    /// </summary>
    public bool UnderRoot(string? path) =>
        PathUnder.IsUnderPrefixes(path, prefixes)
        || (tails.Count > 0 && UrlPath.Readings(path).Any(segments => tails.Any(t => UrlPath.IndexOfTail(segments, t.Tail) >= 0)))
        || LooseCopyInAnExportFolder(path);

    /// <summary>
    /// #337: a <c>.one</c> or <c>.onepkg</c> path under an export folder that isn't inside a notebook within that folder: no
    /// folder from the file's own up to the export folder it lies under (the deepest one, when they nest) holds a
    /// <c>.onetoc2</c>. A <c>.onetoc2</c> above the export folder doesn't count, and a folder that can't be listed counts as
    /// holding none, so the copy stays protected (the Fable and security reviews of 8be02c8). A web address whose tail matches
    /// an export folder is protected unless the local file it maps back to (by the folder's tail, else its OneDrive account)
    /// exists under an export folder and sits inside a notebook there: no local file found, protected (fails closed).
    /// </summary>
    public bool LooseCopyInAnExportFolder(string? path)
    {
        if (exportPrefixes.Count == 0 || string.IsNullOrWhiteSpace(path) || !IsCopyFile(path))
        {
            return false;
        }

        if (PathUnder.IsUnderPrefixes(path, exportPrefixes))
        {
            return !InANotebookWithinItsRoot(path);
        }

        if (exportTails.Count == 0 || !UrlPath.Readings(path).Any(segments => exportTails.Any(t => UrlPath.IndexOfTail(segments, t.Tail) >= 0)))
        {
            return false;
        }

        var local = LocalPathOfUrl(path, exportTails) ?? OneDrive.LocalPathOf(path);
        return local is null || !PathUnder.IsUnderPrefixes(local, exportPrefixes) || !fileExists(local) || !InANotebookWithinItsRoot(local);
    }

    /// <summary>The file extensions of a OneNote copy an export folder protects: a section file and a package.</summary>
    public static bool IsCopyFile(string path) =>
        path.TrimEnd('/', '\\').EndsWith(".one", StringComparison.OrdinalIgnoreCase)
        || path.TrimEnd('/', '\\').EndsWith(".onepkg", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when a folder from <paramref name="path"/>'s own up to the export folder it lies under (the deepest matching prefix;
    /// that folder included) holds a <c>.onetoc2</c>, so the file is a notebook's section, a section group's subfolder and
    /// <c>OneNote_RecycleBin</c> included. Never looks above the export folder. Each folder is read once per rule.
    /// </summary>
    private bool InANotebookWithinItsRoot(string path)
    {
        if (PathUnder.Full(path) is not { } full)
        {
            return false;
        }

        var root = exportPrefixes.Where(prefix => PathUnder.IsUnderPrefix(full, prefix)).MaxBy(prefix => prefix.Length);
        if (root is null)
        {
            return false;
        }

        var stop = Path.TrimEndingDirectorySeparator(root);
        for (var folder = Path.GetDirectoryName(full); folder is { Length: > 0 } && folder.Length >= stop.Length; folder = Path.GetDirectoryName(folder))
        {
            if (HoldsToc(folder))
            {
                return true;
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(folder), stop, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        return false;
    }

    private bool HoldsToc(string folder)
    {
        lock (notebookFoldersGate)
        {
            if (!notebookFolders.TryGetValue(folder, out var notebook))
            {
                notebook = holdsNotebookToc(folder);
                notebookFolders[folder] = notebook;
            }

            return notebook;
        }
    }

    /// <summary>Each root's tails (see the class remarks), with the root's plain full path to map a URL back to.</summary>
    private static List<(string Root, IReadOnlyList<string> Tail)> Tails(IReadOnlyList<(string Root, IReadOnlyList<string> Prefixes)> roots, OneDriveFolders oneDrive)
    {
        var found = new List<(string Root, IReadOnlyList<string> Tail)>();
        foreach (var (root, forms) in roots)
        {
            if (PathUnder.Full(root) is not { } full)
            {
                continue;
            }

            foreach (var form in forms)
            {
                if (oneDrive.Accounts.Count == 0)
                {
                    Add(full, [.. UrlPath.LocalSegments(form).TakeLast(2)]);
                    continue;
                }

                foreach (var (_, folderForms) in oneDrive.FolderPrefixes)
                {
                    foreach (var folder in folderForms.Where(f => form.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
                    {
                        Add(full, UrlPath.LocalSegments(form[folder.Length..]));
                    }
                }
            }
        }

        return found;

        void Add(string root, IReadOnlyList<string> tail)
        {
            // An empty tail (a root that is a OneDrive folder; settings.json refuses one, Q3) covers every address: fails closed.
            if (!found.Any(f => string.Equals(f.Root, root, StringComparison.OrdinalIgnoreCase) && f.Tail.SequenceEqual(tail, StringComparer.OrdinalIgnoreCase)))
            {
                found.Add((root, tail));
            }
        }
    }

    /// <summary>True for a section that is marked <c>encrypted</c> or under a protected root. Anything else isn't protected.</summary>
    public bool IsProtected(HierarchyNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind == HierarchyKind.Section && (node.EncryptedMarker || UnderRoot(node.Path));
    }

    /// <summary>True for a section target that is marked or under a protected root.</summary>
    public bool IsProtected(HierarchyTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Kind == HierarchyKind.Section && (target.EncryptedMarker || UnderRoot(target.Path));
    }

    /// <summary>True for a notebook's section that is marked or under a protected root.</summary>
    public bool IsProtected(NotebookSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return section.EncryptedMarker || UnderRoot(section.Path);
    }

    /// <summary>True for a section protected by its path alone (no marker): its messages say why, and advice that only fits a password is left out.</summary>
    public bool ByPathOnly(HierarchyNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind == HierarchyKind.Section && !node.EncryptedMarker && UnderRoot(node.Path);
    }

    /// <summary><see cref="ByPathReason"/> for a section protected by its path alone, else empty.</summary>
    public string Why(HierarchyNode node) => ByPathOnly(node) ? ByPathReason : string.Empty;

    /// <summary>
    /// How a refusal says a section is protected: "is password-protected" for a marked one, and for one protected by its
    /// path alone, "is under the opened-copies folder or the backups folder, or is a loose OneNote copy in an export folder, so
    /// it is treated as password-protected" (entry 15; #337).
    /// </summary>
    public static string Phrase(bool marked) =>
        marked ? "is password-protected" : "is under the opened-copies folder or the backups folder, or is a loose OneNote copy in an export folder, so it is treated as password-protected";
}
