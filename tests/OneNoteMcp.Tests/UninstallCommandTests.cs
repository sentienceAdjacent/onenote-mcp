using System.Text.Json;
using OneNoteMcp.Com.DarkMode;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server.Cli;
using OneNoteMcp.Server.Logging;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story 1.13: <c>OneNoteMcp uninstall --purge</c> (AD-19), every row of the plan's I/O matrix, on temp folders laid out
/// like <c>%APPDATA%\OneNoteMcp</c> and <c>%LOCALAPPDATA%\OneNoteMcp</c>. Nothing here touches the real profile.
/// </summary>
public sealed class UninstallCommandTests : IDisposable
{
    private const string JournalName = "20261107T101112123-4242-0123456789abcdef0123456789abcdef.json.gz";
    private const string JournalNameD = "20261107T101112124-77-01234567-89ab-cdef-0123-456789abcdef.json.gz";

    private readonly TempDirectory temp = new();
    private readonly StringWriter output = new();

    public UninstallCommandTests()
    {
        Directory.CreateDirectory(SettingsFolder);
    }

    private string SettingsFolder => temp.Combine(Path.Combine("Roaming", "OneNoteMcp"));

    private string SettingsPath => Path.Combine(SettingsFolder, "settings.json");

    private string LocalFolder => temp.Combine(Path.Combine("Local", "OneNoteMcp"));

    private string LogFolder => Path.Combine(LocalFolder, "logs");

    private string JournalFolder => Path.Combine(LocalFolder, "journal");

    /// <summary>The opened-copies folder (3.8 Q3), beside the journal, as the server's default puts it.</summary>
    private string OpenedFolder => Path.Combine(LocalFolder, "opened");

    /// <summary>The pending-write records' folder (backlog 31), beside the journal, as the server's default puts it.</summary>
    private string PendingFolder => Path.Combine(LocalFolder, "pending-writes");

    /// <summary>What the purge is told is open in OneNote: null for "couldn't tell".</summary>
    private IReadOnlyList<string>? openNotebooks = [];

    public void Dispose()
    {
        output.Dispose();
        temp.Dispose();
    }

    /// <summary>The files that existed when the fake settings lock ran its action, and how often it ran.</summary>
    private readonly List<string> seenUnderLock = [];
    private int lockRuns;

    private UninstallCommand Command(
        string input = "",
        bool interactive = false,
        IReadOnlyList<string>? systemFolders = null,
        IReadOnlyList<int>? running = null,
        Action<Action>? settingsLock = null) =>
        new(
            new StringReader(input),
            output,
            interactive,
            new UninstallPaths(SettingsPath, LogFolder, JournalFolder, systemFolders ?? [], OpenedFolder, PendingFolder),
            () => running ?? [],
            settingsLock ?? RecordingLock,
            () => openNotebooks);

    // --- 3.8 Q3 follow-up (b), Phill 2026-11-18: the opened copies ------------------------------------------------------

    private string OpenedCopy(string name, bool marker = true)
    {
        var folder = Path.Combine(OpenedFolder, name);
        Directory.CreateDirectory(Path.Combine(folder, "Group"));
        File.WriteAllText(Path.Combine(folder, "Section.one"), "x");
        File.WriteAllText(Path.Combine(folder, "Group", "Inner.one"), "x");
        if (marker)
        {
            File.WriteAllText(Path.Combine(folder, OneNoteMcp.Core.Access.ExportRootGuard.MarkerFileName), string.Empty);
        }

        return folder;
    }

