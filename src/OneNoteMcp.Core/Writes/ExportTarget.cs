using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// AD-7 <c>ExternalWrite</c> validation of an export's target file (AD-11; stories 3.3 and 3.13): where <c>publish</c> may write.
/// <list type="number">
/// <item>The caller's path must end in its format's extension, ignoring case (3.3 plan Q2; 3.13 plan Q1:
/// <see cref="Extensions"/>), and hold no <c>:</c> after the drive (an NTFS stream).</item>
/// <item>A relative path (<c>x.pdf</c>, <c>sub\x.pdf</c>) is resolved under the first <c>exportRoots</c> entry (3.3 plan
/// Q1); anything rooted must be fully qualified and local.</item>
/// <item>The path is made canonical by <see cref="FilePathGate.Canonical(string, out FilePathRefusal)"/>, the page write's
/// own canonicaliser (<c>GetFullPath</c>, links and junctions followed one hop at a time). A UNC, device, drive-relative or
/// otherwise not fully qualified path, or one with characters a Windows path can't hold, is
/// <see cref="ErrorCode.InvalidArgument"/>.</item>
/// <item>Each root is made canonical the same way, and the target must sit strictly inside one: the root's canonical path
/// plus a separator, compared <see cref="StringComparison.OrdinalIgnoreCase"/>. The root itself is never a target. Anything
/// else, a <c>..</c> or a junction that leads out included, is <see cref="ErrorCode.ExportPathNotAllowed"/>.</item>
/// <item>Nothing may exist at the path, followed or not (no tool argument overwrites a file, AD-11):
/// <see cref="ErrorCode.FileExists"/>. For HTML, nothing may exist at <c>&lt;stem&gt;_files</c> beside it either, where a
/// web page's images may land (3.13 plan Q3).</item>
/// </list>
/// Messages name the caller's path as given, except <see cref="ErrorCode.FileExists"/>, which names the full resolved path,
/// as <c>meta.outputPath</c> does (backlog 19, Phill 2026-11-21). None carries page content (AD-9).
/// </summary>
public static class ExportTarget
{
    /// <summary>The suffix of the folder beside an HTML export where its images may land (3.13 plan Q3).</summary>
    public const string HtmlFilesSuffix = "_files";

    /// <summary>What to do about a path this check refuses as malformed.</summary>
    public const string InvalidPathUserAction =
        "Pass a file name ending in the format's extension, such as \"Meeting notes.pdf\" or \"Project\\Meeting notes.docx\", which lands under the export root, "
        + "or a full local path (C:\\…) under an export root. No network or device paths, no ':' after the drive, and none of < > \" | ? *.";

    /// <summary>The extensions a target in <paramref name="format"/> may end in, the first being its usual one (3.13 plan Q1).</summary>
    public static IReadOnlyList<string> Extensions(ExportFormat format) => format switch
    {
        ExportFormat.OneNote => [".one"],
        ExportFormat.Pdf => [".pdf"],
        ExportFormat.Xps => [".xps"],
        ExportFormat.Word => [".docx"],
        ExportFormat.Mhtml => [".mht", ".mhtml"],
        ExportFormat.Html => [".htm", ".html"],
        ExportFormat.Emf => [".emf"],
        ExportFormat.OneNotePackage => [".onepkg"],
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not an export format."),
    };

    /// <summary>What to do about a path outside every export root.</summary>
    public const string NotAllowedUserAction =
        "Pass a path relative to the export root, such as \"Meeting notes.pdf\", which lands under the first exportRoots entry "
        + "(by default Documents\\OneNote Exports), or a full path inside one of them. Only the user can change exportRoots, by editing settings.json.";

    /// <summary>What to do when something is already at the path.</summary>
    public const string ExistsUserAction =
        "Nothing overwrites a file: choose a new file name, or ask the user to move or delete the existing file first.";

