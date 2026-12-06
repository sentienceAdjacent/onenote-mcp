using System.Text.Json;
using OneNoteMcp.Server.Hooks;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Entry 12 (AD-6, AD-10): the plugin guard keeps the model from writing the form's <c>approvals.json</c> or naming it in a
/// shell command, as it does <c>settings.json</c>: in the shared folder, beside an overridden settings file, and by name in
/// any <c>.onenote-mcp</c> or <c>OneNoteMcp</c> folder.
/// </summary>
public sealed class ApprovalsGuardTests
{
    private const string Profile = @"C:\Users\someone";
    private const string Shared = Profile + @"\.onenote-mcp";
    private const string Overridden = @"D:\tests\run1\settings.json";

    // Made up, so no check looks at the real user's folders.
    private static readonly GuardFolders Folders = new(
        Profile + @"\AppData\Local", Profile + @"\AppData\Roaming", Profile, [Profile, Profile + @"\AppData\Local", Profile + @"\AppData\Roaming"]);

    private static string? Decide(object input, string settingsPath) =>
        SettingsGuard.Decide(JsonSerializer.Serialize(input), settingsPath, () => Shared + @"\journal", Folders);

    private static string? Write(string path, string settingsPath = Shared + @"\settings.json") =>
        Decide(new { tool_name = "Write", tool_input = new { file_path = path, content = "{}" } }, settingsPath);

    private static string? Shell(string command, string settingsPath = Shared + @"\settings.json") =>
        Decide(new { tool_name = "Bash", tool_input = new { command }, cwd = @"D:\Repo" }, settingsPath);

    [Theory]
    [InlineData(Shared + @"\approvals.json")]
    [InlineData(@"D:\elsewhere\.onenote-mcp\approvals.json")]
    [InlineData(@"D:\elsewhere\OneNoteMcp\approvals.json")]
    [InlineData("~/.onenote-mcp/approvals.json")]
    public void AFileWrite_ToTheApprovalsStore_IsDenied(string path) =>
        Assert.Equal(SettingsGuard.Reason, Write(path));

    [Fact]
    public void WithTheSettingsOverride_TheApprovalsBesideIt_AreGuarded() =>
        Assert.Equal(SettingsGuard.Reason, Write(@"D:\tests\run1\approvals.json", Overridden));

    [Theory]
    [InlineData("echo '{}' > ~/.onenote-mcp/approvals.json")]
    [InlineData("cat somewhere/.onenote-mcp/approvals.json")]
    [InlineData("cp x.json 'D:/data/.onenote-mcp'/approvals.json")]
    [InlineData("type C:\\x\\OneNoteMcp\\approvals.json")]
    public void AShellCommand_NamingTheApprovalsStore_IsDenied(string command) =>
        Assert.Equal(SettingsGuard.Reason, Shell(command));

    [Fact]
    public void WithTheSettingsOverride_AShellCommandNamingItsApprovals_IsDenied() =>
        Assert.Equal(SettingsGuard.Reason, Shell(@"cat D:\tests\run1\approvals.json", Overridden));

    [Theory]
    [InlineData(@"D:\Repo\approvals.json")]
    [InlineData(@"D:\Repo\.onenote-mcp-other\approvals.json")]
    public void AnApprovalsFile_Elsewhere_IsAllowed(string path) => Assert.Null(Write(path));
}