    [Fact]
    public void Purge_DeletesTheOpenedCopies_SkipsAndListsOneStillOpen_AndNeverTouchesAnUnmarkedFolder()
    {
        var closed = OpenedCopy("Closed 20261101-100000");
        var open = OpenedCopy("Open 20261101-100000");
        var unmarked = OpenedCopy("Mine", marker: false);
        openNotebooks = [open];

        Command(interactive: false).Run(["--purge", "--yes"]);

        Assert.False(Directory.Exists(closed));
        Assert.True(File.Exists(Path.Combine(open, "Section.one")));
        Assert.True(File.Exists(Path.Combine(unmarked, "Section.one")));
        var text = output.ToString();
        Assert.Contains("still open in OneNote", text, StringComparison.Ordinal);
        Assert.Contains(open, text, StringComparison.Ordinal);
        Assert.Contains(closed, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_WhenItCantTellWhatIsOpen_SkipsEveryCopy_AndListsThem()
    {
        var copy = OpenedCopy("Copy 20261101-100000");
        openNotebooks = null;

        Command(interactive: false).Run(["--purge", "--yes"]);

        Assert.True(File.Exists(Path.Combine(copy, "Section.one")));
        Assert.Contains(copy, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_ChecksAgainAfterTheQuestion_ACopyOpenedMeanwhileIsKept()
    {
        var copy = OpenedCopy("Copy 20261101-100000");
        var asked = 0;
        var command = new UninstallCommand(
            new StringReader("purge\n"),
            output,
            interactive: true,
            new UninstallPaths(SettingsPath, LogFolder, JournalFolder, [], OpenedFolder),
            () => [],
            RecordingLock,
            () => asked++ == 0 ? [] : [copy]);

        command.Run(["--purge"]);

        Assert.True(File.Exists(Path.Combine(copy, "Section.one")));
        Assert.Contains("still open in OneNote", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_RemovesTheEmptiedOpenedCopiesFolder()
    {
        OpenedCopy("Closed 20261101-100000");

        Command(interactive: false).Run(["--purge", "--yes"]);

        Assert.False(Directory.Exists(OpenedFolder));
    }

    /// <summary>A stand-in for the settings mutex: records which seeded files still existed before and after its action.</summary>
    private void RecordingLock(Action action)
    {
        lockRuns++;
        seenUnderLock.Clear();
        seenUnderLock.AddRange(ExistingFiles());
        action();
    }

    private List<string> ExistingFiles() =>
        [.. new[] { SettingsFolder, LogFolder, JournalFolder }
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateFiles)];

    private static string Touch(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private void WriteSettings(string? journalPath = null)
    {
        var root = new Dictionary<string, object> { ["schemaVersion"] = 1 };
        if (journalPath is not null)
        {
            root["journal"] = new Dictionary<string, object> { ["path"] = journalPath };
        }

        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(root));
    }

    /// <summary>Settings, a writer leftover, logs (one rolled) and journal entries in both GUID formats.</summary>
    private void SeedEverything()
    {
        WriteSettings();
        Touch(SettingsFolder, ".settings.1234.0123456789abcdef0123456789abcdef.tmp");
        Touch(LogFolder, "onenote-mcp-20261107T101112-4242.log");
        Touch(LogFolder, "onenote-mcp-20261107T101112-4242_001.log");
        Touch(JournalFolder, JournalName);
        Touch(JournalFolder, JournalNameD);
    }

    [Fact]
    public void Purge_RemovesOwnFilesAndTheirEmptyFolders_Exit0()
    {
        SeedEverything();

        var code = Command().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(Directory.Exists(SettingsFolder));
        Assert.False(Directory.Exists(LogFolder));
        Assert.False(Directory.Exists(JournalFolder));
        Assert.False(Directory.Exists(LocalFolder), "the emptied OneNoteMcp folder holding logs and journal goes too");
        Assert.True(Directory.Exists(temp.Combine("Local")), "the folder above OneNoteMcp is never removed");
        Assert.True(Directory.Exists(temp.Combine("Roaming")));
        var text = output.ToString();
        Assert.Contains($"Removed {SettingsPath}", text, StringComparison.Ordinal);
        Assert.Contains($"Removed {Path.Combine(JournalFolder, JournalName)}", text, StringComparison.Ordinal);
        Assert.Contains("Done.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Interactive_TypingPurge_Removes()
    {
        SeedEverything();

        var code = Command("purge\n", interactive: true).Run(["--purge"]);

        Assert.Equal(0, code);
        Assert.Contains("Type purge", output.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(SettingsPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("yes\n")]
    [InlineData("PURGE\n")]
    public void Interactive_AnythingButPurge_RemovesNothing_Exit1(string answer)
    {
        SeedEverything();

        var code = Command(answer, interactive: true).Run(["--purge"]);

        Assert.Equal(1, code);
        Assert.Contains("Nothing removed.", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(SettingsPath));
        Assert.Equal(2, Directory.GetFiles(JournalFolder).Length);
    }

    [Fact]
    public void NotInteractive_WithoutYes_RemovesNothing_Exit2()
    {
        SeedEverything();

        var code = Command().Run(["--purge"]);

        Assert.Equal(2, code);
        Assert.Contains("--yes", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(SettingsPath));
        Assert.Equal(2, Directory.GetFiles(LogFolder).Length);
    }

    [Fact]
    public void ForeignFiles_AreKept_WithTheirFolders()
    {
        SeedEverything();
        var notes = Touch(JournalFolder, "notes.txt");
        var nearMiss = Touch(JournalFolder, "20261107T101112123-4242-not-a-guid.json.gz");
        var nested = Touch(Path.Combine(JournalFolder, "sub"), JournalName);
        var otherLog = Touch(LogFolder, "other.log");
        var otherSettings = Touch(SettingsFolder, "settings.json.bak");

        var code = Command().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.All(new[] { notes, nearMiss, nested, otherLog, otherSettings }, f => Assert.True(File.Exists(f), $"{f} must be kept"));
        Assert.False(File.Exists(Path.Combine(JournalFolder, JournalName)));
        Assert.False(File.Exists(SettingsPath));
        Assert.Empty(Directory.GetFiles(LogFolder, "onenote-mcp-*"));
        Assert.Contains($"Kept {JournalFolder}", output.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(LocalFolder));
    }

    public static TheoryData<string> RootLikeJournals() => new()
    {
        Path.GetPathRoot(Path.GetTempPath())!,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    };

    [Theory]
    [MemberData(nameof(RootLikeJournals))]
    public void RootLikeJournal_IsRefused_SettingsAndLogsStillPurged_Exit1(string journalPath)
    {
        WriteSettings(journalPath);
        Touch(LogFolder, "onenote-mcp-20261107T101112-4242.log");

        var code = Command(systemFolders: UninstallPaths.DefaultSystemFolders()).Run(["--purge", "--yes"]);

        Assert.Equal(1, code);
        var text = output.ToString();
        Assert.Contains($"Refused: {Path.GetFullPath(journalPath)}", text, StringComparison.Ordinal);
        Assert.False(File.Exists(SettingsPath));
        Assert.False(Directory.Exists(LogFolder));
        Assert.True(Directory.Exists(journalPath));
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\OneNoteMcp", true)]
    [InlineData(@"C:\OneNoteMcp\journal\", false)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server\share\journal", true)]
    [InlineData(@"\\server\share\OneNoteMcp\journal", false)]
    [InlineData(@"D:\Backups\Journal", false)]
    public void RootLikeReason_ByDepth(string path, bool refused) =>
        Assert.Equal(refused, UninstallCommand.RootLikeReason(path, []) is not null);

    [Theory]
    [InlineData(Environment.SpecialFolder.UserProfile)]
    [InlineData(Environment.SpecialFolder.ApplicationData)]
    [InlineData(Environment.SpecialFolder.LocalApplicationData)]
    [InlineData(Environment.SpecialFolder.DesktopDirectory)]
    [InlineData(Environment.SpecialFolder.MyDocuments)]
    [InlineData(Environment.SpecialFolder.Windows)]
    [InlineData(Environment.SpecialFolder.ProgramFiles)]
    public void RootLikeReason_SystemFolders(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        Assert.NotNull(UninstallCommand.RootLikeReason(path + Path.DirectorySeparatorChar, UninstallPaths.DefaultSystemFolders()));
        Assert.Null(UninstallCommand.RootLikeReason(Path.Combine(path, "OneNoteMcp", "journal"), UninstallPaths.DefaultSystemFolders()));
    }

    [Fact]
    public void NothingThere_SaysSo_Exit0()
    {
        Directory.Delete(SettingsFolder);

        var code = Command().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.Contains("Nothing to remove.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidSettings_FileStillRemoved_JournalUsesTheDefault_AndSaysSo()
    {
        File.WriteAllText(SettingsPath, "{ not json");
        Touch(JournalFolder, JournalName);

        var code = Command().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(File.Exists(SettingsPath));
        Assert.False(Directory.Exists(JournalFolder));
        Assert.Contains($"the journal folder checked is the default: {JournalFolder}", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void NewerSchemaSettings_FileStillRemoved_JournalUsesTheDefault_AndSaysSo()
    {
        var custom = temp.Combine(Path.Combine("Elsewhere", "journal"));
        var customEntry = Touch(custom, JournalName);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["schemaVersion"] = SettingsSnapshot.KnownSchemaVersion + 1,
            ["journal"] = new Dictionary<string, object> { ["path"] = custom },
        }));
        Touch(JournalFolder, JournalName);

        var code = Command().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(File.Exists(SettingsPath));
        Assert.False(Directory.Exists(JournalFolder));
        Assert.True(File.Exists(customEntry), "a newer schema's journal.path isn't trusted; the default folder is purged instead");
        Assert.Contains($"settings.json is from a newer OneNoteMcp, so the journal folder checked is the default: {JournalFolder}", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void JournalPathFromSettings_IsTheOnePurged()
    {
        var custom = temp.Combine(Path.Combine("Elsewhere", "journal"));
        WriteSettings(custom);
        Touch(custom, JournalName);
        var defaultEntry = Touch(JournalFolder, JournalName);

        var code = Command().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(Directory.Exists(custom));
        Assert.True(Directory.Exists(temp.Combine("Elsewhere")), "a parent not named OneNoteMcp is never removed");
        Assert.True(File.Exists(defaultEntry), "the default folder isn't the journal when settings name another");
    }

    [Theory]
    [InlineData]
    [InlineData("--yes")]
    [InlineData("--purge", "--bogus")]
    [InlineData("purge")]
    public void BadUsage_PrintsUsage_RemovesNothing_Exit2(params string[] args)
    {
        SeedEverything();

        var code = Command("purge\n", interactive: true).Run(args);

        Assert.Equal(2, code);
        Assert.Contains("Usage:", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(SettingsPath));
        Assert.Equal(2, Directory.GetFiles(JournalFolder).Length);
    }

    [Fact]
    public void LockedLog_OthersRemoved_ThatOneReported_Exit1()
    {
        SeedEverything();
        var locked = Path.Combine(LogFolder, "onenote-mcp-20261107T101112-4242.log");

        int code;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            code = Command().Run(["--purge", "--yes"]);
        }

        Assert.Equal(1, code);
        var text = output.ToString();
        Assert.Contains($"Couldn't remove {locked}", text, StringComparison.Ordinal);
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(SettingsPath));
        Assert.False(Directory.Exists(JournalFolder));
        Assert.True(Directory.Exists(LogFolder));
    }

    // --- Retro R4 (story 2.6): running servers and the settings mutex -----------------------------------------------

    [Fact]
    public void Purge_WithAnotherServerRunning_WarnsWithItsProcessIds_BeforeTheQuestion()
    {
        SeedEverything();

        var code = Command("purge\n", interactive: true, running: [4242, 77]).Run(["--purge"]);

        Assert.Equal(0, code);
        var text = output.ToString();
        var warning = text.IndexOf("process ID 4242, 77", StringComparison.Ordinal);
        Assert.True(warning >= 0, text);
        Assert.True(warning < text.IndexOf("Type purge", StringComparison.Ordinal), "the warning comes before the question");
    }

    [Fact]
    public void Purge_WithAnotherServerRunning_AndYes_StillWarns()
    {
        SeedEverything();

        Command(running: [4242]).Run(["--purge", "--yes"]);

        Assert.Contains("process ID 4242", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_WithNoOtherServer_HasNoWarning()
    {
        SeedEverything();

        Command().Run(["--purge", "--yes"]);

        Assert.DoesNotContain("still running", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_RemovesSettingsAndItsTempFiles_UnderTheSettingsLock_AndTheRestAfterIt()
    {
        SeedEverything();
        var leftover = Path.Combine(SettingsFolder, ".settings.1234.0123456789abcdef0123456789abcdef.tmp");
        var log = Path.Combine(LogFolder, "onenote-mcp-20261107T101112-4242.log");
        var held = false;
        var settingsGoneWhileHeld = false;
        var logStillThereWhileHeld = false;

        var code = Command(settingsLock: action =>
        {
            held = true;
            action();
            settingsGoneWhileHeld = !File.Exists(SettingsPath) && !File.Exists(leftover);
            logStillThereWhileHeld = File.Exists(log);
            held = false;
        }).Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(held);
        Assert.True(settingsGoneWhileHeld, "settings.json and its temp files go while the lock is held");
        Assert.True(logStillThereWhileHeld, "the other files are removed outside the lock");
        Assert.False(File.Exists(log));
    }

    [Fact]
    public void Purge_RemovesApprovalsAndItsTempFiles_UnderTheSettingsLock_ButNotLookAlikes()
    {
        // Entry 12 (AD-6 Form route, AD-19): the form's approvals.json beside settings.json goes with it, under the same lock.
        SeedEverything();
        var approvals = Touch(SettingsFolder, "approvals.json");
        var leftover = Touch(SettingsFolder, ".approvals.1234.0123456789abcdef0123456789abcdef.tmp");
        var lookAlike = Touch(SettingsFolder, "approvals.json.bak");
        var goneWhileHeld = false;

        var code = Command(settingsLock: action =>
        {
            action();
            goneWhileHeld = !File.Exists(approvals) && !File.Exists(leftover);
        }).Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.True(goneWhileHeld, "approvals.json and its temp files go while the settings lock is held");
        Assert.True(File.Exists(lookAlike));
    }

    [Fact]
    public void Purge_TheLockIsTakenOnlyAfterTheQuestion_NeverWhenDeclined()
    {
        SeedEverything();

        Assert.Equal(1, Command("no\n", interactive: true).Run(["--purge"]));

        Assert.Equal(0, lockRuns);
        Assert.True(File.Exists(SettingsPath));
    }

    [Fact]
    public void Purge_WithNoSettingsFolder_DoesNotTakeTheLock()
    {
        Directory.Delete(SettingsFolder);
        Touch(LogFolder, "onenote-mcp-20261107T101112-4242.log");

        Assert.Equal(0, Command().Run(["--purge", "--yes"]));

        Assert.Equal(0, lockRuns);
    }

    [Fact]
    public void Purge_WithASettingsFolderButNoSettingsFiles_StillTakesTheLock()
    {
        Touch(LogFolder, "onenote-mcp-20261107T101112-4242.log");

        Assert.Equal(0, Command().Run(["--purge", "--yes"]));

        Assert.Equal(1, lockRuns);
    }

    [Fact]
    public void Purge_ASettingsFileCreatedAfterTheList_IsRemovedUnderTheLock()
    {
        // A server still running saves a grant while the user sits at the question: settings.json (and a temp file)
        // appear after the plan was listed, and are listed again under the lock.
        Touch(LogFolder, "onenote-mcp-20261107T101112-4242.log");
        var leftover = Path.Combine(SettingsFolder, ".settings.99.0123456789abcdef0123456789abcdef.tmp");

        var code = Command("purge\n", interactive: true, settingsLock: action =>
        {
            lockRuns++;
            WriteSettings();
            File.WriteAllText(leftover, "x");
            action();
        }).Run(["--purge"]);

        Assert.Equal(0, code);
        Assert.Equal(1, lockRuns);
        Assert.False(File.Exists(SettingsPath));
        Assert.False(File.Exists(leftover));
        Assert.False(Directory.Exists(SettingsFolder));
        Assert.Contains("Done.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_SettingsLockTimesOut_KeepsTheSettingsFiles_SaysSo_RemovesTheRest_Exit1()
    {
        SeedEverything();

        var code = Command(settingsLock: _ => throw new OneNoteException(ErrorCode.ComBusy, "Another OneNoteMcp process is writing settings.json.")).Run(["--purge", "--yes"]);

        Assert.Equal(1, code);
        var text = output.ToString();
        Assert.Contains("Kept settings.json and its temporary files", text, StringComparison.Ordinal);
        Assert.True(File.Exists(SettingsPath));
        Assert.True(File.Exists(Path.Combine(SettingsFolder, ".settings.1234.0123456789abcdef0123456789abcdef.tmp")));
        Assert.False(Directory.Exists(LogFolder));
        Assert.False(Directory.Exists(JournalFolder));
        Assert.True(Directory.Exists(SettingsFolder));
        Assert.Contains("Done, but", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsLock_HoldsTheSettingsMutex_WhileItsActionRuns()
    {
        bool? takenElsewhere = null;

        UninstallCommand.SettingsLock(SettingsPath)(() =>
        {
            // Another thread can't take the mutex while the action runs.
            var probe = new Thread(() =>
            {
                using var mutex = new Mutex(initiallyOwned: false, SettingsWriter.MutexName);
                try
                {
                    takenElsewhere = mutex.WaitOne(0);
                    if (takenElsewhere == true)
                    {
                        mutex.ReleaseMutex();
                    }
                }
                catch (AbandonedMutexException)
                {
                    takenElsewhere = true;
                }
            });
            probe.Start();
            probe.Join();
        });

        Assert.False(takenElsewhere);
    }

    [Fact]
    public void OtherServerProcesses_NeverListsThisProcess() =>
        Assert.DoesNotContain(Environment.ProcessId, UninstallCommand.OtherServerProcesses());

    // --- Story 2.8: the journal's temp leftovers and the decision-Q1 folder ------------------------------------------

    [Fact]
    public void Purge_RemovesJournalTempLeftovers_ButNotLookAlikes()
    {
        SeedEverything();
        var leftover = Touch(JournalFolder, "." + JournalName + ".tmp");
        var foreign = Touch(JournalFolder, JournalName + ".tmp");

        Command().Run(["--purge", "--yes"]);

        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(foreign), "only the writer's .{name}.tmp form is ours");
    }

    // --- Backlog 31: pending-write records ----------------------------------------------------------------------------

    private const string PendingName = "20261128T115900000-4242-0123456789abcdef0123456789abcdef.pending";

    [Fact]
    public void Purge_RemovesPendingWriteRecords_AndTheirEmptyFolder()
    {
        SeedEverything();
        var record = Touch(PendingFolder, PendingName);

        Assert.Equal(0, Command().Run(["--purge", "--yes"]));

        Assert.False(File.Exists(record));
        Assert.False(Directory.Exists(PendingFolder));
        Assert.False(Directory.Exists(LocalFolder));
        Assert.Contains($"Removed {record}", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_KeepsForeignFilesBesidePendingWriteRecords_WithTheFolder()
    {
        var record = Touch(PendingFolder, PendingName);
        var foreign = Touch(PendingFolder, "x" + PendingName);
        var nested = Touch(Path.Combine(PendingFolder, "sub"), PendingName);

        Command().Run(["--purge", "--yes"]);

        Assert.False(File.Exists(record));
        Assert.True(File.Exists(foreign));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Resolve_PendingWritesFollowTheTestOverrides()
    {
        var pendingDir = temp.Combine("p");
        string? SettingsOnly(string name) => name == SettingsStore.PathOverrideVariable ? SettingsPath : null;
        string? Both(string name) => name == PendingWrites.DirectoryOverrideVariable ? pendingDir : SettingsOnly(name);

        Assert.Equal(Path.Combine(SettingsFolder, "pending-writes"), UninstallPaths.Resolve(SettingsOnly).PendingWritesPath);
        Assert.Equal(pendingDir, UninstallPaths.Resolve(Both).PendingWritesPath);
    }

    // --- Story 5.6: PermanentDelete backups -----------------------------------------------------------------------------

    [Fact]
    public void Purge_RemovesBackups_AndTheBackupsFolder_WithTheJournal()
    {
        SeedEverything();
        var backups = Path.Combine(JournalFolder, JournalFiles.BackupsFolderName);
        var backup = Touch(backups, JournalFiles.BackupName(JournalName));

        Assert.Equal(0, Command().Run(["--purge", "--yes"]));

        Assert.False(File.Exists(backup));
        Assert.False(Directory.Exists(backups));
        Assert.False(Directory.Exists(JournalFolder));
    }

    [Fact]
    public void Purge_RemovesCopiesOfAttachments_AndTheFilesFolder_KeepingStrangers()
    {
        // Backlog 40.
        SeedEverything();
        var files = Path.Combine(JournalFolder, JournalFiles.FilesFolderName);
        var copy = Touch(files, JournalFiles.CopyName(JournalName, 0));
        var temporary = Touch(files, JournalFiles.CopyTempName(JournalFiles.CopyName(JournalName, 1)));

        Assert.Equal(0, Command().Run(["--purge", "--yes"]));

        Assert.False(File.Exists(copy));
        Assert.False(File.Exists(temporary));
        Assert.False(Directory.Exists(files));
        Assert.False(Directory.Exists(JournalFolder));
    }

    [Fact]
    public void Purge_KeepsForeignFilesInTheFilesFolder()
    {
        SeedEverything();
        var files = Path.Combine(JournalFolder, JournalFiles.FilesFolderName);
        var copy = Touch(files, JournalFiles.CopyName(JournalName, 0));
        var stranger = Touch(files, "0000082B.bin");

        Command().Run(["--purge", "--yes"]);

        Assert.False(File.Exists(copy));
        Assert.True(File.Exists(stranger));
        Assert.True(Directory.Exists(files));
    }

    [Fact]
    public void Purge_KeepsForeignFilesInBackups_AndNeverRecursesFurther()
    {
        SeedEverything();
        var backups = Path.Combine(JournalFolder, JournalFiles.BackupsFolderName);
        var backup = Touch(backups, JournalFiles.BackupName(JournalName));
        var foreign = Touch(backups, "Notes.one");
        var deeper = Touch(Path.Combine(backups, "nested"), JournalFiles.BackupName(JournalName));

        Command().Run(["--purge", "--yes"]);

        Assert.False(File.Exists(backup));
        Assert.True(File.Exists(foreign));
        Assert.True(File.Exists(deeper), "only the backups folder's top level is ours");
        Assert.True(Directory.Exists(backups));
    }

    [Fact]
    public void Resolve_JournalFollowsTheTestOverrides_DecisionQ1()
    {
        var journalDir = temp.Combine("j");
        string? SettingsOnly(string name) => name == SettingsStore.PathOverrideVariable ? SettingsPath : null;
        string? Both(string name) => name == JournalFiles.DirectoryOverrideVariable ? journalDir : SettingsOnly(name);

        Assert.Equal(Path.Combine(SettingsFolder, "journal"), UninstallPaths.Resolve(SettingsOnly).DefaultJournalPath);
        Assert.Equal(journalDir, UninstallPaths.Resolve(Both).DefaultJournalPath);
    }

    [Fact]
    public void Purge_WithOnlyTheSettingsAndLogOverrides_PurgesTheJournalBesideTheSettings()
    {
        WriteSettings();
        var besideSettings = Path.Combine(SettingsFolder, "journal");
        var entry = Touch(besideSettings, JournalName);
        var leftover = Touch(besideSettings, "." + JournalNameD + ".tmp");
        var resolved = UninstallPaths.Resolve(name =>
            name == SettingsStore.PathOverrideVariable ? SettingsPath
            : name == FileLog.DirectoryOverrideVariable ? LogFolder
            : null, FakeSpecialFolder);
        var command = new UninstallCommand(new StringReader(string.Empty), output, interactive: false, resolved with { SystemFolders = [] }, () => [], RecordingLock);

        var code = command.Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(File.Exists(entry));
        Assert.False(File.Exists(leftover));
        Assert.False(Directory.Exists(SettingsFolder), "the emptied journal folder and the settings folder holding it go too");
        Assert.DoesNotContain(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneNoteMcp"),
            output.ToString(),
            StringComparison.OrdinalIgnoreCase);
    }

    // --- Backlog 59 (AD-7, AD-19): the page-background marker -----------------------------------------------------------

    private string MarkerPath => Path.Combine(LocalFolder, DarkModeMarkerFile.FileName);

    private UninstallCommand CommandWithMarker(Func<DarkModeRecovery> marker) =>
        new(
            new StringReader(string.Empty),
            output,
            interactive: false,
            new UninstallPaths(SettingsPath, LogFolder, JournalFolder, [], OpenedFolder, PendingFolder, MarkerPath),
            () => [],
            RecordingLock,
            () => openNotebooks,
            _ => marker());

    private DarkModeSwitch MarkerSwitch(FakeDarkModeRegistry registry, FakeLiveness liveness, FakeClock clock) =>
        new(registry, liveness, new DarkModeMarkerFile(LocalFolder), clock);

    [Fact]
    public void Purge_PutsTheValueBack_AndRemovesTheMarker_UnderTheWriteLock()
    {
        var clock = new FakeClock();
        var registry = new FakeDarkModeRegistry { Canvas = 1 };
        var liveness = new FakeLiveness(1, DateTime.UnixEpoch);
        new DarkModeMarkerFile(LocalFolder).Write(new DarkModeMarker(200, DateTime.UnixEpoch.AddDays(1), clock.GetUtcNow().UtcDateTime, null));
        var writeLock = new WriteLock($@"Local\OneNoteMcp.Test.{Guid.NewGuid():N}");

        var code = CommandWithMarker(() => MarkerSwitch(registry, liveness, clock).RecoverUnderLockAsync(writeLock, TimeSpan.FromSeconds(1), CancellationToken.None).GetAwaiter().GetResult())
            .Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.False(File.Exists(MarkerPath));
        Assert.Null(registry.Canvas); // it was missing before the switch
        Assert.Contains("Removed " + MarkerPath, output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(LocalFolder), "the emptied OneNoteMcp folder goes too");
    }

    [Theory]
    [InlineData(DarkModeRecovery.LeftForLiveOwner, "a running OneNoteMcp")]
    [InlineData(DarkModeRecovery.LockBusy, "another OneNoteMcp write is in progress")]
    [InlineData(DarkModeRecovery.PutBackFailed, "View › Switch Background")]
    public void Purge_KeepsTheMarker_SaysWhy_AndExits1(DarkModeRecovery result, string why)
    {
        var marker = Touch(LocalFolder, DarkModeMarkerFile.FileName);
        var other = Touch(LogFolder, "onenote-mcp-20261107.log");

        var code = CommandWithMarker(() => result).Run(["--purge", "--yes"]);

        Assert.Equal(1, code);
        Assert.True(File.Exists(marker));
        Assert.False(File.Exists(other), "the other files are still removed");
        var text = output.ToString();
        Assert.Contains("Kept " + marker, text, StringComparison.Ordinal);
        Assert.Contains(why, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_AMarkerGoneMeanwhile_SaysSo_WithoutClaimingAPutBack()
    {
        var marker = Touch(LocalFolder, DarkModeMarkerFile.FileName);

        var code = CommandWithMarker(() =>
        {
            File.Delete(marker);
            return DarkModeRecovery.NoMarker;
        }).Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        var text = output.ToString();
        Assert.Contains(marker + " was already gone.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("put back", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_ListsTheMarker_BeforeTheQuestion()
    {
        Touch(LocalFolder, DarkModeMarkerFile.FileName);
        var command = new UninstallCommand(
            new StringReader("no\n"),
            output,
            interactive: true,
            new UninstallPaths(SettingsPath, LogFolder, JournalFolder, [], OpenedFolder, PendingFolder, MarkerPath),
            () => [],
            RecordingLock,
            () => openNotebooks,
            _ => throw new InvalidOperationException("not asked: nothing is removed after a no"));

        Assert.Equal(1, command.Run(["--purge"]));
        Assert.Contains(MarkerPath, output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(MarkerPath));
    }

    [Fact]
    public void Resolve_PutsTheMarkerInTheOverrideFolder()
    {
        var folder = temp.Combine("dark");

        var resolved = UninstallPaths.Resolve(name => name == DarkModeMarkerFile.DirectoryOverrideVariable ? folder : null);

        Assert.Equal(Path.Combine(folder, DarkModeMarkerFile.FileName), resolved.DarkModeMarkerPath);
    }

    // --- Story #260 (AD-10, AD-19): the shared folder and the old folders -----------------------------------------------

    /// <summary>Made-up Windows folders under the temp folder: no test reaches the real profile or AppData.</summary>
    private string FakeSpecialFolder(Environment.SpecialFolder folder) => folder switch
    {
        Environment.SpecialFolder.UserProfile => temp.Combine("Profile"),
        Environment.SpecialFolder.ApplicationData => temp.Combine("Roaming"),
        Environment.SpecialFolder.LocalApplicationData => temp.Combine("Local"),
        _ => temp.Combine(Path.Combine("Other", folder.ToString())),
    };

    private string SharedFolder => temp.Combine(Path.Combine("Profile", ".onenote-mcp"));

    /// <summary>The new layout: everything in the shared folder, with the old Roaming and Local folders as the extras.</summary>
    private UninstallCommand SharedCommand(Func<string, DarkModeRecovery>? marker = null) =>
        new(
            new StringReader(string.Empty),
            output,
            interactive: false,
            new UninstallPaths(
                Path.Combine(SharedFolder, "settings.json"),
                Path.Combine(SharedFolder, "logs"),
                Path.Combine(SharedFolder, "journal"),
                [],
                Path.Combine(SharedFolder, "opened"),
                Path.Combine(SharedFolder, "pending-writes"),
                Path.Combine(SharedFolder, DarkModeMarkerFile.FileName),
                PurgeFolders.From(FakeSpecialFolder)),
            () => [],
            RecordingLock,
            () => openNotebooks,
            marker);

    [Fact]
    public void Purge_ClearsTheSharedFolder_AndBothOldFolders()
    {
        var files = new[]
        {
            Touch(SharedFolder, "settings.json"),
            Touch(Path.Combine(SharedFolder, "journal"), JournalName),
            Touch(Path.Combine(SharedFolder, "logs"), "onenote-mcp-20261206.log"),
            Touch(SettingsFolder, "settings.json"),
            Touch(SettingsFolder, ".settings.1.0123456789abcdef0123456789abcdef.tmp"),
            Touch(JournalFolder, JournalNameD),
            Touch(Path.Combine(JournalFolder, "backups"), JournalName[..^".json.gz".Length] + ".one"),
            Touch(LogFolder, "onenote-mcp-20261101.log"),
            Touch(PendingFolder, PendingName),
        };
        var oldCopy = OpenedCopy("Old 20261101-100000");

        var code = SharedCommand().Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.All(files, f => Assert.False(File.Exists(f), f));
        Assert.False(Directory.Exists(oldCopy));
        Assert.False(Directory.Exists(SharedFolder), "the emptied .onenote-mcp folder goes");
        Assert.False(Directory.Exists(SettingsFolder), "the emptied old Roaming folder goes");
        Assert.False(Directory.Exists(LocalFolder), "the emptied old Local folder goes");
        Assert.True(Directory.Exists(temp.Combine("Profile")), "the profile itself stays");
        Assert.True(Directory.Exists(temp.Combine("Roaming")));
        Assert.True(Directory.Exists(temp.Combine("Local")));
        Assert.Contains(Path.Combine(SettingsFolder, "settings.json"), seenUnderLock);
    }

    [Fact]
    public void Purge_BeforeAnyCopy_AlsoClearsTheJournalTheOldSettingsName()
    {
        var custom = temp.Combine("CustomJournal");
        WriteSettings(custom); // the old %APPDATA%\OneNoteMcp\settings.json
        var entry = Touch(custom, JournalName);

        Assert.Equal(0, SharedCommand().Run(["--purge", "--yes"]));

        Assert.False(File.Exists(entry));
    }

    [Fact]
    public void Purge_KeepsForeignFiles_InTheOldFolders()
    {
        var foreign = Touch(LocalFolder, "mine.txt");
        Touch(LogFolder, "onenote-mcp-20261101.log");

        Assert.Equal(0, SharedCommand().Run(["--purge", "--yes"]));

        Assert.True(File.Exists(foreign));
        Assert.Contains("Kept " + LocalFolder, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Purge_SendsTheOldFoldersMarker_ThroughTheMarkerStep_WithItsOwnPath()
    {
        var oldMarker = Touch(LocalFolder, DarkModeMarkerFile.FileName);
        var newMarker = Touch(SharedFolder, DarkModeMarkerFile.FileName);
        var asked = new List<string>();

        var code = SharedCommand(path =>
        {
            asked.Add(path);
            File.Delete(path);
            return DarkModeRecovery.NoMarker;
        }).Run(["--purge", "--yes"]);

        Assert.Equal(0, code);
        Assert.Equal(new[] { newMarker, oldMarker }.Order(StringComparer.OrdinalIgnoreCase), asked.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Resolve_WithTheSettingsOverride_StillNamesTheDefaultAndOldFolders()
    {
        var resolved = UninstallPaths.Resolve(name => name == SettingsStore.PathOverrideVariable ? SettingsPath : null, FakeSpecialFolder);

        Assert.Equal(SettingsPath, resolved.SettingsPath);
        Assert.Equal(new PurgeFolders(SharedFolder, SettingsFolder, LocalFolder), resolved.OtherFolders);
    }

    [Fact]
    public void Resolve_DefaultsAreInTheSharedFolder()
    {
        var resolved = UninstallPaths.Resolve(_ => null);
        var shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".onenote-mcp");

        Assert.Equal(Path.Combine(shared, "settings.json"), resolved.SettingsPath);
        Assert.Equal(Path.Combine(shared, "journal"), resolved.DefaultJournalPath);
        Assert.Equal(Path.Combine(shared, "logs"), resolved.LogDirectory);
        Assert.Equal(Path.Combine(shared, "opened"), resolved.OpenedCopiesPath);
        Assert.Equal(Path.Combine(shared, "pending-writes"), resolved.PendingWritesPath);
        Assert.Equal(Path.Combine(shared, DarkModeMarkerFile.FileName), resolved.DarkModeMarkerPath);
    }
}
