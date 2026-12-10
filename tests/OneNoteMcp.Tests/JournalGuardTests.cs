using System.Diagnostics;
using System.Text.Json;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Server.Hooks;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>AD-6's plugin guard over the recovery journal (backlog 41): writes to it and shell commands naming it are denied, except one plain copy of a backup out.</summary>
public sealed class JournalGuardTests : IDisposable
{
    private const string SettingsPath = @"C:\Users\someone\AppData\Roaming\OneNoteMcp\settings.json";
    private const string Moved = @"C:\Data\Moved\journal";
    private const string Name = "20261107T101112123-77-0123456789abcdef0123456789abcdef";
    private const string Backup = Moved + @"\backups\" + Name + ".one";

    private const string Profile = @"C:\Users\someone";
    private const string Own = Profile + @"\AppData\Local\OneNoteMcp";

    // Made up, so no check looks at the real user's folders.
    private static readonly GuardFolders Folders = new(
        Profile + @"\AppData\Local", Profile + @"\AppData\Roaming", Profile, [Profile, Profile + @"\AppData\Local", Profile + @"\AppData\Roaming"]);

    private readonly string temp = Directory.CreateTempSubdirectory("onenote-mcp-guard-").FullName;

    public void Dispose()
    {
        // A junction goes first, so the recursive delete never follows it.
        var link = Path.Combine(temp, "link");
        if (Directory.Exists(link))
        {
            Directory.Delete(link);
        }

        Directory.Delete(temp, recursive: true);
    }

    private static string? Decide(string tool, object input, string? journal = Moved, string settings = SettingsPath) =>
        SettingsGuard.Decide(
            JsonSerializer.Serialize(new { tool_name = tool, tool_input = input }), settings, journal is null ? null : () => journal, Folders);

    private static string? Shell(string tool, string command, string? journal = Moved, string settings = SettingsPath) => Decide(tool, new { command }, journal, settings);

    private static string? Write(string path, string? journal = Moved, string tool = "Write") => Decide(tool, new { file_path = path, content = "x" }, journal);

