using System.Text.RegularExpressions;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Server.Cli;

namespace OneNoteMcp.Server.Hooks;

/// <summary>
/// The journal half of AD-6's plugin guard (backlog 41): which file writes and shell commands <see cref="SettingsGuard"/>
/// denies because of the recovery journal, whose entries <c>restore_from_journal</c> trusts (AD-8).
/// <para>The guarded folders are the default <c>%USERPROFILE%\.onenote-mcp\journal</c> and the old
/// <c>%LOCALAPPDATA%\OneNoteMcp\journal</c>, which stays a read-only journal source (AD-10), even when the journal was moved,
/// and the folder the server uses now; <c>backups</c> is inside each. A file tool's write is denied anywhere in one. A shell command whose
/// text names one, as it is or rewritten by <see cref="CommandText"/>, is denied whether it reads or writes, except one plain copy of a backup out
/// (<see cref="BackupCopy"/>). Naming either default folder's parent (<c>%USERPROFILE%\.onenote-mcp</c>,
/// <c>%LOCALAPPDATA%\OneNoteMcp</c>), with nothing or a wildcard after it, is denied too.</para>
/// <para>A journal folder that is a drive or share root, a system or profile folder, or a parent of one isn't guarded
/// whole, which would refuse nearly every command: only file writes under the journal's own names, in it or its
/// <c>backups</c>, are. Best effort, as <see cref="SettingsGuard"/> is.</para>
/// </summary>
public sealed partial class JournalGuard
{
    public const string Reason =
        "OneNoteMcp's journal folder holds the recovery copies its restore tools use, and only OneNoteMcp and the user change it (AD-6). "
        + "Don't write there, and don't run a shell command that names the folder, reads included: use list_journal and restore_from_journal. "
        + "Only one shell command is allowed, alone and with nothing else in it: cp (Bash), or Copy-Item (PowerShell; its aliases, -Path, -LiteralPath and -Destination are fine), "
        + "of one .one backup file from the journal's backups folder to a new file or an existing folder on a local drive, outside OneNoteMcp's folders, "
        + "with both paths complete, literal and in quotes: no variables, wildcards or other options. "
        + "For anything else, tell the user what they would need to do instead.";

    private readonly List<string> guarded = [];
    private readonly string? broad;
    private readonly List<string> ownFolders = [];
    private readonly string settingsPath;
    private readonly GuardFolders folders;

    private JournalGuard(string? current, string settingsPath, GuardFolders folders)
    {
        this.settingsPath = settingsPath;
        this.folders = folders;
        if (!string.IsNullOrEmpty(folders.UserProfile))
        {
            ownFolders.Add(Trimmed(OneNoteMcp.Core.Settings.SharedFolders.In(folders.UserProfile)));
        }

        if (!string.IsNullOrEmpty(folders.LocalAppData))
        {
            ownFolders.Add(Trimmed(Path.Combine(folders.LocalAppData, "OneNoteMcp")));
        }

        guarded.AddRange(ownFolders.Select(own => Path.Combine(own, "journal")));

        if (string.IsNullOrWhiteSpace(current))
        {
            return;
        }

        var folder = Trimmed(current);
        if (IsBroad(folder, folders.SystemFolders))
        {
            broad = folder;
        }
        else if (!guarded.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            guarded.Add(folder);
        }
    }

    /// <summary>
    /// The guard for the folder <paramref name="journalPath"/> reads now. When it is null or throws, only the default
    /// folder is guarded: the settings checks must not depend on this read.
    /// </summary>
    internal static JournalGuard Create(Func<string>? journalPath, string settingsPath, GuardFolders? folders = null)
    {
        string? current = null;
        try
        {
            current = journalPath?.Invoke();
        }
#pragma warning disable CA1031 // A journal setting that can't be read leaves the default folder guarded.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        folders ??= GuardFolders.ForThisUser();
        try
        {
            return new JournalGuard(current, settingsPath, folders);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // A journal.path Windows can't resolve: the server can't use it either.
            return new JournalGuard(null, settingsPath, folders);
        }
    }

