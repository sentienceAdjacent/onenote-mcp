using System.Text.Json;
using OneNoteMcp.Server.Hooks;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Story #260 (AD-6 guard bullets; spike #253 Fable review): the plugin guard recognises the shared folder
/// <c>%USERPROFILE%\.onenote-mcp</c> however a command writes it, by whole path segment, keeps the old folders, and lets the one
/// backup copy out of the default journal through although that journal now lies inside the settings folder.
/// </summary>
public sealed class SharedFolderGuardTests
{
    private const string Profile = @"C:\Users\someone";
    private const string Shared = Profile + @"\.onenote-mcp";
    private const string SettingsPath = Shared + @"\settings.json";
    private const string Journal = Shared + @"\journal";
    private const string Name = "20261107T101112123-77-0123456789abcdef0123456789abcdef";

    // Made up, so no check looks at the real user's folders.
    private static readonly GuardFolders Folders = new(
        Profile + @"\AppData\Local", Profile + @"\AppData\Roaming", Profile, [Profile, Profile + @"\AppData\Local", Profile + @"\AppData\Roaming"]);

    private static string? Shell(string tool, string command, string? cwd = @"D:\Repo") =>
        SettingsGuard.Decide(
            JsonSerializer.Serialize(new { tool_name = tool, tool_input = new { command }, cwd }),
            SettingsPath,
            () => Journal,
            Folders);

    private static string? Write(string path) =>
        SettingsGuard.Decide(JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = path, content = "x" } }), SettingsPath, () => Journal, Folders);

    [Theory]
    [InlineData("Bash", "cat ~/.onenote-mcp/settings.json")]
    [InlineData("Bash", "ls ~/.onenote-mcp")]
    [InlineData("Bash", "rm -rf $HOME/.onenote-mcp")]
    [InlineData("Bash", "ls \"$HOME\"/.onenote-mcp/logs")]
    [InlineData("PowerShell", "Get-ChildItem $env:USERPROFILE\\.onenote-mcp")]
    [InlineData("PowerShell", "Remove-Item (Join-Path $env:USERPROFILE '.onenote-mcp') -Recurse")]
    [InlineData("Bash", "cmd /c \"dir %USERPROFILE%\\.onenote-mcp\"")]
    [InlineData("Bash", "cmd /c \"dir %HOMEDRIVE%%HOMEPATH%\\.onenote-mcp\"")]
    [InlineData("Bash", "rm -rf C:/Users/someone/.onenote-mcp")]
    [InlineData("Bash", "cat /c/Users/someone/.onenote-mcp/approvals.json")]
    [InlineData("Bash", "echo {} > somewhere/.onenote-mcp/settings.json")]
    [InlineData("Bash", "cd ~ && rm -rf .onenote-mcp")]
    [InlineData("Bash", "ls $APPDATA/OneNoteMcp")]
    public void EveryFormOfTheSharedFolder_AndTheOldOne_IsDenied(string tool, string command) =>
        Assert.Equal(SettingsGuard.Reason, Shell(tool, command));

    [Theory]
    [InlineData("rm -rf .onenote-mcp")]
    [InlineData("ls ./.onenote-mcp/journal")]
    [InlineData("cat .onenote-mcp/logs/x.log")]
    public void ARelativeSharedFolder_FromTheProfile_IsDenied(string command) =>
        Assert.Equal(SettingsGuard.Reason, Shell("Bash", command, Profile));

    [Fact]
    public void ARelativeSharedFolder_FromBelowTheProfile_IsDenied_WhenItResolvesThere() =>
        Assert.Equal(SettingsGuard.Reason, Shell("Bash", "ls ../.onenote-mcp", Profile + @"\Documents"));

    [Theory]
    [InlineData("Bash", "ls ~/.onenote-mcp-other", @"D:\Repo")]
    [InlineData("Bash", "ls .onenote-mcp-other", Profile)]
    [InlineData("Bash", "git grep -n .onenote-mcp -- src", @"D:\Repo")]
    [InlineData("Bash", "ls docs/.onenote-mcp", @"D:\Repo")]
    [InlineData("Bash", "ls ~/my.onenote-mcp", @"D:\Repo")]
    public void ALongerName_OrARelativeOneOutsideTheProfile_IsAllowed(string tool, string command, string cwd) =>
        Assert.Null(Shell(tool, command, cwd));

    [Theory]
    [InlineData(Shared + @"\settings.json")]
    [InlineData(Shared + @"\anything.txt")]
    [InlineData(Shared + @"\journal\x.json.gz")]
    [InlineData("~/.onenote-mcp/x.txt")]
    [InlineData(@"D:\elsewhere\.onenote-mcp\settings.json")]
    [InlineData(Profile + @"\AppData\Roaming\OneNoteMcp\x.json")]
    public void FileWrites_InTheSharedFolder_OrToItsSettingsAnywhere_AreDenied(string path) =>
        Assert.Equal(SettingsGuard.Reason, Write(path));

    [Fact]
    public void AFileWrite_BesideIt_IsAllowed() => Assert.Null(Write(Profile + @"\.onenote-mcp-other\x.txt"));

    [Fact]
    public void TheOneBackupCopyOut_OfTheDefaultJournal_IsAllowed_ButNeverIntoAnOwnFolder()
    {
        var backup = Journal + @"\backups\" + Name + ".one";

        Assert.Null(Shell("PowerShell", $"Copy-Item '{backup}' 'C:\\onenote-mcp-no-such-folder\\sub\\x.one'"));
        Assert.NotNull(Shell("PowerShell", $"Copy-Item '{backup}' '{Shared}\\x.one'"));
        Assert.NotNull(Shell("PowerShell", $"Copy-Item '{backup}' '{Profile}\\AppData\\Local\\OneNoteMcp\\x.one'"));
        Assert.NotNull(Shell("PowerShell", $"Copy-Item '{backup}' '{Profile}\\AppData\\Roaming\\OneNoteMcp\\x.one'"));
    }

    [Fact]
    public void TheOldDefaultJournal_StaysGuarded()
    {
        Assert.NotNull(Shell("Bash", "ls $LOCALAPPDATA/OneNoteMcp/journal"));
        Assert.NotNull(Write(Profile + @"\AppData\Local\OneNoteMcp\journal\x"));
    }
}