    [Theory]
    [InlineData("Edit")]
    [InlineData("Write")]
    [InlineData("MultiEdit")]
    public void FileWrites_InAJournalFolder_AreDenied(string tool)
    {
        foreach (var folder in new[] { Moved, Moved.ToUpperInvariant(), Moved.Replace('\\', '/'), Path.Combine(Own, "journal"), Moved + @"\..\journal" })
        {
            Assert.Equal(JournalGuard.Reason, Write(folder + "\\" + Name + ".json.gz", tool: tool));
            Assert.Equal(JournalGuard.Reason, Write(folder + "/anything.txt", tool: tool));
            Assert.Equal(JournalGuard.Reason, Write(folder + @".\anything.txt", tool: tool));
            Assert.Equal(JournalGuard.Reason, Write(folder + @"\backups\" + Name + ".one", tool: tool));
        }
    }

    [Fact]
    public void NotebookEdit_InAJournalFolder_IsDenied() =>
        Assert.Equal(JournalGuard.Reason, Decide("NotebookEdit", new { notebook_path = Moved + @"\a.ipynb" }));

    [Fact]
    public void FileWrites_NamingThisUsersFolderByVariable_AreDenied()
    {
        // This user's own folders, compared as text only.
        var input = JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = @"%LOCALAPPDATA%\OneNoteMcp\journal\x" } });
        Assert.Equal(JournalGuard.Reason, SettingsGuard.Decide(input, SettingsPath));
    }

    [Fact]
    public void Reads_AreNotGuarded()
    {
        Assert.Null(Decide("Read", new { file_path = Moved + @"\x" }));
        Assert.Null(Decide("Glob", new { pattern = "*", path = Moved }));
    }

    [Theory]
    [InlineData(@"C:\Data\Moved\journal-old\a.txt")]
    [InlineData(@"C:\Data\Moved\journal2\a.txt")]
    [InlineData(@"C:\Data\Moved\a.txt")]
    [InlineData(@"%LOCALAPPDATA%\OneNoteMcp-backup\journal\a.txt")]
    [InlineData(@"%LOCALAPPDATA%\OneNoteMcp\logs\a.log")]
    public void FileWrites_BesideTheJournal_AreAllowed(string path) => Assert.Null(Write(path));

    [Theory]
    [InlineData("Bash", "rm -rf \"$LOCALAPPDATA/OneNoteMcp/journal\"")]
    [InlineData("Bash", "ls $LOCALAPPDATA/onenotemcp/JOURNAL")]
    [InlineData("Bash", "cat \"${LOCALAPPDATA}\"/OneNoteMcp/journal/x.json.gz")]
    [InlineData("Bash", "cd ~/AppData/Local/OneNoteMcp/journal")]
    [InlineData("Bash", "ls /c/Users/other/AppData/Local/OneNoteMcp/journal/backups")]
    [InlineData("Bash", "cmd /c \"del %LOCALAPPDATA%\\OneNoteMcp\\journal\\x\"")]
    [InlineData("PowerShell", "Get-ChildItem $env:LOCALAPPDATA\\OneNoteMcp\\journal")]
    [InlineData("PowerShell", "Remove-Item \"${env:LOCALAPPDATA}\\OneNoteMcp\\journal\\*\"")]
    [InlineData("Bash", "ls C:/Data/Moved/journal")]
    [InlineData("Bash", "ls \"C:\\\\Data\\\\Moved\\\\journal\"")]
    [InlineData("Bash", "touch /c/Data/Moved/journal/x")]
    [InlineData("Bash", "touch /mnt/c/data/moved/journal/x")]
    [InlineData("Bash", "touch /cygdrive/c/data/moved/journal/x")]
    [InlineData("PowerShell", "Set-Content 'C:\\Data\\Moved\\journal\\x' 1")]
    [InlineData("Bash", "git commit -m \"entries in C:/Data/Moved/journal\"")]
    public void ShellCommands_NamingAJournalFolder_AreDenied_ReadsToo(string tool, string command) =>
        Assert.Equal(JournalGuard.Reason, Shell(tool, command));

    // Finding 1 (review of b120246): plain forms of the default folder.
    [Theory]
    [InlineData("PowerShell", "rm -r (Join-Path $env:LOCALAPPDATA 'OneNoteMcp\\journal')")]
    [InlineData("PowerShell", "rm -r (Join-Path $env:LOCALAPPDATA OneNoteMcp journal)")]
    [InlineData("PowerShell", "rm -r (Join-Path -Path $env:LOCALAPPDATA -ChildPath 'OneNoteMcp' -AdditionalChildPath 'journal','backups')")]
    [InlineData("PowerShell", "rm -r (Join-Path (Join-Path $env:LOCALAPPDATA 'OneNoteMcp') 'journal')")]
    [InlineData("PowerShell", "rm -r (Join-Path $env:LOCALAPPDATA OneNoteMcp)")]
    [InlineData("PowerShell", "rm -r ([IO.Path]::Combine($env:LOCALAPPDATA, 'OneNoteMcp', 'journal'))")]
    [InlineData("Bash", "python -c \"import os; os.listdir(os.path.join(os.environ['LOCALAPPDATA'], 'OneNoteMcp', 'journal'))\"")]
    [InlineData("PowerShell", "rm -r \"$($env:LOCALAPPDATA)\\OneNoteMcp\\journal\"")]
    [InlineData("PowerShell", "rm -r \"$($env:LOCALAPPDATA)\\OneNoteMcp\"")]
    [InlineData("PowerShell", "rm -r $env:APPDATA\\..\\Local\\OneNoteMcp\\journal")]
    [InlineData("Bash", "rm -r \"$APPDATA/../Local/OneNoteMcp\"")]
    [InlineData("Bash", "cd \"$LOCALAPPDATA\" && rm -rf OneNoteMcp/journal")]
    [InlineData("Bash", "cd \"$LOCALAPPDATA\" && rm -rf \"OneNoteMcp\"/\"journal\"")]
    // Finding 5.
    [InlineData("Bash", "ls $LOCALAPPDATA/OneNoteMcp/./journal")]
    [InlineData("Bash", "ls $LOCALAPPDATA/OneNoteMcp/logs/../journal")]
    [InlineData("Bash", "ls $LOCALAPPDATA/OneNoteMcp/logs/a/../../journal")]
    [InlineData("Bash", "rm -r $LOCALAPPDATA/OneNoteMcp/logs/..")]
    [InlineData("PowerShell", "rm -r \"$env:LOCALAPPDATA\\OneNoteMcp\\journal.\"")]
    [InlineData("PowerShell", "rm 'C:\\Data\\Moved\\journal.\\x'")]
    [InlineData("Bash", "rm C:/Data/./Moved/x/../journal/y")]
    public void ShellCommands_InOtherPlainForms_AreDenied(string tool, string command) => Assert.Equal(JournalGuard.Reason, Shell(tool, command));

    [Theory]
    [InlineData("tar -C/d/Journal -xf x.tar")]
    [InlineData("tar --directory=/d/Journal -xf x.tar")]
    public void ShellCommands_WithTheFolderAgainstAnOption_AreDenied(string command) => Assert.Equal(JournalGuard.Reason, Shell("Bash", command, @"D:\Journal"));

    // Finding 2: a moved journal under the profile, named through a variable.
    [Theory]
    [InlineData("Bash", "ls ~/Notes/journal", "\\Notes\\journal")]
    [InlineData("Bash", "ls $HOME/Notes/journal", "\\Notes\\journal")]
    [InlineData("Bash", "ls \"${HOME}\"/Notes/journal", "\\Notes\\journal")]
    [InlineData("Bash", "ls \"$USERPROFILE/Notes/journal\"", "\\Notes\\journal")]
    [InlineData("PowerShell", "ls $env:USERPROFILE\\Notes\\journal", "\\Notes\\journal")]
    [InlineData("PowerShell", "ls \"$($env:USERPROFILE)\\Notes\\journal\"", "\\Notes\\journal")]
    [InlineData("PowerShell", "ls (Join-Path $HOME 'Notes' 'journal')", "\\Notes\\journal")]
    [InlineData("Bash", "cmd /c \"dir %USERPROFILE%\\Notes\\journal\"", "\\Notes\\journal")]
    [InlineData("Bash", "ls $LOCALAPPDATA/Notes/journal", "\\AppData\\Local\\Notes\\journal")]
    [InlineData("PowerShell", "ls ${env:LOCALAPPDATA}\\Notes\\journal", "\\AppData\\Local\\Notes\\journal")]
    [InlineData("Bash", "ls $APPDATA/Notes/journal", "\\AppData\\Roaming\\Notes\\journal")]
    [InlineData("Bash", "cmd /c \"dir %APPDATA%\\Notes\\journal\"", "\\AppData\\Roaming\\Notes\\journal")]
    [InlineData("Bash", "ls ~/AppData/Local/Notes/journal", "\\AppData\\Local\\Notes\\journal")]
    public void ShellCommands_NamingAMovedJournalByVariable_AreDenied(string tool, string command, string below) =>
        Assert.Equal(JournalGuard.Reason, Shell(tool, command, Profile + below));

    // Finding 3: a moved folder with a space, escaped or partly quoted.
    [Theory]
    [InlineData("Bash", "ls C:/My\\ Data/the\\ journal")]
    [InlineData("Bash", "ls /c/My\\ Data/the\\ journal/x")]
    [InlineData("PowerShell", "ls C:\\My` Data\\the` journal")]
    [InlineData("Bash", "ls C:/\"My Data\"/'the journal'/x")]
    [InlineData("Bash", "ls C:/My' 'Data/the\" \"journal")]
    [InlineData("PowerShell", "ls (Join-Path 'C:\\My Data' 'the journal')")]
    [InlineData("Bash", "ls \"C:/My Data/the journal\"")]
    public void ShellCommands_NamingAMovedJournalWithASpace_AreDenied(string tool, string command) =>
        Assert.Equal(JournalGuard.Reason, Shell(tool, command, @"C:\My Data\the journal"));

    // Finding 4: a device-prefixed journal.path, or tool path.
    [Theory]
    [InlineData("\\\\?\\C:\\Data\\Moved\\journal")]
    [InlineData("\\\\.\\C:\\Data\\Moved\\journal")]
    [InlineData("//?/C:/Data/Moved/journal")]
    [InlineData("C:\\Data\\Moved\\journal")]
    public void ADevicePrefix_InJournalPathOrATool_ChangesNothing(string journal)
    {
        foreach (var prefix in new[] { string.Empty, @"\\?\", @"\\.\", "//?/" })
        {
            Assert.Equal(JournalGuard.Reason, Write(prefix + @"C:\Data\Moved\journal\x", journal));
            Assert.Equal(JournalGuard.Reason, Write(prefix + @"C:\Data\Moved\other\..\journal\x", journal));
            Assert.Equal(JournalGuard.Reason, Shell("PowerShell", "rm '" + prefix + "C:\\Data\\Moved\\journal\\x'", journal));
            Assert.Null(Write(prefix + @"C:\Data\Moved\journal-old\x", journal));
        }

        Assert.Null(Shell("PowerShell", Fill("Copy-Item '{src}' '{dst}'"), journal));
    }

    [Fact]
    public void ADevicePrefix_OnAUncOrABroadJournal_ChangesNothing()
    {
        Assert.Equal(JournalGuard.Reason, Write(@"\\server\share\a\journal\x", @"\\?\UNC\server\share\a\journal"));
        Assert.Equal(JournalGuard.Reason, Write(@"\\?\UNC\server\share\a\journal\x", @"\\server\share\a\journal"));
        Assert.Null(Shell("Bash", "ls C:/Data", @"\\?\C:" + "\\"));
        Assert.Equal(JournalGuard.Reason, Write("C:\\" + Name + ".json.gz", @"\\?\C:" + "\\"));
    }

    // Wrong refusals the wider matching must not bring.
    [Theory]
    [InlineData("Bash", "cat src/OneNoteMcp.Core/Journal/JournalStore.cs")]
    [InlineData("Bash", "ls D:/repo/OneNoteMcp.Core/Journal ../OneNoteMcp.Tests/journal")]
    [InlineData("Bash", "ls OneNoteMcp/journal-old OneNoteMcp/journal2 OneNoteMcp/journal.md")]
    [InlineData("Bash", "ls my-OneNoteMcp/journal")]
    [InlineData("Bash", "cd \"$LOCALAPPDATA\" && ls OneNoteMcp/logs")]
    [InlineData("PowerShell", "ls (Join-Path $env:LOCALAPPDATA 'OneNoteMcp\\logs')")]
    [InlineData("PowerShell", "ls (Join-Path $env:LOCALAPPDATA OneNoteMcp logs)")]
    [InlineData("PowerShell", "ls (Join-Path $env:LOCALAPPDATA OneNoteMcp journal-old)")]
    [InlineData("PowerShell", "Join-Path $repo src OneNoteMcp.Core Journal")]
    [InlineData("Bash", "ls ~/journal ~/Data/Moved/journal")]
    [InlineData("Bash", "echo OneNoteMcp keeps a journal")]
    [InlineData("Bash", "ls C:/Data/Moved/journal.md")]
    public void ShellCommands_ThatOnlyLookSimilar_AreAllowed(string tool, string command) => Assert.Null(Shell(tool, command));

    // Second review: a separate ".." argument isn't the parent of the name before it.
    [Theory]
    [InlineData("Bash", "cp -r ~/Notes/journal ../..")]
    [InlineData("Bash", "rm -rf $HOME/Notes/journal ../../x")]
    [InlineData("Bash", "cp -r ~/Notes/journal a/../../x")]
    [InlineData("Bash", "bash -c \"cp -r ~/Notes/journal ../..\"")]
    [InlineData("Bash", "bash -c \"cp -r ~/Notes/journal a/../../x\"")]
    [InlineData("Bash", "cp -r $LOCALAPPDATA/OneNoteMcp/logs/../journal ../../x")]
    [InlineData("PowerShell", "copy -r (Join-Path $env:LOCALAPPDATA OneNoteMcp) ..\\..\\x")]
    [InlineData("PowerShell", "copy -r (Join-Path $HOME Notes journal) ..\\..\\x")]
    public void ANamedJournal_BeforeAParentArgument_IsDenied(string tool, string command) =>
        Assert.Equal(JournalGuard.Reason, Shell(tool, command, Profile + @"\Notes\journal"));

    // Last review round: lists, quoted separators, and both readings of a quoted "x ..".
    [Theory]
    [InlineData("PowerShell", "rm ~/Notes/x/../journal,../../x")]
    [InlineData("Bash", "ls ~/Notes/\"a;b\"/../journal")]
    [InlineData("Bash", "ls ~/Notes/'a & b'/../journal")]
    [InlineData("Bash", "ls \"$HOME/Notes/a|b/../journal\"")]
    [InlineData("Bash", "ls ~/Notes/'a<b>c'/../journal")]
    [InlineData("PowerShell", "ls \"$HOME\\Notes\\a, b\\..\\journal\"")]
    [InlineData("Bash", "ls ~/Notes/'a\tb'/../journal")]
    [InlineData("Bash", "ls ~/Notes/'a\nb'/../journal")]
    [InlineData("Bash", "ls \"$HOME/Notes/a ../../journal\"")]
    [InlineData("Bash", "bash -c \"cp -r $LOCALAPPDATA/OneNoteMcp/logs/../journal ../../x\"")]
    [InlineData("Bash", "bash -c \"cd /x;ls ~/Notes/journal\"")]
    [InlineData("Bash", "bash -c \"ls ~/Notes/x/../journal;ls ../../y\"")]
    public void ANamedJournal_WithListsOrQuotedSeparators_IsDenied(string tool, string command) =>
        Assert.Equal(JournalGuard.Reason, Shell(tool, command, Profile + @"\Notes\journal"));

    [Theory]
    [InlineData("bash -c \"cp -r src/a ../../x && ls ../..\"")]
    [InlineData("git commit -m \"move a, b; c ../../d\"")]
    [InlineData("cp ~/Notes/a,../../x .")]
    [InlineData("ls \"a;b\"/../c")]
    [InlineData("cp 'C:/My Data/../x' \"../../y\"")]
    public void OrdinaryCommandsWithParents_AreAllowed(string command) =>
        Assert.Null(Shell("Bash", command, Profile + @"\Notes\journal"));

    [Theory]
    [InlineData("cp -r /d/My\\ Journal ../../x")]
    [InlineData("cp -r '/d/Some Folder/../My Journal' x")]
    [InlineData("cp -r /d/Some\\ Folder/../My\\ Journal ../../x")]
    public void AJournalWithASpace_BeforeOrAfterAParent_IsDenied(string command) =>
        Assert.Equal(JournalGuard.Reason, Shell("Bash", command, @"D:\My Journal"));

    [Theory]
    [InlineData("cp $LOCALAPPDATA/OneNoteMcp/logs/a.log ../../..")]
    [InlineData("cp -r $LOCALAPPDATA/OneNoteMcp/logs ../..")]
    [InlineData("cp $LOCALAPPDATA/OneNoteMcp/logs/a.log x/../..")]
    public void ANamedLog_BeforeAParentArgument_IsAllowed(string command) => Assert.Null(Shell("Bash", command));

    [Fact]
    public void ALongWordBeforeTheJournal_StillDenies()
    {
        foreach (var length in new[] { 10_000, 250_000 })
        {
            Assert.Equal(JournalGuard.Reason, Shell("Bash", "echo " + new string('a', length) + "; cp -r ~/Notes/journal /tmp/x", Profile + @"\Notes\journal"));
        }
    }

    /// <summary>The CPU time, kernel and user, the calling thread has used so far.</summary>
    private static TimeSpan ThreadCpuTime()
    {
        Assert.True(GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user));
        return TimeSpan.FromTicks(kernel + user);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    [Theory]
    [InlineData("a")]
    [InlineData("/a")]
    [InlineData("/../")]
    [InlineData("/a/../")]
    [InlineData("a ")]
    [InlineData("a.[:")]
    [InlineData(" ")]
    [InlineData("/")]
    [InlineData(".")]
    [InlineData("/.")]
    [InlineData("\"")]
    [InlineData("' \"")]
    [InlineData("';'")]
    [InlineData("'a ../../'")]
    [InlineData("a,../")]
    [InlineData("Join-Path a ")]
    [InlineData("Join-Path \"")]
    [InlineData("(Join-Path ")]
    [InlineData("( ")]
    [InlineData("Combine(")]
    [InlineData("Combine(()")]
    [InlineData("path.join(a,")]
    [InlineData("$(")]
    [InlineData("$($a")]
    [InlineData("\\ ")]
    [InlineData("~/")]
    [InlineData("C:/")]
    [InlineData("OneNoteMcp/")]
    [InlineData("$LOCALAPPDATA/")]
    public void ALongCommand_IsDecidedQuickly(string unit)
    {
        var text = string.Concat(Enumerable.Repeat(unit, 250_000 / unit.Length));
        foreach (var command in new[] { text, "~/x " + text + " y", string.Concat(Enumerable.Repeat("/a", 40_000)) + string.Concat(Enumerable.Repeat("/..", 40_000)) })
        {
            // CPU time on this thread, not wall-clock time: a loaded machine makes the thread wait for a core and for
            // other tests' garbage collections, which stretched a 0.7 s decision past 5 s of wall time (#348). What the
            // test guards against, work that grows faster than the text, costs CPU time however busy the machine is.
            var before = ThreadCpuTime();
            Shell("Bash", command);
            var cpu = ThreadCpuTime() - before;
            Assert.True(cpu < TimeSpan.FromSeconds(5), $"{cpu} of CPU time for {command.Length} characters");
        }
    }

    [Theory]
    [InlineData("rm -rf $LOCALAPPDATA/OneNoteMcp")]
    [InlineData("rm -rf \"$LOCALAPPDATA/OneNoteMcp/\"")]
    [InlineData("rm -rf $LOCALAPPDATA/OneNoteMcp/*")]
    [InlineData("rm -rf $LOCALAPPDATA/OneNoteMcp/j*")]
    [InlineData("rm -rf $LOCALAPPDATA/OneNoteMcp/{journal,logs}")]
    [InlineData("rm -rf $LOCALAPPDATA/OneNoteMcp/. ; ls")]
    [InlineData("cd ~/AppData/Local/OneNoteMcp && rm -r journal")]
    [InlineData("cmd /c \"rd /s %LOCALAPPDATA%\\OneNoteMcp\"")]
    public void ShellCommands_NamingTheParentBare_AreDenied(string command) => Assert.Equal(JournalGuard.Reason, Shell("Bash", command));

    [Fact]
    public void ShellCommands_NamingTheParentByItsFullPath_AreDenied()
    {
        Assert.Equal(JournalGuard.Reason, Shell("PowerShell", "Remove-Item -Recurse '" + Own + "'"));
        Assert.Null(Shell("PowerShell", "Get-ChildItem '" + Own + "\\logs'"));
    }

    [Theory]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcp/logs")]
    [InlineData("ls \"$LOCALAPPDATA\"/OneNoteMcp/logs/*.log")]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcp/opened")]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcp-backup")]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcpOld/journal")]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcp/journal-old")]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcp/journal2")]
    [InlineData("ls -l C:/Users/x/AppData/Local/OneNoteMcp/OneNoteMcp.exe")]
    [InlineData("ls C:/Data/Moved/journal-old C:/Data/Moved/journal2 C:/Data/Moved")]
    [InlineData("grep -rn journal src/OneNoteMcp.Core/Journal")]
    [InlineData("git commit -m \"the journal guard\"")]
    public void ShellCommands_BesideTheJournal_AreAllowed(string command) => Assert.Null(Shell("Bash", command));

    [Fact]
    public void AMovedJournal_LeavesTheDefaultGuarded_AndIsUnguardedOnceItMovesAgain()
    {
        Assert.Equal(JournalGuard.Reason, Write(Path.Combine(Own, "journal", "x")));
        Assert.Equal(JournalGuard.Reason, Write(Moved + @"\x"));
        Assert.Null(Write(Moved + @"\x", @"C:\Data\Other"));
        Assert.Equal(JournalGuard.Reason, Write(@"C:\Data\Other\x", @"C:\Data\Other"));
    }

    [Theory]
    [InlineData("D:\\Journal")]
    [InlineData("D:\\Journal\\")]
    [InlineData("D:/Journal")]
    public void AJournalOneFolderBelowTheRoot_IsGuarded(string journal)
    {
        Assert.Equal(JournalGuard.Reason, Write(@"D:\Journal\x", journal));
        Assert.Equal(JournalGuard.Reason, Shell("Bash", "ls /d/Journal", journal));
    }

    public static TheoryData<string> BroadFolders() => new()
    {
        "C:\\",
        @"\\server\share",
        Profile,
        @"C:\Users",
        Profile + "\\AppData\\Local\\",
    };

    [Theory]
    [MemberData(nameof(BroadFolders))]
    public void ABroadJournalFolder_IsGuardedByItsFileNamesOnly(string journal)
    {
        Assert.Equal(JournalGuard.Reason, Write(Path.Combine(journal, Name + ".json.gz"), journal));
        Assert.Equal(JournalGuard.Reason, Write(Path.Combine(journal, "." + Name + ".json.gz.tmp"), journal));
        Assert.Equal(JournalGuard.Reason, Write(Path.Combine(journal, "backups", Name + ".one"), journal));
        Assert.Null(Write(Path.Combine(journal, "notes.txt"), journal));
        Assert.Null(Write(Path.Combine(journal, "sub", Name + ".json.gz"), journal));
        Assert.Null(Shell("PowerShell", "Get-ChildItem '" + journal + "'", journal));
        Assert.Equal(JournalGuard.Reason, Write(Path.Combine(Own, "journal", "x"), journal));
    }

    [Fact]
    public void AJournalSettingThatCantBeRead_LeavesTheSettingsAndTheDefaultGuarded()
    {
        static string Throws() => throw new InvalidOperationException();

        foreach (var journal in new Func<string>?[] { null, Throws, () => string.Empty, () => "C:\\bad\0path" })
        {
            string? Guard(string path) =>
                SettingsGuard.Decide(JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = path } }), SettingsPath, journal, Folders);

            Assert.Equal(SettingsGuard.Reason, Guard(SettingsPath));
            Assert.Equal(JournalGuard.Reason, Guard(Path.Combine(Own, "journal", "x")));
            Assert.Null(Guard(Moved + @"\x"));
        }
    }

    [Fact]
    public void TheSettingsChecksComeFirst_WithoutReadingTheJournalSetting()
    {
        var reads = 0;
        string? Guard(string command) => SettingsGuard.Decide(
            JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command } }),
            SettingsPath,
            () =>
            {
                reads++;
                return Moved;
            },
            Folders);

        Assert.Equal(SettingsGuard.Reason, Guard("ls C:/Data/Moved/journal $APPDATA/OneNoteMcp"));
        Assert.Equal(SettingsGuard.GrantReason, Guard("ls C:/Data/Moved/journal; OneNoteMcp grant"));
        Assert.Equal(SettingsGuard.PurgeReason, Guard("ls C:/Data/Moved/journal; OneNoteMcp uninstall"));
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"schemaVersion": 999, "journal": {"path": "C:\\Data\\Moved\\journal"}}""")]
    [InlineData("""{"schemaVersion": 1, "journal": {"path": "C:\\Data\\Moved\\journal"}, "timeouts": 3}""")]
    public void WithoutUsableSettings_OnlyTheDefaultFolderIsGuarded(string? settings)
    {
        Assert.Null(WithSettings(settings, Moved + @"\x"));
        Assert.Equal(JournalGuard.Reason, WithSettings(settings, Path.Combine(temp, "default", "x")));
    }

    [Fact]
    public void JournalPathInSettings_IsRereadAtEveryCall()
    {
        Assert.Equal(JournalGuard.Reason, WithSettings("""{"schemaVersion": 1, "journal": {"path": "C:\\Data\\Moved\\journal"}}""", Moved + @"\x"));
        Assert.Null(WithSettings("""{"schemaVersion": 1, "journal": {"path": "C:\\Data\\Other"}}""", Moved + @"\x"));
    }

    private string? WithSettings(string? settings, string path)
    {
        var file = Path.Combine(temp, "settings", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (settings is not null)
        {
            File.WriteAllText(file, settings);
        }

        var input = JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = path } });
        return SettingsGuard.Decide(input, file, () => new SettingsStore(file, Path.Combine(temp, "default")).Read().Journal.Path, Folders);
    }

    // ---- The one allowed command ({src}: a backup; {dst}: a new file in the local folder {dir}).

    [Theory]
    [InlineData("Bash", "cp '{src}' '{dst}'")]
    [InlineData("Bash", "cp \"{src}\" \"{dst}\"")]
    [InlineData("Bash", "cp {src/} {dst/}")]
    [InlineData("Bash", "cp  '{src}'   '{dst}'")]
    [InlineData("Bash", "cp /c/Data/Moved/journal/backups/" + Name + ".one '{dst}'")]
    [InlineData("Bash", "cp '{src}' '{dir}\\My copy (1).one'")]
    [InlineData("Bash", "cp '{src}' '{dir}'")]
    [InlineData("Bash", "cp '{src}' '{dir/}/'")]
    [InlineData("PowerShell", "Copy-Item '{src}' '{dst}'")]
    [InlineData("PowerShell", "copy-item {src} {dst}")]
    [InlineData("PowerShell", "cp \"{src}\" \"{dst}\"")]
    [InlineData("PowerShell", "copy '{src}' '{dst}'")]
    [InlineData("PowerShell", "cpi '{src/}' '{dst/}'")]
    [InlineData("PowerShell", "Copy-Item -Path '{src}' -Destination '{dst}'")]
    [InlineData("PowerShell", "Copy-Item -Destination '{dst}' -LiteralPath '{src}'")]
    [InlineData("PowerShell", "Copy-Item -destination '{dst}' '{src}'")]
    public void OnePlainCopyOfABackupOut_IsAllowed(string tool, string command) => Assert.Null(Shell(tool, Fill(command)));

    [Theory]
    // Chaining, pipes, redirects, substitution, variables, escapes, comments.
    [InlineData("Bash", "cp '{src}' '{dst}'; rm x")]
    [InlineData("Bash", "cp '{src}' '{dst}' && rm x")]
    [InlineData("Bash", "cp '{src}' '{dst}' || rm x")]
    [InlineData("Bash", "cp '{src}' '{dst}' &")]
    [InlineData("Bash", "cp '{src}' '{dst}' | tee x")]
    [InlineData("Bash", "cp '{src}' '{dst}' > x")]
    [InlineData("Bash", "cp '{src}' '{dst}' 2>x")]
    [InlineData("Bash", "cp '{src}' '{dst}' < x")]
    [InlineData("Bash", "cp '{src}' '{dst}'\nrm x")]
    [InlineData("Bash", "cp '{src}' '{dst}'\r\nrm x")]
    [InlineData("Bash", "cp '{src}' '{dst}'\n")]
    [InlineData("Bash", "cp '{src}'\t'{dst}'")]
    [InlineData("Bash", "cp '{src}' '{dst}' # note")]
    [InlineData("Bash", "cp '{src}' $(echo x)")]
    [InlineData("Bash", "cp '{src}' \"$(echo x)\"")]
    [InlineData("Bash", "cp '{src}' `echo x`")]
    [InlineData("Bash", "cp '{src}' \"$HOME/x.one\"")]
    [InlineData("Bash", "cp '{src}' ~/x.one")]
    [InlineData("Bash", "(cp '{src}' '{dst}')")]
    [InlineData("Bash", "cp \\\n '{src}' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item '{src}' '{dst}' ; ls")]
    [InlineData("PowerShell", "Copy-Item '{src}' '{dst}' `\n -Force")]
    [InlineData("PowerShell", "Copy-Item '{src}' \"$env:TEMP\\x.one\"")]
    [InlineData("PowerShell", "Copy-Item '{src}' (Join-Path C:\\ x)")]
    [InlineData("PowerShell", "& Copy-Item '{src}' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item @args '{src}' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item '{src}' '{dst}' \x2013Force")]
    [InlineData("PowerShell", "Copy-Item \x2018{src}\x2019 '{dst}'")]
    [InlineData("PowerShell", "Copy-Item '{src}' \x201C{dst}\x201D")]
    // Wildcards, braces and lists.
    [InlineData("Bash", "cp C:/Data/Moved/journal/backups/*.one '{dst}'")]
    [InlineData("Bash", "cp '{src}' C:/Data/{a,b}.one")]
    [InlineData("PowerShell", "Copy-Item 'C:\\Data\\Moved\\journal\\backups\\*' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item '{src}','{src}' '{dst}'")]
    // Quotes.
    [InlineData("Bash", "cp '{src}'x '{dst}'")]
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\'\"backups\\{name}.one\" '{dst}'")]
    [InlineData("Bash", "cp '{src}' '{dst}")]
    [InlineData("Bash", "cp \"{src}\" \"C:\\\\Data\\\\x.one\"")]
    [InlineData("Bash", "cp \"{src}\" \"C:\\Data\\\" x")]
    [InlineData("Bash", "cp {src} '{dst}'")]
    [InlineData("PowerShell", "'Copy-Item' '{src}' '{dst}'")]
    // Operands and options.
    [InlineData("Bash", "cp '{src}'")]
    [InlineData("Bash", "cp '{src}' '{src}' '{dir}'")]
    [InlineData("Bash", "cp '{src}' C:/Data/x.one '{dir}'")]
    [InlineData("Bash", "cp -f '{src}' '{dst}'")]
    [InlineData("Bash", "cp -- '{src}' '{dst}'")]
    [InlineData("Bash", "cp '{src}' '{dst}' -t")]
    [InlineData("Bash", "cp '{src}' '-t' '{dir}'")]
    [InlineData("Bash", "cp --target-directory='{dir}' '{src}'")]
    [InlineData("Bash", "cp --target-directory '{dir}' '{src}'")]
    [InlineData("Bash", "cp /y '{src}' '{dst}'")]
    [InlineData("PowerShell", "copy /y '{src}' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item '{src}' '{dst}' -Force")]
    [InlineData("PowerShell", "Copy-Item '{src}' '{dst}' -Recurse")]
    [InlineData("PowerShell", "Copy-Item '{src}' -Dest '{dst}'")]
    [InlineData("PowerShell", "Copy-Item -Path:'{src}' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item -Path '{src}' -LiteralPath '{src}' -Destination '{dst}'")]
    [InlineData("PowerShell", "Copy-Item -Path '{src}' -Destination '{dst}' -Destination '{dst}'")]
    [InlineData("PowerShell", "Copy-Item -Path '{src}' -Destination")]
    [InlineData("PowerShell", "Copy-Item -ToSession '{src}' '{dst}'")]
    [InlineData("PowerShell", "Copy-Item -Path '{dst}' -Destination '{src}'")]
    // Other verbs, and one shell's verb in the other.
    [InlineData("Bash", "mv '{src}' '{dst}'")]
    [InlineData("Bash", "copy '{src}' '{dst}'")]
    [InlineData("Bash", "Copy-Item '{src}' '{dst}'")]
    [InlineData("Bash", "CP '{src}' '{dst}'")]
    [InlineData("Bash", "command cp '{src}' '{dst}'")]
    [InlineData("Bash", "A=b cp '{src}' '{dst}'")]
    [InlineData("Bash", "/usr/bin/cp '{src}' '{dst}'")]
    [InlineData("PowerShell", "Move-Item '{src}' '{dst}'")]
    [InlineData("PowerShell", "xcopy '{src}' '{dst}'")]
    // Sources that aren't one backup file directly in backups.
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\{name}.json.gz' '{dst}'")]
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\backups\\{name}.json.gz' '{dst}'")]
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\backups\\x.one' '{dst}'")]
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\backups' '{dst}'")]
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\backups\\..\\backups\\{name}.one' '{dst}'")]
    [InlineData("Bash", "cp 'C:\\Data\\Moved\\journal\\backups\\sub\\{name}.one' '{dst}'")]
    [InlineData("Bash", "cp '{dst}' '{src}'")]
    // Targets.
    [InlineData("Bash", "cp '{src}' 'C:\\Data\\Moved\\journal'")]
    [InlineData("Bash", "cp '{src}' '/c/data/moved/JOURNAL/{name}.json.gz'")]
    [InlineData("Bash", "cp '{src}' 'C:\\Data\\Moved\\journal\\backups\\x.one'")]
    [InlineData("Bash", "cp '{src}' '{own}'")]
    [InlineData("Bash", "cp '{src}' '{own}\\logs\\x.one'")]
    [InlineData("Bash", "cp '{src}' '{own}\\journal\\x.one'")]
    [InlineData("Bash", "cp '{src}' 'C:\\Data\\Other\\..\\Moved\\journal\\x'")]
    [InlineData("Bash", "cp '{src}' 'C:\\Data\\Moved\\journal.\\x'")]
    [InlineData("Bash", "cp '{src}' 'C:\\Data\\Moved\\journal \\x'")]
    [InlineData("Bash", "cp '{src}' 'C:\\Data\\x.one:stream'")]
    [InlineData("Bash", "cp '{src}' 'C:x.one'")]
    [InlineData("Bash", "cp '{src}' 'x.one'")]
    [InlineData("Bash", "cp '{src}' .")]
    [InlineData("Bash", "cp '{src}' /tmp/x.one")]
    [InlineData("Bash", "cp '{src}' /mnt/c/Data/x.one")]
    [InlineData("Bash", "cp '{src}' //server/share/x.one")]
    [InlineData("PowerShell", "cp '{src}' '\\\\server\\share\\x.one'")]
    [InlineData("PowerShell", "cp '{src}' '\\\\?\\C:\\Data\\x.one'")]
    [InlineData("PowerShell", "cp '{src}' '\\\\.\\C:\\Data\\x.one'")]
    [InlineData("PowerShell", "cp '{src}' '/c/Data/x.one'")]
    [InlineData("PowerShell", "cp '{src}' 'C:\\Data\\NUL'")]
    [InlineData("PowerShell", "cp '{src}' 'C:\\Data\\com1.one'")]
    [InlineData("PowerShell", "cp '{src}' 'HKCU:\\x'")]
    [InlineData("PowerShell", "cp '{src}' 'C:\\PROGRA~1\\x.one'")]
    public void AnyOtherCopy_IsDenied(string tool, string command) => Assert.Equal(JournalGuard.Reason, Shell(tool, Fill(command)));

    [Fact]
    public void ACopyIntoASettingsFolder_IsDenied()
    {
        Assert.Equal(SettingsGuard.Reason, Shell("Bash", Fill("cp '{src}' 'C:\\Users\\someone\\AppData\\Roaming\\OneNoteMcp'")));

        // A Git Bash drive form: the settings check reads it too since story #260.
        Assert.Equal(SettingsGuard.Reason, Shell("Bash", Fill("cp '{src}' /c/Data/Set/x.one"), settings: @"C:\Data\Set\settings.json"));
    }

    [Fact]
    public void ACopyOfTheDefaultJournalsBackup_IsAllowed_AndIntoABroadJournal_IsNot()
    {
        var source = Path.Combine(Own, "journal", "backups", Name + ".one");
        string Copy(string target) => Fill("Copy-Item '" + source + "' '" + target + "'");

        Assert.Null(Shell("PowerShell", Copy("{dst}")));
        Assert.Equal(JournalGuard.Reason, Shell("PowerShell", Copy("C:\\{name}.json.gz"), "C:\\"));
        Assert.Equal(JournalGuard.Reason, Shell("PowerShell", Copy("C:\\backups"), "C:\\"));
        Assert.Equal(JournalGuard.Reason, Shell("PowerShell", Copy("C:\\"), "C:\\"));
        Assert.Null(Shell("PowerShell", Copy("{dst}"), "C:\\"));
    }

    [Fact]
    public void ACopyToADriveThatIsntLocal_IsDenied()
    {
        // A drive that isn't there stands in for one that isn't fixed or removable.
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var missing = Enumerable.Range('D', 23).Select(c => (char)c).First(c => !used.Contains(c));

        Assert.Equal(JournalGuard.Reason, Shell("Bash", Fill("cp '{src}' " + missing + ":/x.one")));
    }

    [Fact]
    public void ACopyThroughALink_OrOntoAnExistingFile_IsDenied()
    {
        static bool InJournal(string full, string journal) => full.StartsWith(journal, StringComparison.OrdinalIgnoreCase);

        var journal = Directory.CreateDirectory(Path.Combine(temp, "journal")).FullName;
        var link = Path.Combine(temp, "link");
        Junction(link, journal);
        var existing = Path.Combine(temp, "existing.one");
        File.WriteAllText(existing, "x");

        Assert.False(BackupCopy.IsSafeTarget(Path.Combine(link, "x.one"), Name, p => InJournal(p, journal)));
        Assert.False(BackupCopy.IsSafeTarget(link, Name, p => InJournal(p, journal)));
        Assert.False(BackupCopy.IsSafeTarget(existing, Name, p => InJournal(p, journal)));
        Assert.False(BackupCopy.IsSafeTarget(temp, "existing.one", p => InJournal(p, journal)));
        Assert.True(BackupCopy.IsSafeTarget(Path.Combine(temp, "new.one"), Name, p => InJournal(p, journal)));
        Assert.True(BackupCopy.IsSafeTarget(temp, "new.one", p => InJournal(p, journal)));
    }

    [Fact]
    public void TheHookVerb_DeniesAWriteInTheJournal_AndIsSilentBesideIt()
    {
        Assert.Contains("\"deny\"", Hook(Path.Combine(temp, "journal", "x")), StringComparison.Ordinal);
        Assert.Equal(string.Empty, Hook(Path.Combine(temp, "beside", "x")));
    }

    private string Hook(string path)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "OneNoteMcp.dll"));
        start.ArgumentList.Add("hook");
        start.ArgumentList.Add("guard-settings");
        start.Environment[SettingsStore.PathOverrideVariable] = Path.Combine(temp, "settings", "settings.json");
        start.Environment["ONENOTE_MCP_JOURNAL_DIR"] = Path.Combine(temp, "journal");
        using var process = Process.Start(start)!;
        process.StandardInput.Write(JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = path } }));
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { RedirectStandardOutput = true, UseShellExecute = false })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static string Fill(string command)
    {
        // Not under the temp folder: its path may hold a short (8.3) name, which is refused.
        const string dir = @"C:\onenote-mcp-no-such-folder\sub";
        return command
            .Replace("{src/}", Backup.Replace('\\', '/'), StringComparison.Ordinal)
            .Replace("{src}", Backup, StringComparison.Ordinal)
            .Replace("{dst/}", dir.Replace('\\', '/') + "/x.one", StringComparison.Ordinal)
            .Replace("{dst}", dir + @"\x.one", StringComparison.Ordinal)
            .Replace("{dir/}", dir.Replace('\\', '/'), StringComparison.Ordinal)
            .Replace("{dir}", dir, StringComparison.Ordinal)
            .Replace("{own}", Own, StringComparison.Ordinal)
            .Replace("{name}", Name, StringComparison.Ordinal);
    }
}
