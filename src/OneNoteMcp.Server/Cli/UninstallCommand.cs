using System.Diagnostics;
using System.Text.RegularExpressions;
using OneNoteMcp.Com.DarkMode;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server.Logging;

namespace OneNoteMcp.Server.Cli;

/// <summary>
/// Where <c>uninstall --purge</c> looks (AD-19). <see cref="Resolve"/> uses the same resolvers as the server, so the
/// test overrides of the settings and log paths apply here too.
/// </summary>
/// <param name="SettingsPath">The settings file, from <see cref="SettingsStore.ResolvePath"/>.</param>
/// <param name="LogDirectory">The log folder, from <see cref="FileLog.ResolveDirectory"/>.</param>
/// <param name="DefaultJournalPath">
/// The journal folder when <c>settings.json</c> doesn't set one or can't be read, from <see cref="JournalFiles.DefaultFolder"/>
/// (story 2.8 decision Q1), so the journal and settings test overrides apply here as in the server.
/// </param>
/// <param name="SystemFolders">Folders a journal path must never be: the profile, AppData, Desktop, Documents, Windows, Program Files.</param>
/// <param name="OpenedCopiesPath">The opened-copies folder, from <see cref="OpenedCopies.DefaultFolder"/>.</param>
/// <param name="PendingWritesPath">The pending-write records' folder, from <see cref="PendingWrites.DefaultFolder"/>.</param>
/// <param name="DarkModeMarkerPath">AD-7's page-background marker (backlog 59), in <see cref="DarkModeMarkerFile.DefaultFolder"/>.</param>
/// <param name="OtherFolders">
/// The default shared folder and the old ones, purged by the same rules even when the paths above are overridden (AD-10,
/// AD-19; spike #253): <see cref="Resolve"/> fills them; null leaves them out.
/// </param>
public sealed record UninstallPaths(string SettingsPath, string LogDirectory, string DefaultJournalPath, IReadOnlyList<string> SystemFolders, string? OpenedCopiesPath = null, string? PendingWritesPath = null, string? DarkModeMarkerPath = null, PurgeFolders? OtherFolders = null)
{
    /// <summary>
    /// The server's own resolvers for <paramref name="getEnvironmentVariable"/>, plus the default and old folders under the
    /// Windows folders <paramref name="specialFolder"/> gives (null is this user's real ones; tests pass made-up ones).
    /// </summary>
    public static UninstallPaths Resolve(Func<string, string?> getEnvironmentVariable, Func<Environment.SpecialFolder, string>? specialFolder = null) => new(
        SettingsStore.ResolvePath(getEnvironmentVariable),
        FileLog.ResolveDirectory(getEnvironmentVariable),
        JournalFiles.DefaultFolder(getEnvironmentVariable),
        DefaultSystemFolders(),
        OpenedCopies.DefaultFolder(getEnvironmentVariable),
        PendingWrites.DefaultFolder(getEnvironmentVariable),
        Path.Combine(DarkModeMarkerFile.DefaultFolder(getEnvironmentVariable), DarkModeMarkerFile.FileName),
        PurgeFolders.From(specialFolder ?? Environment.GetFolderPath));

    public static IReadOnlyList<string> DefaultSystemFolders() =>
        new[]
        {
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
        }
        .Select(Environment.GetFolderPath)
        .Where(p => !string.IsNullOrEmpty(p))
        .ToList();
}

/// <summary>
/// The folders <c>uninstall --purge</c> also clears, whatever the overrides say (AD-19; Phill, Inbox, 2026-12-06; spike
/// #253): the default shared folder <c>%USERPROFILE%\.onenote-mcp</c> and the old <c>%APPDATA%\OneNoteMcp</c> and
/// <c>%LOCALAPPDATA%\OneNoteMcp</c>, which stay in place after the move. Each is null when its Windows folder is unknown.
/// </summary>
public sealed record PurgeFolders(string? Shared, string? OldRoaming, string? OldLocal)
{
    /// <summary>The three folders under the Windows folders <paramref name="specialFolder"/> names.</summary>
    public static PurgeFolders From(Func<Environment.SpecialFolder, string> specialFolder)
    {
        ArgumentNullException.ThrowIfNull(specialFolder);
        return new(
            Under(specialFolder(Environment.SpecialFolder.UserProfile), SharedFolders.FolderName),
            Under(specialFolder(Environment.SpecialFolder.ApplicationData), SharedFolders.OldFolderName),
            Under(specialFolder(Environment.SpecialFolder.LocalApplicationData), SharedFolders.OldFolderName));

        static string? Under(string? root, string name) => string.IsNullOrEmpty(root) ? null : Path.Combine(root, name);
    }
}