    /// <summary>
    /// The canonical path for <paramref name="raw"/>, a <paramref name="format"/> file, under <paramref name="roots"/>, or
    /// throws <see cref="ErrorCode.InvalidArgument"/>, <see cref="ErrorCode.ExportPathNotAllowed"/> or
    /// <see cref="ErrorCode.FileExists"/>, checked in that order.
    /// </summary>
    public static string Resolve(string raw, ExportRoots roots, ExportFormat format)
    {
        var located = Classify(raw, roots, format);
        if (!located.InsideRoots)
        {
            throw NotAllowed(raw, $"it isn't inside {ExportRootPlace.Inside}", Exported, ExportRootPlace.NotAllowedUserAction);
        }

        return located.Target;
    }

    /// <summary>
    /// #337: where <paramref name="raw"/> leads, checked as <see cref="Resolve"/> checks it up to the roots, but a target
    /// outside every root is returned (<see cref="ExportTargetLocation.InsideRoots"/> false) instead of refused, so the user can
    /// be asked to approve its folder. Such a target is returned before anything at it is looked at (Fable F6): whether a
    /// file exists outside the roots is never probed, and <see cref="ErrorCode.FileExists"/> comes only from
    /// <see cref="Resolve"/>, after the folder is approved. Every other refusal throws, as in <see cref="Resolve"/>. A target
    /// inside a root is checked in full (<see cref="ErrorCode.FileExists"/> included).
    /// </summary>
    public static ExportTargetLocation Classify(string raw, ExportRoots roots, ExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var extensions = Extensions(format);
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw Invalid("The argument path is empty, so nothing was exported.");
        }

        if (!EndsInOneOf(raw, extensions))
        {
            throw Invalid($"The path {raw} doesn't end in {string.Join(" or ", extensions)}, the extension of its format, so nothing was exported.");
        }