    /// <summary>True when a file tool's write to <paramref name="path"/> is denied.</summary>
    internal bool DeniesFile(string? path) => !string.IsNullOrWhiteSpace(path) && Guards(SettingsGuard.ToolPath(WithoutDevicePrefix(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')))));

    /// <summary>True when the shell command <paramref name="command"/> is denied; <paramref name="tool"/> is <c>Bash</c> or <c>PowerShell</c>.</summary>
    internal bool DeniesCommand(string tool, string? command) =>
        !string.IsNullOrEmpty(command) && NamesJournal(command) && !IsBackupCopyOut(tool, command);

    /// <summary>
    /// True for the one allowed command, a plain copy of one backup out of a guarded journal folder. <see cref="SettingsGuard"/>
    /// asks this before its own rule, since the default journal lies inside the settings folder (AD-6; spike #253 Fable review).
    /// </summary>
    internal bool AllowsBackupCopyOut(string tool, string? command) =>
        !string.IsNullOrEmpty(command) && IsBackupCopyOut(tool, command);

    private bool NamesJournal(string command)
    {
        try
        {
            return Names(command) || CommandText.Plain(command, folders).Any(Names);
        }
        catch (RegexMatchTimeoutException)
        {
            return true; // Not checked in time, so denied: the settings checks have already passed.
        }
    }

    private bool Names(string command) =>
        OwnJournal().IsMatch(command)
        || DefaultParent().IsMatch(command)
        || guarded.Any(folder => Matches(command, FolderPattern(folder) + NameEnd))
        || ownFolders.Any(own => Matches(command, FolderPattern(own) + BareTail));

    private bool Guards(string full) => guarded.Any(folder => SettingsGuard.IsIn(full, folder)) || IsBroadJournalFile(full);

    /// <summary>In a broad journal folder, only the journal's own names count, in it, in its <c>backups</c> or in its <c>files</c> (backlog 40).</summary>
    private bool IsBroadJournalFile(string full)
    {
        if (broad is null || Path.GetDirectoryName(full) is not { } parent)
        {
            return false;
        }

        var name = Path.GetFileName(full);
        return ((SameFolder(parent, broad) || SameFolder(parent, Path.Combine(broad, JournalFiles.BackupsFolderName)))
                && (JournalFiles.IsEntry(name) || JournalFiles.IsTemp(name) || JournalFiles.IsBackup(name)))
            || (SameFolder(parent, Path.Combine(broad, JournalFiles.FilesFolderName)) && (JournalFiles.IsCopy(name) || JournalFiles.IsCopyTemp(name)));
    }

    /// <summary>The one allowed command: a plain copy of one backup file out of a guarded journal folder (Phill, 2026-12-01).</summary>
    private bool IsBackupCopyOut(string tool, string command) =>
        BackupCopy.TryParse(tool, command, out var source, out var target)
        && JournalFiles.IsBackup(Path.GetFileName(source))
        && Path.GetDirectoryName(source) is { } folder
        && guarded.Any(g => SameFolder(folder, Path.Combine(g, JournalFiles.BackupsFolderName)))
        && BackupCopy.IsSafeTarget(target, Path.GetFileName(source), IsProtectedTarget);

    private bool IsProtectedTarget(string full) =>
        Guards(full)
        || (broad is not null && (SameFolder(full, broad) || SettingsGuard.IsIn(full, Path.Combine(broad, JournalFiles.BackupsFolderName))))
        || ownFolders.Any(own => SettingsGuard.IsIn(full, own))
        || SettingsGuard.IsSettingsPath(full, settingsPath, folders)
        || guarded.Concat(ownFolders).Concat(SettingsGuard.SettingsFolders(settingsPath, folders))
            .Any(f => SettingsGuard.IsIn(full, f) || (BackupCopy.Canonical(f) is { } canonical && SettingsGuard.IsIn(full, canonical)));

    private static bool IsBroad(string folder, IReadOnlyList<string> systemFolders) =>
        UninstallCommand.RootOrSystemReason(folder, systemFolders) is not null
        || systemFolders.Any(s => SettingsGuard.IsIn(Trimmed(s), folder));

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static string Trimmed(string path) => Path.TrimEndingDirectorySeparator(SettingsGuard.Full(WithoutDevicePrefix(path.Trim())));

    /// <summary><paramref name="path"/> without a <c>\\?\</c> or <c>\\.\</c> prefix, so both forms of one path compare equal.</summary>
    private static string WithoutDevicePrefix(string path) =>
        DevicePrefix().Match(path) is { Success: true } prefix
            ? (prefix.Groups["unc"].Success ? @"\\" : string.Empty) + path[prefix.Length..]
            : path;

    private static bool Matches(string command, string pattern) =>
        Regex.IsMatch(command, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// <paramref name="folder"/> in a command's text, with either slash; a drive also as <c>/d</c>, <c>/mnt/d</c> or
    /// <c>/cygdrive/d</c>, straight after a one-letter option (<c>-C/d</c>) too.
    /// </summary>
    private static string FolderPattern(string folder)
    {
        var parts = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var first = parts[0] is [var drive, ':'] ? $@"(?:{drive}:|(?:(?<![\w.])|(?<=(?<![\w-])-[a-z]))/(?:mnt/|cygdrive/)?{drive})" : Regex.Escape(parts[0]);
        return string.Join(@"[\\/]+", parts.Skip(1).Select(Regex.Escape).Prepend(first));
    }

    // Not the start of a longer name; Windows ignores dots at a name's end.
    private const string NameEnd = @"(?!\.*[\w-])";

    // Nothing after the folder's name, or a wildcard in the next one: a delete of either takes the journal with it.
    private const string BareTail = @"(?:[""']?[\\/.]*[""']*(?=$|[\s;|&()<>,{}`])|[""']?[\\/]+[""']?[\w.-]*[*?\[{])";

    // The old %LOCALAPPDATA%\OneNoteMcp, or the new %USERPROFILE%\.onenote-mcp however the profile is written (AD-10).
    private const string DefaultOwnFolder =
        @"(?:(?:\$\{?(?:env:)?LOCALAPPDATA\}?|%LOCALAPPDATA%|AppData[""']?[\\/]+[""']?Local)[""']?[\\/]+[""']?OneNoteMcp"
        + @"|(?:\$\{?(?:env:)?(?:USERPROFILE|HOME)\}?|%USERPROFILE%|%HOMEDRIVE%%HOMEPATH%|(?<![^\s""'=:;|&(>])~)[""']?[\\/]+[""']?\.onenote-mcp)";

    // OneNoteMcp\journal or .onenote-mcp\journal wherever it stands: after cd, a variable or a join, where the folder before
    // it can't be read.
    [GeneratedRegex(@"(?<![\w.-])(?:OneNoteMcp|\.onenote-mcp)[""']?[\\/]+[""']?journal" + NameEnd, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OwnJournal();

    [GeneratedRegex(@"\A[\\/][\\/?][?.][\\/](?:(?=[A-Za-z]:)|(?<unc>UNC[\\/]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DevicePrefix();

    [GeneratedRegex(DefaultOwnFolder + BareTail, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefaultParent();
}