/// <summary>
/// <c>OneNoteMcp uninstall --purge</c> (AD-19): removes the files the server leaves on disk, and only those. That is the
/// settings file and its <c>.settings.*.tmp</c> leftovers, the <c>onenote-mcp-*.log</c> files, and journal-named files
/// (<c>{yyyyMMddTHHmmssfff}-{pid}-{guid}.json.gz</c> and their <c>.{name}.tmp</c> leftovers, <see cref="JournalFiles"/>), and
/// the backup-named <c>.one</c> files at the top of the journal's <c>backups</c> folder (story 5.6), and the copy-named
/// <c>.bin</c> files and their temporary files at the top of its <c>files</c> folder (backlog 40), then those folders when
/// empty, and the pending-write records (<see cref="PendingWrites"/>, by exact name; backlog 31). It never recurses further, removes a folder only when nothing is left in
/// it, and refuses a journal folder that looks like a root or system folder. It never removes the exe, the plugin, or
/// Claude Code's own <c>tool-results</c> files. It starts no OneNote.
/// <para>Story 3.8 (Phill's purge answer (b), 2026-11-18): it also deletes the copies <c>open_package</c> made, the
/// folders in the opened-copies folder that hold the marker, whole, but skips and lists any copy OneNote still has open.
/// It learns that from OneNote only when OneNote is already running, and checks again after the question; when it can't
/// tell (OneNote not running included, since a closed OneNote reopens its notebooks), it skips every copy and lists them.
/// A folder there without the marker is never touched.</para>
/// <para>Interactive, it asks the user to type <c>purge</c>; otherwise it needs <c>--yes</c>.</para>
/// <para>Before that question it warns with the process ID of every other running <c>OneNoteMcp.exe</c>, since a running
/// server may write a grant or a log meanwhile. It removes <c>settings.json</c> and its temporary files only while holding
/// <c>Local\OneNoteMcp.Settings</c>, taken after the question, never across it (AD-10), and lists them again under it, so a
/// file a running server created while the user decided goes too. If the lock can't be taken in
/// time it leaves those files, says so and exits 1; the other files are still removed (retro R4).</para>
/// <para>Backlog 59 (AD-7, AD-19): AD-7's page-background marker is handled under the write lock, taken with a short wait after
/// the question: the value of OneNote's <c>DarkModeCanvasLightsOn</c> is put back where AD-7's rule allows, then the marker is
/// deleted. With a live owner, a busy lock or a put-back that fails, it keeps the marker, says so and exits 1.</para>
/// </summary>
public sealed partial class UninstallCommand
{
    public const string Usage =
        "Usage:\n"
        + "  OneNoteMcp uninstall --purge [--yes]   remove OneNoteMcp's settings (read grants included), logs, journal, pending-write records, page-background marker and opened copies\n"
        + "It asks you to type 'purge' first; --yes skips that, and is required when it can't ask.\n"
        + "It doesn't remove OneNoteMcp.exe or the plugin: do that with /plugin uninstall, or delete the exe.";

    /// <summary>How long purge waits for the write lock before it leaves the page-background marker (AD-19).</summary>
    public static readonly TimeSpan DarkModeLockWait = TimeSpan.FromSeconds(5);

    private const string ConfirmWord = "purge";
    private const string OwnFolderName = "OneNoteMcp";

    private readonly TextReader input;
    private readonly TextWriter output;
    private readonly bool interactive;
    private readonly UninstallPaths paths;
    private readonly Func<IReadOnlyList<int>> otherServers;
    private readonly Action<Action> settingsLock;
    private readonly Func<IReadOnlyList<string>?> openNotebooks;
    private readonly Func<string, DarkModeRecovery>? darkModeMarker;