        var located = Locate(raw, roots, Exported, extensions, ExportRootPlace);
        return located.InsideRoots ? located with { Target = Finish(located.Target, format, located.Plain) } : located;
    }

    /// <summary>What to do about a OneNote copy aimed at a notebook's folder (#337).</summary>
    public const string NotebookFolderUserAction =
        "Export the .one or .onepkg file into a folder that isn't part of a OneNote notebook: a file name alone lands in the first export folder.";

    /// <summary>
    /// #337 (Phill, 2026-12-10): a <c>.one</c> or <c>.onepkg</c> target whose folder holds a notebook's <c>.onetoc2</c>, or lies
    /// inside a notebook's folder, is <see cref="ErrorCode.ExportPathNotAllowed"/>: a section file there can become a section
    /// of that notebook (a write no grant covered), and it would not count as a loose copy, so the export folder wouldn't
    /// protect it. Other formats are never refused here. <paramref name="insideANotebookFolder"/> is the file-system test
    /// (<see cref="NotebookFolders.InsideANotebookFolder"/>, which tests the folder itself and every folder above it).
    /// </summary>
    public static void RefuseANotebookFolder(string raw, string target, ExportFormat format, Func<string, bool>? insideANotebookFolder = null)
    {
        if (format is not (ExportFormat.OneNote or ExportFormat.OneNotePackage))
        {
            return;
        }

        insideANotebookFolder ??= NotebookFolders.InsideANotebookFolder;
        if (Path.GetDirectoryName(target) is { Length: > 0 } folder && insideANotebookFolder(folder))
        {
            throw NotAllowed(raw, "its folder is a OneNote notebook's folder, or inside one, where a section file would join the notebook", Exported, NotebookFolderUserAction);
        }
    }

    /// <summary>The checks of a target inside a root: nothing at it (and, for HTML, at its images folder).</summary>
    private static string Finish(string target, ExportFormat format, string plain)
    {
        if (Exists(plain) || Exists(target))
        {
            throw new OneNoteException(
                ErrorCode.FileExists,
                $"Something already exists at {target}, so {Exported}.",
                userAction: ExistsUserAction,
                retryable: false);
        }

        if (format == ExportFormat.Html && FilesFolder(target) is var folder && Exists(folder))
        {
            throw new OneNoteException(
                ErrorCode.FileExists,
                $"Something already exists at {folder}, where the web page's images would go, so nothing was exported.",
                userAction: ExistsUserAction,
                retryable: false);
        }

        return target;
    }

    /// <summary>What to do about a destination folder this check refuses as malformed (story 3.8).</summary>
    public const string InvalidFolderUserAction =
        "Pass a new folder name, such as \"Opened trip\", which lands in the opened-copies folder, or a full local path (C:\\…) inside it, "
        + "or leave destination out for a folder named after the package. No network or device paths, no ':' after the drive, and none of < > \" | ? *.";

    /// <summary>What to do about an <c>open_package</c> destination outside the opened-copies folder (story 3.8 Q3 (i)).</summary>
    public const string OpenedNotAllowedUserAction =
        "Leave destination out for a new folder named after the package, or pass a new folder name, which lands in the opened-copies folder. "
        + "A full path must be a folder directly inside that folder (meta.outputPath of an earlier open_package shows where it is).";

    /// <summary>
    /// Story 3.8 (<c>open_package</c>): the canonical path for <paramref name="raw"/>, a new folder, inside
    /// <paramref name="openedCopies"/> (Phill's Q3 follow-up (i), 2026-11-18), with <see cref="Resolve"/>'s rules but no
    /// extension, or throws
    /// <see cref="ErrorCode.InvalidArgument"/>, <see cref="ErrorCode.ExportPathNotAllowed"/> or
    /// <see cref="ErrorCode.FileExists"/>; messages say nothing was opened. The same root test as exports and AD-21's path
    /// rule (<see cref="PathUnder"/>).
    /// </summary>
    public static string ResolveFolder(string raw, string openedCopies)
    {
        ArgumentNullException.ThrowIfNull(openedCopies);
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new OneNoteException(ErrorCode.InvalidArgument, "The argument destination is empty, so nothing was opened.", userAction: InvalidFolderUserAction, retryable: false);
        }

        var target = UnderARoot(raw.TrimEnd('\\', '/'), new ExportRoots([openedCopies]), Opened, extensions: null, OpenedCopiesPlace);

        // A copy is always a direct child, so the sweep and the purge find its marker (the review of 6fe92b3).
        var parent = Path.GetDirectoryName(target);
        if (!PathUnder.Prefixes(openedCopies).Any(root => string.Equals(Path.TrimEndingDirectorySeparator(root), parent, StringComparison.OrdinalIgnoreCase)))
        {
            throw NotAllowed(raw, "it isn't directly inside the opened-copies folder", Opened, OpenedNotAllowedUserAction);
        }

        return target;
    }

    private const string Exported = "nothing was exported";

    private const string Opened = "nothing was opened";

    /// <summary>How the shared checks name the place a path must be inside, and what to do when it isn't.</summary>
    private sealed record Place(string Inside, string First, string NotAllowedUserAction);

    private static readonly Place ExportRootPlace = new("an export root", "the first export root", NotAllowedUserAction);

    private static readonly Place OpenedCopiesPlace = new("the opened-copies folder", "the opened-copies folder", OpenedNotAllowedUserAction);

    /// <summary>The checks <see cref="ResolveFolder"/> makes, in the class summary's order: <see cref="Locate"/>, inside a root, and nothing there.</summary>
    private static string UnderARoot(string raw, ExportRoots roots, string nothing, IReadOnlyList<string>? extensions, Place place)
    {
        var located = Locate(raw, roots, nothing, extensions, place);
        if (!located.InsideRoots)
        {
            throw NotAllowed(raw, $"it isn't inside {place.Inside}", nothing, place.NotAllowedUserAction);
        }

        if (Exists(located.Plain) || Exists(located.Target))
        {
            throw new OneNoteException(
                ErrorCode.FileExists,
                $"Something already exists at {located.Target}, so {nothing}.",
                userAction: extensions is null ? "Nothing is opened into an existing folder: choose a new folder name, or leave destination out." : ExistsUserAction,
                retryable: false);
        }

        return located.Target;
    }

    /// <summary>
    /// The checks every target takes, up to and including whether it is inside a root, with no look at what is at the
    /// target itself (#337, Fable F6): the full path, the ':' rule, the canonical form, the extension after links.
    /// </summary>
    private static ExportTargetLocation Locate(string raw, ExportRoots roots, string nothing, IReadOnlyList<string>? extensions, Place place)
    {
        var full = raw;
        if (!Path.IsPathRooted(raw))
        {
            if (roots.Paths.Count == 0)
            {
                throw NotAllowed(raw, "no export root is configured", nothing);
            }

            // The first root must itself be a usable local folder; otherwise the root is at fault, not the caller's name.
            if (string.IsNullOrWhiteSpace(roots.Paths[0]) || FilePathGate.Canonical(roots.Paths[0], out _) is not { } firstRoot)
            {
                throw NotAllowed(raw, $"{place.First} isn't a usable local folder", nothing, place.NotAllowedUserAction);
            }

            full = Path.Combine(firstRoot, raw);
        }

        // A ':' anywhere but after the drive letter names an NTFS stream or isn't a Windows path at all.
        if (full.IndexOf(':', 2) >= 0 || (full.Contains(':', StringComparison.Ordinal) && full.IndexOf(':', StringComparison.Ordinal) != 1))
        {
            throw Invalid($"The path {raw} has a ':' after its drive, so {nothing}.", extensions is null);
        }

        if (FilePathGate.Canonical(full, out var refusal) is not { } target)
        {
            throw Invalid($"The path {raw} {Why(refusal)}, so {nothing}.", extensions is null);
        }

        if ((extensions is not null && !EndsInOneOf(target, extensions)) || target.IndexOf(':', 2) >= 0)
        {
            // A link followed to a name with another extension (the caller's own path passed the check above).
            throw NotAllowed(raw, extensions is null ? "it leads somewhere that isn't a plain local path" : $"it leads to a file that doesn't end in {string.Join(" or ", extensions)}", nothing, place.NotAllowedUserAction);
        }

        return new ExportTargetLocation(target, PathUnder.Full(full) ?? full, roots.Paths.Any(root => Contains(root, target)));
    }

    /// <summary>The folder beside an HTML export where its images may land: <c>&lt;stem&gt;_files</c> (3.13 plan Q3).</summary>
    public static string FilesFolder(string target) =>
        Path.Combine(Path.GetDirectoryName(target) ?? string.Empty, Path.GetFileNameWithoutExtension(target) + HtmlFilesSuffix);

    private static bool EndsInOneOf(string path, IReadOnlyList<string> extensions) =>
        extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when <paramref name="target"/> (already canonical) sits strictly inside <paramref name="root"/>: the one test
    /// the protected-by-path rule uses too (<see cref="PathUnder"/>, entry 15).
    /// </summary>
    private static bool Contains(string root, string target) => PathUnder.IsUnder(target, [root]);

    /// <summary>A file, a folder or a link (dangling or not) at <paramref name="path"/>.</summary>
    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Unreadable counts as taken: never write over what can't be checked.
            return true;
        }
    }

    private static string Why(FilePathRefusal refusal) => refusal switch
    {
        FilePathRefusal.Network => "is a network path, or leads to one",
        FilePathRefusal.Device => "is a device path",
        FilePathRefusal.InvalidCharacters => "holds a character a Windows path can't hold",
        FilePathRefusal.TooManyLinks => "goes through too many links or junctions",
        _ => "isn't a fully qualified local path (C:\\…) or a name relative to the export root",
    };

    private static OneNoteException Invalid(string message, bool folder = false) =>
        new(ErrorCode.InvalidArgument, message, userAction: folder ? InvalidFolderUserAction : InvalidPathUserAction, retryable: false);

    private static OneNoteException NotAllowed(string raw, string why, string nothing = Exported, string userAction = NotAllowedUserAction) =>
        new(ErrorCode.ExportPathNotAllowed, $"The path {raw} isn't allowed: {why}, so {nothing}.", userAction: userAction, retryable: false);
}

/// <summary>
/// Where an export's path leads (#337): <see cref="Target"/>, canonical (links followed); <see cref="Plain"/>, its full path as
/// written; and whether it is inside an export root. Outside every root, <see cref="Folder"/> and <see cref="PlainFolder"/>
/// are the folders the user may be asked to approve.
/// </summary>
public sealed record ExportTargetLocation(string Target, string Plain, bool InsideRoots)
{
    /// <summary>The target's folder, canonical.</summary>
    public string Folder => Path.GetDirectoryName(Target) ?? Target;

    /// <summary>The target's folder as written (its full path, links not followed).</summary>
    public string PlainFolder => Path.GetDirectoryName(Plain) ?? Plain;
}
