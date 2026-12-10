using System.Runtime.InteropServices;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// #337 (AD-6, AD-11): the folders the user may approve as export roots from the chat, and the ones never offered. A folder
/// is compared in its canonical form (links followed) and its plain form; each rule below refuses it with
/// <see cref="ErrorCode.ExportPathNotAllowed"/>, not retryable, naming the reason class and never the folder (the caller's own
/// path only).
/// </summary>
public static class ExportFolders
{
    /// <summary>What to do about a folder that can never be approved from the chat.</summary>
    public const string RefusedUserAction =
        "Export under an existing export folder (a file name alone lands in the first one), or ask the user which other folder to use. "
        + "The user can add any folder themselves by editing exportRoots in settings.json.";

    /// <summary>True when <paramref name="a"/> and <paramref name="b"/> are the same folder: full paths, no trailing separator, ignoring case.</summary>
    public static bool SameFolder(string? a, string? b) =>
        PathUnder.Full(a) is { } x && PathUnder.Full(b) is { } y
        && string.Equals(Path.TrimEndingDirectorySeparator(x), Path.TrimEndingDirectorySeparator(y), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The checks every approval runs, at request time, at answer time and inside the settings lock (Fable F5): pure but for
    /// the file-system reads <paramref name="environment"/> makes. <paramref name="notebooksXml"/> is OneNote's open notebooks,
    /// read before the lock. Returns what the question says about the folder; throws the refusal.
    /// </summary>
    public static ExportFolderVerdict Check(ExportFolderCandidate candidate, SettingsSnapshot settings, string notebooksXml, OneDriveFolders oneDrive, ExportFolderEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(oneDrive);
        ArgumentNullException.ThrowIfNull(environment);
        if (Refusal(candidate, settings, notebooksXml, oneDrive, environment) is { } refusal)
        {
            throw Refused(candidate.Raw, refusal);
        }

        var forms = Forms(candidate);
        return new ExportFolderVerdict(
            KnownName(candidate.Folder, environment),
            Synced: forms.Any(oneDrive.Holds),
            Removable: environment.IsRemovable(candidate.Folder));
    }

    /// <summary>
    /// The rules that depend on <c>settings.json</c> and OneNote's open notebooks, run again inside the settings lock on the
    /// file as it is then (Fable F5): OneNoteMcp's own folders, a top-level OneDrive folder, and a folder inside an open
    /// notebook. The file-system rules ran before the lock, so the lock is held briefly (the review of #337). Throws the refusal.
    /// </summary>
    public static void RecheckInLock(ExportFolderCandidate candidate, SettingsSnapshot settings, string notebooksXml, OneDriveFolders oneDrive, ExportFolderEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(oneDrive);
        ArgumentNullException.ThrowIfNull(environment);
        var forms = Forms(candidate);
        ExportFolderRefusal? refusal = OwnFolders(settings).Any(own => Related(forms, own)) ? ExportFolderRefusal.OwnFolder
            : forms.Any(f => oneDrive.ShallowRoot(f) is not null) ? ExportFolderRefusal.TopLevelOneDrive
            : InsideAnOpenNotebook(forms, notebooksXml, oneDrive) ? ExportFolderRefusal.Notebook
            : null;
        if (refusal is { } found)
        {
            throw Refused(candidate.Raw, found);
        }
    }

    /// <summary>The first rule <paramref name="candidate"/> breaks, or null.</summary>
    public static ExportFolderRefusal? Refusal(ExportFolderCandidate candidate, SettingsSnapshot settings, string notebooksXml, OneDriveFolders oneDrive, ExportFolderEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(oneDrive);
        ArgumentNullException.ThrowIfNull(environment);
        if (PathUnder.Full(candidate.Folder) is null || PathUnder.Full(candidate.PlainFolder) is null)
        {
            return ExportFolderRefusal.NotLocal;
        }

        // What the dialog shows must be the folder exactly: no control, format (bidi) or separator character, no quote mark
        // the dialog would replace, and short enough to show whole.
        if (!string.Equals(DialogText.Shown(candidate.Folder, out _, DialogText.MaxPathLength), candidate.Folder, StringComparison.Ordinal)
            || !string.Equals(DialogText.Shown(candidate.PlainFolder, out _, DialogText.MaxPathLength), candidate.PlainFolder, StringComparison.Ordinal))
        {
            return ExportFolderRefusal.NotShownExactly;
        }

        if (!environment.DirectoryExists(candidate.Folder))
        {
            return ExportFolderRefusal.Missing;
        }

        // Fable F2: an 8.3 short name is another spelling of a folder; refuse it, so every rule below sees the one name.
        foreach (var form in new[] { candidate.Folder, candidate.PlainFolder })
        {
            if (environment.LongPath(form) is not { } longForm)
            {
                return ExportFolderRefusal.CantCheck;
            }

            if (!SameFolder(longForm, form))
            {
                return ExportFolderRefusal.ShortName;
            }
        }

        var forms = Forms(candidate);
        if (forms.Any(f => string.Equals(Path.TrimEndingDirectorySeparator(f), Path.TrimEndingDirectorySeparator(Path.GetPathRoot(f) ?? string.Empty), StringComparison.OrdinalIgnoreCase)))
        {
            return ExportFolderRefusal.DriveRoot;
        }

        if (environment.SystemFolders.Any(system => Related(forms, system))
            || (environment.UserProfile is { } profile && forms.Any(f => SameOrAbove(f, profile))))
        {
            return ExportFolderRefusal.SystemFolder;
        }

        // Fable F9: under the profiles folder, only inside this user's own profile (never Public, Default or another user's).
        if (environment.ProfilesDirectory is { } profiles
            && forms.Any(f => Below(f, profiles))
            && !(environment.UserProfile is { } own && forms.All(f => Below(f, own))))
        {
            return ExportFolderRefusal.OtherProfile;
        }

        if (OwnFolders(settings).Any(own => Related(forms, own)))
        {
            return ExportFolderRefusal.OwnFolder;
        }

        // Fable F4: a OneDrive folder or one folder below it (Known Folder Move's Desktop and Documents too) would make every
        // write fail (backlog 13's shallow-root rule): never offered.
        if (forms.Any(f => oneDrive.ShallowRoot(f) is not null))
        {
            return ExportFolderRefusal.TopLevelOneDrive;
        }

        // #337 (Phill, 2026-12-10): a folder inside a notebook's folder, open or closed, is never an export folder: a .one
        // exported there could become a section of that notebook, a write no grant covered. A folder that merely holds a
        // notebook further down is fine now: an export folder never protects a notebook (the loose-copy rule).
        if (InsideAnOpenNotebook(forms, notebooksXml, oneDrive) || forms.Any(environment.InsideANotebookFolder))
        {
            return ExportFolderRefusal.Notebook;
        }

        return null;
    }

    /// <summary>
    /// True when one of <paramref name="forms"/> is an open notebook's folder or lies inside one: the notebook's local path, or
    /// for a web address the local folder it maps back to through its OneDrive account.
    /// </summary>
    private static bool InsideAnOpenNotebook(IReadOnlyList<string> forms, string notebooksXml, OneDriveFolders oneDrive)
    {
        foreach (var path in XmlReads.Readable(() => HierarchyNode.Notebooks(notebooksXml), "GetHierarchy").Select(n => n.Path))
        {
            var local = PathUnder.Full(path) ?? oneDrive.LocalPathOf(path);
            if (local is not null && forms.Any(f => SameFolder(f, local) || Below(f, local)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The refusal of <paramref name="raw"/>'s folder for <paramref name="refusal"/>.</summary>
    public static OneNoteException Refused(string raw, ExportFolderRefusal refusal) => new(
        ErrorCode.ExportPathNotAllowed,
        $"The path {raw} isn't inside an export root, and its folder can't be approved from the chat: it is {Reason(refusal)}, so nothing was exported.",
        userAction: refusal == ExportFolderRefusal.TopLevelOneDrive
            ? "Pick a folder inside it instead (for example a new folder in it that the user creates), or export under an existing export folder. " + "The user can add folders themselves by editing exportRoots in settings.json."
            : refusal == ExportFolderRefusal.Missing
                ? "Export into a folder that already exists: ask the user to create it first, or use an existing one. Or export under an existing export folder."
                : RefusedUserAction,
        retryable: false);

    /// <summary>The reason class, as the refusal's message says it.</summary>
    public static string Reason(ExportFolderRefusal refusal) => refusal switch
    {
        ExportFolderRefusal.NotLocal => "not a folder on this PC",
        ExportFolderRefusal.NotShownExactly => "a folder whose path can't be shown to the user exactly (it holds a quote mark, a control or text-direction character, or is too long)",
        ExportFolderRefusal.Missing => "a folder that doesn't exist yet",
        ExportFolderRefusal.ShortName => "named with a short (8.3) name; use the folder's full name",
        ExportFolderRefusal.DriveRoot => "the top of a drive",
        ExportFolderRefusal.SystemFolder => "a system folder, the user's profile folder itself, an application-data folder, or a folder above one of them",
        ExportFolderRefusal.OtherProfile => "inside another user's profile, or a shared one such as Public",
        ExportFolderRefusal.OwnFolder => "a folder OneNoteMcp keeps for itself, or a folder above or inside one",
        ExportFolderRefusal.TopLevelOneDrive => "a top-level OneDrive folder; pick a folder inside it",
        ExportFolderRefusal.Notebook => "a notebook's folder, or inside one",
        _ => "a folder whose full name can't be read",
    };

    /// <summary>The folder's plain, canonical and long forms, each a full path.</summary>
    private static List<string> Forms(ExportFolderCandidate candidate) =>
        [.. new[] { candidate.Folder, candidate.PlainFolder }.Select(PathUnder.Full).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>True when one of <paramref name="forms"/> is <paramref name="other"/>, inside it, or above it, in any of its forms.</summary>
    private static bool Related(IEnumerable<string> forms, string other) =>
        forms.Any(f => SameOrAbove(f, other) || Below(f, other));

    /// <summary>True when <paramref name="folder"/> is <paramref name="other"/> (any of its forms) or a folder above it.</summary>
    private static bool SameOrAbove(string folder, string other)
    {
        var mine = With(folder);
        return PathUnder.Prefixes(other).Any(o => o.StartsWith(mine, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when <paramref name="folder"/> lies strictly inside <paramref name="other"/> (any of its forms).</summary>
    private static bool Below(string folder, string other) => PathUnder.IsUnder(folder, [other]);

    private static string With(string path) => Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;

    /// <summary>OneNoteMcp's own folders (<see cref="NotebookFolders.OwnFolders"/>) and the opened-copies folder.</summary>
    private static IEnumerable<string> OwnFolders(SettingsSnapshot settings) =>
        [.. NotebookFolders.OwnFolders(settings), settings.OpenedCopies, .. Protection.LegacyRoots(settings)];

    /// <summary>"Downloads", "Desktop" or "Documents" when the folder is exactly that known folder; null otherwise.</summary>
    private static string? KnownName(string folder, ExportFolderEnvironment environment) =>
        SameFolder(folder, environment.Downloads) ? "Downloads"
        : SameFolder(folder, environment.Desktop) ? "Desktop"
        : SameFolder(folder, environment.Documents) ? "Documents"
        : null;
}

/// <summary>Why a folder can't be approved from the chat (#337).</summary>
public enum ExportFolderRefusal
{
    NotLocal,
    NotShownExactly,
    Missing,
    ShortName,
    DriveRoot,
    SystemFolder,
    OtherProfile,
    OwnFolder,
    TopLevelOneDrive,
    Notebook,
    CantCheck,
}

/// <summary>
/// An export's folder outside every root (#337): <see cref="Raw"/>, the caller's path, for messages; <see cref="Folder"/>, the
/// target's folder, canonical, which is what is approved and stored; <see cref="PlainFolder"/>, as written.
/// </summary>
public sealed record ExportFolderCandidate(string Raw, string Folder, string PlainFolder);

/// <summary>What the question says about an approvable folder: its known name, if any, and whether it syncs to OneDrive or is on a removable drive.</summary>
public sealed record ExportFolderVerdict(string? KnownName, bool Synced, bool Removable);

/// <summary>
/// The machine the folder checks run on, a seam so tests never look at the real user's folders (as <c>GuardFolders</c>):
/// the system folders (Windows, Program Files, ProgramData, the application-data folders), the profiles folder, this user's
/// profile and known folders, and the file-system reads.
/// </summary>
public sealed record ExportFolderEnvironment
{
    public IReadOnlyList<string> SystemFolders { get; init; } = [];

    public string? UserProfile { get; init; }

    public string? ProfilesDirectory { get; init; }

    public string? Downloads { get; init; }

    public string? Desktop { get; init; }

    public string? Documents { get; init; }

    public Func<string, bool> DirectoryExists { get; init; } = Directory.Exists;

    /// <summary>The folder's long form (8.3 names expanded), or null when it can't be read.</summary>
    public Func<string, string?> LongPath { get; init; } = KnownFolderPaths.LongPath;

    public Func<string, bool> IsRemovable { get; init; } = KnownFolderPaths.IsRemovable;

    public Func<string, bool> InsideANotebookFolder { get; init; } = NotebookFolders.InsideANotebookFolder;

    /// <summary>This user's folders on this machine.</summary>
    public static ExportFolderEnvironment ForThisMachine()
    {
        static string? Special(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder) is { Length: > 0 } path ? path : null;
        var local = Special(Environment.SpecialFolder.LocalApplicationData);
        string?[] system =
        [
            Special(Environment.SpecialFolder.Windows),
            Special(Environment.SpecialFolder.ProgramFiles),
            Special(Environment.SpecialFolder.ProgramFilesX86),
            Special(Environment.SpecialFolder.CommonApplicationData),
            Special(Environment.SpecialFolder.ApplicationData),
            local,
            KnownFolderPaths.Get(KnownFolderPaths.LocalAppDataLow) ?? (local is null ? null : Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow")),
        ];
        var profile = Special(Environment.SpecialFolder.UserProfile);
        return new ExportFolderEnvironment
        {
            SystemFolders = [.. system.OfType<string>()],
            UserProfile = profile,
            ProfilesDirectory = KnownFolderPaths.Get(KnownFolderPaths.UserProfiles) ?? (profile is null ? null : Path.GetDirectoryName(profile)),
            Downloads = KnownFolderPaths.Get(KnownFolderPaths.Downloads),
            Desktop = Special(Environment.SpecialFolder.DesktopDirectory),
            Documents = Special(Environment.SpecialFolder.MyDocuments),
        };
    }
}

/// <summary>The Windows calls the folder checks need: known folders .NET doesn't name, long names, and the drive type.</summary>
public static class KnownFolderPaths
{
    public static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");
    public static readonly Guid UserProfiles = new("0762D272-C50A-4BB0-A382-697DCD729B80");
    public static readonly Guid LocalAppDataLow = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");

    /// <summary>The known folder's path, or null when Windows doesn't give one.</summary>
    public static string? Get(Guid id)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var hr = NativeMethods.SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var pointer);
        try
        {
            return hr == 0 && pointer != IntPtr.Zero ? Marshal.PtrToStringUni(pointer) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    /// <summary>The long form of <paramref name="path"/> (every 8.3 short name expanded), or null when it can't be read.</summary>
    public static string? LongPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        var buffer = new char[1024];
        var length = NativeMethods.GetLongPathNameW(path, buffer, (uint)buffer.Length);
        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        return new string(buffer, 0, (int)length);
    }

    /// <summary>True when <paramref name="path"/> is on a removable drive.</summary>
    public static bool IsRemovable(string path)
    {
        try
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Removable;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint length);
    }
}