    /// <param name="otherServers">The process IDs of the other running OneNoteMcp processes (<see cref="OtherServerProcesses"/>).</param>
    /// <param name="settingsLock">
    /// Runs its action while holding the settings mutex, or throws <see cref="ErrorCode.ComBusy"/> without running it
    /// (<see cref="SettingsLock"/>).
    /// </param>
    /// <param name="darkModeMarker">
    /// Handles AD-7's page-background marker at the given path under the write lock (<see cref="DarkModeMarker"/>), or null to
    /// leave every marker out of the purge.
    /// </param>
    public UninstallCommand(TextReader input, TextWriter output, bool interactive, UninstallPaths paths, Func<IReadOnlyList<int>> otherServers, Action<Action> settingsLock, Func<IReadOnlyList<string>?>? openNotebooks = null, Func<string, DarkModeRecovery>? darkModeMarker = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(otherServers);
        ArgumentNullException.ThrowIfNull(settingsLock);
        this.input = input;
        this.output = output;
        this.interactive = interactive;
        this.paths = paths;
        this.otherServers = otherServers;
        this.settingsLock = settingsLock;
        this.openNotebooks = openNotebooks ?? (() => null);
        this.darkModeMarker = darkModeMarker;
    }

    /// <summary>
    /// The real marker step for the marker at a path: the current user's registry and processes, and the machine-wide write
    /// lock, waited for up to <see cref="DarkModeLockWait"/>. The old folder's marker goes through it too (AD-19).
    /// </summary>
    public static Func<string, DarkModeRecovery> DarkModeMarker() =>
        markerPath => DarkModeSwitch.ForThisUser(Path.GetDirectoryName(markerPath)!)
            .RecoverUnderLockAsync(new WriteLock(), DarkModeLockWait, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

    /// <summary>The process IDs of every other process running <c>OneNoteMcp.exe</c>, this one left out.</summary>
    public static IReadOnlyList<int> OtherServerProcesses()
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Core.Access.GrantCli.ExeName));
        try
        {
            return [.. processes.Select(p => p.Id).Where(id => id != Environment.ProcessId).Order()];
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>The settings mutex, as <see cref="SettingsWriter.RunLocked"/> takes it for <paramref name="settingsPath"/>.</summary>
    public static Action<Action> SettingsLock(string settingsPath) =>
        action => new SettingsWriter(new SettingsStore(settingsPath), TimeProvider.System).RunLocked(action);

    /// <summary>Runs <c>uninstall</c> with the arguments after it. Returns the exit code: 0 done, 1 something refused or failed, 2 bad usage.</summary>
    public int Run(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var purge = false;
        var yes = false;
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--purge":
                    purge = true;
                    break;
                case "--yes":
                    yes = true;
                    break;
                default:
                    output.WriteLine($"Unknown argument: {arg}");
                    output.WriteLine(Usage);
                    return 2;
            }
        }

        if (!purge)
        {
            output.WriteLine(Usage);
            return 2;
        }

        if (!yes && !interactive)
        {
            output.WriteLine("OneNoteMcp uninstall --purge can't ask you to confirm here. Run it in a terminal, or add --yes. Nothing removed.");
            return 2;
        }

        var plan = Plan();
        foreach (var note in plan.Notes)
        {
            output.WriteLine(note);
        }

        foreach (var refusal in plan.Refusals)
        {
            output.WriteLine($"Refused: {refusal}");
        }

        if (plan.Files.Count == 0 && plan.Folders.Count == 0 && plan.Copies.Count == 0)
        {
            output.WriteLine("Nothing to remove.");
            return plan.Refusals.Count == 0 ? 0 : 1;
        }

        if (plan.Files.Count > 0)
        {
            output.WriteLine("This removes:");
            foreach (var file in plan.Files)
            {
                output.WriteLine($"  {file}");
            }
        }

        if (plan.Copies.Count > 0)
        {
            output.WriteLine("These copies open_package made are removed, each folder with everything in it:");
            foreach (var copy in plan.Copies)
            {
                output.WriteLine($"  {copy}");
            }
        }

        output.WriteLine("These folders are removed too, if nothing else is left in them:");
        foreach (var folder in plan.Folders)
        {
            output.WriteLine($"  {folder}");
        }

        // Before the question: a running server may write a grant or a log while this runs (retro R4).
        var running = otherServers();
        if (running.Count > 0)
        {
            output.WriteLine(
                $"Warning: OneNoteMcp is still running (process ID {string.Join(", ", running)}). It may write settings or logs again. "
                + "Close Claude Code (or any other client using OneNoteMcp) first, then run this again.");
        }

        if (!yes)
        {
            output.Write($"Type {ConfirmWord} to remove them: ");
            output.Flush();
            if (!string.Equals(input.ReadLine()?.Trim(), ConfirmWord, StringComparison.Ordinal))
            {
                output.WriteLine("Nothing removed.");
                return 1;
            }
        }

        var failed = plan.Refusals.Count > 0;

        // settings.json and its temporary files only under the settings mutex, taken now, never across the question. They
        // are listed again under it: a server still running may have created settings.json while the user decided.
        var settingsPaths = SettingsPaths().Where(p => Path.GetDirectoryName(p) is { } folder && Directory.Exists(folder)).ToList();
        if (settingsPaths.Count > 0)
        {
            try
            {
                settingsLock(() =>
                {
                    var listed = new PurgePlan([], [], [], [], [], [], []);
                    foreach (var path in settingsPaths)
                    {
                        AddSettingsFiles(listed, path);
                    }

                    foreach (var refusal in listed.Refusals)
                    {
                        output.WriteLine($"Refused: {refusal}");
                        failed = true;
                    }

                    foreach (var file in listed.Files)
                    {
                        failed |= !Delete(file);
                    }
                });
            }
            catch (OneNoteException ex) when (ex.Code == ErrorCode.ComBusy)
            {
                output.WriteLine("Kept settings.json and its temporary files: another OneNoteMcp process is writing settings.json. Run this again in a moment.");
                failed = true;
            }
        }

        foreach (var marker in plan.Markers)
        {
            failed |= !PurgeDarkModeMarker(marker);
        }

        foreach (var file in plan.Files.Except(plan.SettingsFiles, StringComparer.OrdinalIgnoreCase).Except(plan.Markers, StringComparer.OrdinalIgnoreCase))
        {
            failed |= !Delete(file);
        }

        // Checked again now: the user may have opened a copy in OneNote while the question waited (the review of 6fe92b3).
        var openNow = plan.Copies.Count > 0 ? openNotebooks() : [];
        foreach (var copy in plan.Copies)
        {
            if (openNow is null)
            {
                output.WriteLine($"Kept {copy}: couldn't tell whether OneNote has it open now.");
                failed = true;
            }
            else if (OpenedCopies.IsOpen(copy, openNow))
            {
                output.WriteLine($"Kept {copy}: it is still open in OneNote. Close it in OneNote, then run this again.");
                failed = true;
            }
            else
            {
                failed |= !DeleteCopy(copy);
            }
        }

        foreach (var folder in plan.Folders)
        {
            failed |= !RemoveIfEmpty(folder);
        }

        output.WriteLine(failed
            ? "Done, but something above was refused or couldn't be removed."
            : "Done.");
        output.WriteLine("OneNoteMcp.exe and the plugin are still installed, and Claude Code's own tool-results files aren't touched; see the README's Uninstall section.");
        return failed ? 1 : 0;
    }

    /// <param name="SettingsFiles">
    /// The members of <paramref name="Files"/> that are settings files: shown before the question, but removed as listed
    /// again under the settings mutex.
    /// </param>
    /// <param name="Copies">Opened copies (story 3.8) removed whole: marked folders in the opened-copies folder that OneNote doesn't have open.</param>
    /// <param name="Markers">
    /// The members of <paramref name="Files"/> that are AD-7's page-background marker (backlog 59): removed by the marker step,
    /// under the write lock, not deleted directly.
    /// </param>
    private sealed record PurgePlan(List<string> Files, List<string> Folders, List<string> Refusals, List<string> Notes, List<string> SettingsFiles, List<string> Copies, List<string> Markers);

    /// <summary>The marker step (AD-19): true when the marker is gone afterwards.</summary>
    private bool PurgeDarkModeMarker(string markerPath)
    {
        DarkModeRecovery result;
        try
        {
            result = darkModeMarker!(markerPath);
        }
#pragma warning disable CA1031 // Any failure keeps the marker and is reported, as for a file that can't be removed.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            output.WriteLine($"Kept {markerPath}: OneNote's page-background setting couldn't be checked ({ex.GetType().Name}). Run this again in a moment.");
            return false;
        }

        switch (result)
        {
            case DarkModeRecovery.LeftForLiveOwner:
                output.WriteLine($"Kept {markerPath}: a running OneNoteMcp switched OneNote's page background for a write and puts it back itself. Close Claude Code (or any other client using OneNoteMcp) first, then run this again.");
                return false;
            case DarkModeRecovery.LockBusy:
                output.WriteLine($"Kept {markerPath}: another OneNoteMcp write is in progress. Run this again in a moment.");
                return false;
            case DarkModeRecovery.PutBackFailed:
                output.WriteLine($"Kept {markerPath}: OneNote's page-background setting couldn't be put back. Switch the background in OneNote if it is light (View › Switch Background), then run this again.");
                return false;
            case DarkModeRecovery.NoMarker:
                output.WriteLine($"{markerPath} was already gone.");
                return true;
            default:
                if (File.Exists(markerPath))
                {
                    output.WriteLine($"Couldn't remove {markerPath}: it is still there after OneNote's page-background setting was checked.");
                    return false;
                }

                output.WriteLine($"Removed {markerPath} (OneNote's page-background setting was put back where it was still the server's switch)");
                return true;
        }
    }

    /// <summary>
    /// The settings file, when it exists, and the writer's temp-file leftovers beside it; and beside it the form route's
    /// <c>approvals.json</c> and its <c>.approvals.*.tmp</c> leftovers (AD-6, AD-10, AD-19), under the same mutex.
    /// </summary>
    private void AddSettingsFiles(PurgePlan plan, string settingsPath)
    {
        if (File.Exists(settingsPath))
        {
            plan.Files.Add(settingsPath);
        }

        if (Path.GetDirectoryName(settingsPath) is { } settingsFolder)
        {
            AddMatching(plan, settingsFolder, SettingsTempFile());
            var approvals = Path.Combine(settingsFolder, ApprovalsStore.FileName);
            if (File.Exists(approvals))
            {
                plan.Files.Add(approvals);
            }

            AddMatching(plan, settingsFolder, ApprovalsTempFile());
        }
    }

    private PurgePlan Plan()
    {
        var plan = new PurgePlan([], [], [], [], [], [], []);
        var candidates = new List<string>();

        // Settings: the files themselves and the writer's temp-file leftovers beside them, in every settings folder.
        var settingsPath = Path.GetFullPath(paths.SettingsPath);
        var snapshot = new SettingsStore(settingsPath, paths.DefaultJournalPath).Read();
        foreach (var path in SettingsPaths())
        {
            AddSettingsFiles(plan, path);
            if (Path.GetDirectoryName(path) is { } folder)
            {
                candidates.Add(folder);
            }
        }

        plan.SettingsFiles.AddRange(plan.Files);

        // Journal: settings' journal.path, else the default (and say why when the file can't be read).
        PlanJournal(plan, candidates, Path.GetFullPath(JournalFolder(snapshot, plan.Notes)));

        // Before the first start of a newer server there is no new settings.json: the old one may still name the journal.
        if (snapshot.Status == SettingsStatus.Absent && paths.OtherFolders?.OldRoaming is { } oldRoaming)
        {
            var old = new SettingsStore(Path.GetFullPath(Path.Combine(oldRoaming, "settings.json")), paths.DefaultJournalPath).Read();
            if (old.Status == SettingsStatus.Ok)
            {
                PlanJournal(plan, candidates, Path.GetFullPath(old.Journal.Path));
            }
        }

        // The server's own folders as resolved now, then the same files in the default shared folder and the old local
        // folder, which stay in place after the move (AD-10, AD-19; spike #253).
        PlanFolders(plan, candidates, paths.LogDirectory, paths.OpenedCopiesPath, paths.PendingWritesPath, paths.DarkModeMarkerPath);
        foreach (var other in new[] { paths.OtherFolders?.Shared, paths.OtherFolders?.OldLocal })
        {
            if (other is null)
            {
                continue;
            }

            var folder = Path.GetFullPath(other);
            PlanJournal(plan, candidates, Path.Combine(folder, "journal"));
            PlanFolders(
                plan,
                candidates,
                Path.Combine(folder, "logs"),
                Path.Combine(folder, OpenedCopies.FolderName),
                Path.Combine(folder, PendingWrites.FolderName),
                Path.Combine(folder, DarkModeMarkerFile.FileName));
            candidates.Add(folder);
        }

        // OneNoteMcp's own folders, in removal order: children before the OneNoteMcp or .onenote-mcp folders that hold them.
        foreach (var child in candidates.ToList())
        {
            if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(child)) is { } parent
                && (string.Equals(Path.GetFileName(parent), OwnFolderName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(parent), SharedFolders.FolderName, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(parent);
            }
        }

        foreach (var folder in candidates.Select(Path.GetFullPath).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(folder) && RootLikeReason(folder, paths.SystemFolders) is null)
            {
                plan.Folders.Add(folder);
            }
        }

        // The same file may be listed from two places (the default folder is also the resolved one): once each.
        Dedupe(plan.Files);
        Dedupe(plan.SettingsFiles);
        Dedupe(plan.Markers);
        Dedupe(plan.Copies);
        Dedupe(plan.Notes);
        Dedupe(plan.Refusals);

        // Remove a child folder before its parent.
        plan.Folders.Sort((a, b) => b.Length.CompareTo(a.Length));
        plan.Files.Sort(StringComparer.OrdinalIgnoreCase);
        return plan;
    }

    private static void Dedupe(List<string> list)
    {
        var distinct = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        list.Clear();
        list.AddRange(distinct);
    }

    /// <summary>
    /// Every settings file the purge removes: the resolved one, and <c>settings.json</c> in the default shared folder and in
    /// the old <c>%APPDATA%\OneNoteMcp</c> (AD-19; spike #253). Full paths, each once.
    /// </summary>
    private List<string> SettingsPaths()
    {
        var list = new List<string> { Path.GetFullPath(paths.SettingsPath) };
        foreach (var folder in new[] { paths.OtherFolders?.Shared, paths.OtherFolders?.OldRoaming })
        {
            if (folder is not null)
            {
                list.Add(Path.GetFullPath(Path.Combine(folder, "settings.json")));
            }
        }

        return [.. list.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>A journal folder's entries, temporary files, backups and copies, unless it looks like a root or system folder.</summary>
    private void PlanJournal(PurgePlan plan, List<string> candidates, string journalFolder)
    {
        var journalRefusal = RootLikeReason(journalFolder, paths.SystemFolders);
        if (journalRefusal is not null)
        {
            plan.Refusals.Add($"{journalFolder}: the journal folder is {journalRefusal}, so nothing in it is removed.");
            return;
        }

        AddMatching(plan, journalFolder, name => JournalFiles.IsEntry(name) || JournalFiles.IsTemp(name));

        // PermanentDelete backups (AD-8, story 5.6): backup-named files only, at that folder's top level.
        AddMatching(plan, Path.Combine(journalFolder, JournalFiles.BackupsFolderName), JournalFiles.IsBackup);

        // Copies of attachments and recordings (backlog 40): copy-named files and their temporary files only.
        AddMatching(plan, Path.Combine(journalFolder, JournalFiles.FilesFolderName), name => JournalFiles.IsCopy(name) || JournalFiles.IsCopyTemp(name));

        // The backups and files folders before the journal folder that holds them (folders are removed longest path first).
        candidates.Add(Path.Combine(journalFolder, JournalFiles.BackupsFolderName));
        candidates.Add(Path.Combine(journalFolder, JournalFiles.FilesFolderName));
        candidates.Add(journalFolder);
    }

    /// <summary>One location's logs, opened copies, pending-write records and page-background marker.</summary>
    private void PlanFolders(PurgePlan plan, List<string> candidates, string logDirectory, string? openedCopiesPath, string? pendingWritesPath, string? darkModeMarkerPath)
    {
        // Logs.
        var logFolder = Path.GetFullPath(logDirectory);
        AddMatching(plan, logFolder, LogFile());
        candidates.Add(logFolder);

        // Opened copies (3.8): marked folders only, skipping and listing any still open in OneNote.
        var openedFolder = openedCopiesPath is { } opened ? Path.GetFullPath(opened) : null;
        if (openedFolder is not null && RootLikeReason(openedFolder, paths.SystemFolders) is null)
        {
            var copies = OpenedCopies.MarkedCopies(openedFolder);
            var open = copies.Count > 0 ? OpenNotebooksOnce() : [];
            foreach (var copy in copies)
            {
                if (open is null)
                {
                    plan.Notes.Add($"Skipped {copy}: couldn't tell whether OneNote still has it open (OneNote must be running for that). Start OneNote, close the copy there if it is open, then run this again; or delete the folder yourself.");
                }
                else if (OpenedCopies.IsOpen(copy, open))
                {
                    plan.Notes.Add($"Skipped {copy}: it is still open in OneNote. Close it in OneNote, then run this again.");
                }
                else
                {
                    plan.Copies.Add(copy);
                }
            }
        }

        if (openedFolder is not null)
        {
            candidates.Add(openedFolder);
        }

        // Pending-write records (AD-18, backlog 31): by exact name, at that folder's top level.
        var pendingFolder = pendingWritesPath is { } pending ? Path.GetFullPath(pending) : null;
        if (pendingFolder is not null && RootLikeReason(pendingFolder, paths.SystemFolders) is null)
        {
            AddMatching(plan, pendingFolder, PendingWrites.IsRecord);
        }

        if (pendingFolder is not null)
        {
            candidates.Add(pendingFolder);
        }

        // AD-7's page-background marker (backlog 59): listed here, removed by the marker step under the write lock.
        var markerPath = darkModeMarker is not null && darkModeMarkerPath is { } dark ? Path.GetFullPath(dark) : null;
        var markerFolder = markerPath is not null ? Path.GetDirectoryName(markerPath) : null;
        if (markerPath is not null && markerFolder is not null && RootLikeReason(markerFolder, paths.SystemFolders) is null && File.Exists(markerPath))
        {
            plan.Files.Add(markerPath);
            plan.Markers.Add(markerPath);
            candidates.Add(markerFolder);
        }
    }

    // OneNote's open notebooks, asked once per purge plan however many opened-copies folders there are.
    private IReadOnlyList<string>? openAtPlan;
    private bool openAsked;

    private IReadOnlyList<string>? OpenNotebooksOnce()
    {
        if (!openAsked)
        {
            openAtPlan = openNotebooks();
            openAsked = true;
        }

        return openAtPlan;
    }

    private string JournalFolder(SettingsSnapshot snapshot, List<string> notes)
    {
        switch (snapshot.Status)
        {
            case SettingsStatus.Invalid:
                notes.Add($"settings.json couldn't be read ({snapshot.Reason ?? "invalid"}), so the journal folder checked is the default: {paths.DefaultJournalPath}");
                return paths.DefaultJournalPath;
            case SettingsStatus.NewerSchema:
                notes.Add($"settings.json is from a newer OneNoteMcp, so the journal folder checked is the default: {paths.DefaultJournalPath}");
                return paths.DefaultJournalPath;
            case SettingsStatus.Absent:
                return paths.DefaultJournalPath;
            default:
                // The store was given our default, so a journal.path that isn't set reads as it.
                return snapshot.Journal.Path;
        }
    }

    private void AddMatching(PurgePlan plan, string folder, Regex pattern) => AddMatching(plan, folder, pattern.IsMatch);

    private void AddMatching(PurgePlan plan, string folder, Func<string, bool> matches)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            // Top level only; matched by full name, so Win32 wildcard quirks can't widen it.
            plan.Files.AddRange(Directory.EnumerateFiles(folder)
                .Where(f => matches(Path.GetFileName(f))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            plan.Refusals.Add($"{folder}: couldn't list it ({ex.GetType().Name}), so nothing in it is removed.");
        }
    }

    private bool Delete(string file)
    {
        try
        {
            File.Delete(file);
            output.WriteLine($"Removed {file}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Couldn't remove {file}: {Describe(ex)}");
            return false;
        }
    }

    /// <summary>Removes an opened copy's folder with everything in it; a link or junction inside is removed, not followed.</summary>
    private bool DeleteCopy(string copy)
    {
        try
        {
            Directory.Delete(copy, recursive: true);
            output.WriteLine($"Removed {copy}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Couldn't remove {copy}: {Describe(ex)}");
            return false;
        }
    }

    /// <summary>
    /// The open notebooks' paths, for the purge's opened-copies check, or null when it can't tell, so every copy is skipped
    /// and listed. It asks only a OneNote that is already running: a closed OneNote still lists its notebooks and reopens
    /// them, so "not running" is "can't tell" too (the review of 6fe92b3). The gateway gets default settings, so the user's
    /// <c>allowSilentActivation</c> can never start a hidden OneNote here.
    /// </summary>
    public static IReadOnlyList<string>? OpenNotebooksIfOneNoteRuns()
    {
        var running = System.Diagnostics.Process.GetProcessesByName("ONENOTE");
        try
        {
            if (running.Length == 0)
            {
                return null;
            }
        }
        finally
        {
            foreach (var process in running)
            {
                process.Dispose();
            }
        }

        try
        {
            // A settings path that doesn't exist reads as every default: silent activation off.
            var defaults = new SettingsStore(Path.Combine(Path.GetTempPath(), $"onenote-mcp-purge-{Guid.NewGuid():N}", "settings.json"));
            using var gateway = new Com.ComGateway(new Com.ProcessProbe(), defaults);
            var xml = gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Notebooks, CancellationToken.None).GetAwaiter().GetResult();
            return [.. Xml.HierarchyNode.Notebooks(xml).Select(n => n.Path)];
        }
#pragma warning disable CA1031 // Any failure means "couldn't tell": every copy is skipped and listed.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private bool RemoveIfEmpty(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return true;
            }

            if (Directory.EnumerateFileSystemEntries(folder).Any())
            {
                output.WriteLine($"Kept {folder}: other files are still in it.");
                return true;
            }

            Directory.Delete(folder, recursive: false);
            output.WriteLine($"Removed {folder}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Couldn't remove {folder}: {Describe(ex)}");
            return false;
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "access denied",
        IOException => "it's in use (is a OneNoteMcp server still running? Close Claude Code and try again)",
        _ => ex.GetType().Name,
    };

    /// <summary>Why <paramref name="folder"/> is too broad to hold a journal, or null when it isn't.</summary>
    public static string? RootLikeReason(string folder, IReadOnlyList<string> systemFolders)
    {
        if (RootOrSystemReason(folder, systemFolders) is { } reason)
        {
            return reason;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var below = full[Path.GetPathRoot(full)!.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return below.Length < 2 ? "fewer than two folders below its root" : null;
    }

    /// <summary>
    /// <see cref="RootLikeReason"/> without its depth rule, for the plugin guard (backlog 41): why <paramref name="folder"/>
    /// is a drive or share root, or a system or profile folder; null when it isn't.
    /// </summary>
    public static string? RootOrSystemReason(string folder, IReadOnlyList<string> systemFolders)
    {
        ArgumentNullException.ThrowIfNull(systemFolders);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return "not an absolute path";
        }

        var trimmedRoot = Path.TrimEndingDirectorySeparator(root);
        if (string.Equals(full, trimmedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return "a drive or share root";
        }

        return systemFolders.Any(s => string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(s)), StringComparison.OrdinalIgnoreCase))
            ? "a system or profile folder"
            : null;
    }

    [GeneratedRegex(@"^\.settings\..+\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SettingsTempFile();

    [GeneratedRegex(@"^\.approvals\..+\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApprovalsTempFile();

    [GeneratedRegex(@"^onenote-mcp-.*\.log$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogFile();
}
