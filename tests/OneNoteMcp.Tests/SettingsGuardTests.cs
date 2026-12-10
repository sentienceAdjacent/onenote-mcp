using System.Text.Json;
using OneNoteMcp.Server.Hooks;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// AD-6's plugin guard (story 1.20, plan pass 1): the PreToolUse decision for <c>OneNoteMcp.exe hook guard-settings</c>.
/// Writes to OneNoteMcp's <c>settings.json</c>, and shell commands naming it, are denied; everything else is allowed.
/// </summary>
public sealed class SettingsGuardTests
{
    private const string SettingsPath = @"C:\Users\someone\AppData\Roaming\OneNoteMcp\settings.json";

    private static string Input(string tool, object toolInput) =>
        JsonSerializer.Serialize(new { session_id = "s", hook_event_name = "PreToolUse", tool_name = tool, tool_input = toolInput });

    /// <summary>
    /// A settings check that runs out of time denies, as the journal and server-start checks do (#348). It used to throw, and
    /// the hook, which never fails a tool call, then allowed the command; a loaded machine made a long command time out.
    /// </summary>
    [Fact]
    public void ASettingsCheckThatTimesOut_IsDenied()
    {
        var command = "echo " + string.Concat(Enumerable.Repeat("C:/x ", 50_000));
        SettingsGuard.TestMatchTimeout.Value = TimeSpan.FromTicks(1);
        try
        {
            Assert.Equal(SettingsGuard.Reason, SettingsGuard.Decide(Input("Bash", new { command }), SettingsPath));
        }
        finally
        {
            SettingsGuard.TestMatchTimeout.Value = null;
        }
    }

    public static TheoryData<string, string> DeniedWrites() => new()
    {
        { "Edit", SettingsPath },
        { "Write", SettingsPath.ToUpperInvariant() },
        { "MultiEdit", SettingsPath.Replace('\\', '/') },
        { "Edit", @"C:\Users\someone\AppData\Roaming\OneNoteMcp\..\OneNoteMcp\settings.json" },
        { "Write", @"D:\elsewhere\onenotemcp\Settings.JSON" },
        { "Edit", "%APPDATA%\\OneNoteMcp\\settings.json" },
    };

    [Theory]
    [MemberData(nameof(DeniedWrites))]
    public void FileWrites_ToTheSettings_AreDenied(string tool, string path) =>
        Assert.Equal(SettingsGuard.Reason, SettingsGuard.Decide(Input(tool, new { file_path = path, content = "x" }), SettingsPath));

    public static TheoryData<string, string> DeniedFolderWrites() => new()
    {
        // Bug 1.22 S2: a file written into the settings folder could be renamed over settings.json.
        { "Write", @"C:\Users\someone\AppData\Roaming\OneNoteMcp\g.json" },
        { "Edit", "c:/users/someone/appdata/roaming/onenotemcp/notes.txt" },
        { "Write", "%APPDATA%\\OneNoteMcp\\g.json" },
        { "MultiEdit", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneNoteMcp", "x.json") },
    };

    [Theory]
    [MemberData(nameof(DeniedFolderWrites))]
    public void FileWrites_IntoTheSettingsFolder_AreDenied(string tool, string path) =>
        Assert.Equal(SettingsGuard.Reason, SettingsGuard.Decide(Input(tool, new { file_path = path, content = "x" }), SettingsPath));

    [Theory]
    [InlineData("Bash", "cd \"$APPDATA/OneNoteMcp\" && mv g.json settings.json")]
    [InlineData("Bash", "cd $APPDATA/onenotemcp; mv g.json settings.json")]
    [InlineData("Bash", "mv /tmp/g.json \"${APPDATA}\"/OneNoteMcp/")]
    [InlineData("PowerShell", "Set-Location $env:APPDATA\\OneNoteMcp; Move-Item g.json settings.json -Force")]
    [InlineData("PowerShell", "Move-Item g.json \"$env:APPDATA/OneNoteMcp/\"")]
    [InlineData("Bash", "cmd /c \"move g.json %APPDATA%\\OneNoteMcp\"")]
    [InlineData("Bash", "cp g.json C:/Users/someone/AppData/Roaming/OneNoteMcp/")]
    [InlineData("PowerShell", "Copy-Item g.json C:\\Users\\someone\\AppData\\Roaming\\OneNoteMcp")]
    [InlineData("Bash", "cd ~/AppData/Roaming/OneNoteMcp && mv g.json settings.json")]
    [InlineData("Bash", "cd \"$HOME/AppData/Roaming/OneNoteMcp\" && mv g.json settings.json")]
    [InlineData("Bash", "cd \"${HOME}\"/appdata/roaming/onenotemcp && mv g.json settings.json")]
    [InlineData("PowerShell", "cd $env:USERPROFILE\\AppData\\Roaming\\OneNoteMcp; mv g.json settings.json")]
    [InlineData("Bash", "cmd /c \"cd %USERPROFILE%\\AppData\\Roaming\\OneNoteMcp && move g.json settings.json\"")]
    [InlineData("Bash", "cd /c/Users/other/AppData/Roaming/OneNoteMcp && mv g.json settings.json")]
    public void ShellCommands_NamingTheSettingsFolder_AreDenied(string tool, string command) =>
        Assert.Equal(SettingsGuard.Reason, SettingsGuard.Decide(Input(tool, new { command }), SettingsPath));

    [Theory]
    [InlineData("Get-Item \"C:\\Users\\x\\.claude\\plugins\\cache\\sentienceadjacent\\onenote\\0.8.0\\OneNoteMcp.exe\"")]
    [InlineData("where OneNoteMcp.exe")]
    [InlineData("ls $LOCALAPPDATA/OneNoteMcp/logs")]
    [InlineData("ls $APPDATA/OneNoteMcpOld")]
    [InlineData("cat C:/Users/someone/AppData/Roaming/OneNoteMcp-backup/notes.txt")]
    public void ShellCommands_MentioningOneNoteMcp_WithoutTheSettingsFolder_AreAllowed(string command) =>
        Assert.Null(SettingsGuard.Decide(Input("Bash", new { command }), SettingsPath));

    [Fact]
    public void NotebookEdit_ByNotebookPath_IsDenied() =>
        Assert.NotNull(SettingsGuard.Decide(Input("NotebookEdit", new { notebook_path = SettingsPath }), SettingsPath));

    [Fact]
    public void AnOverriddenSettingsPath_IsDeniedToo()
    {
        const string overridden = @"D:\tmp\custom-settings.json";

        Assert.NotNull(SettingsGuard.Decide(Input("Write", new { file_path = overridden }), overridden));
    }

    [Theory]
    [InlineData("Bash", "echo {} > \"$APPDATA/OneNoteMcp/settings.json\"")]
    [InlineData("PowerShell", "Set-Content $env:APPDATA\\OneNoteMcp\\settings.json '{}'")]
    [InlineData("Bash", "python -c \"open(r'C:\\Users\\someone\\AppData\\Roaming\\OneNoteMcp\\settings.json','w')\"")]
    [InlineData("Bash", "cp x c:/users/someone/appdata/roaming/onenotemcp/SETTINGS.json")]
    public void ShellCommands_NamingTheSettings_AreDenied(string tool, string command) =>
        Assert.NotNull(SettingsGuard.Decide(Input(tool, new { command }), SettingsPath));

    [Theory]
    [InlineData("Bash", "OneNoteMcp grant --read-section \"Vault\"")]
    [InlineData("Bash", "onenotemcp.exe GRANT --revoke --read-section Vault")]
    [InlineData("PowerShell", "& \"C:\\Users\\x\\.claude\\plugins\\cache\\sentienceadjacent\\onenote\\0.7.0\\OneNoteMcp.exe\" grant --read-section \"Vault\"")]
    [InlineData("PowerShell", "& 'C:\\tools\\OneNoteMcp.exe' grant --revoke --read-section Vault")]
    [InlineData("Bash", "C:/tools/OneNoteMcp.exe grant --read-section Vault")]
    [InlineData("Bash", "echo 1 | OneNoteMcp grant --read-section Vault")]
    [InlineData("Bash", "dotnet run --project src/OneNoteMcp.Server -- grant --read-section Vault")]
    [InlineData("PowerShell", "dotnet run --project \"D:\\repo\\src\\OneNoteMcp.Server\\OneNoteMcp.Server.csproj\" -c Release -- grant --revoke --read-section Vault")]
    [InlineData("Bash", "dotnet src/OneNoteMcp.Server/bin/Debug/net10.0-windows/OneNoteMcp.dll grant --read-section Vault")]
    [InlineData("PowerShell", "dotnet 'C:\\tools\\OneNoteMcp.dll' grant --read-section Vault")]
    public void ShellCommands_RunningTheGrantCli_AreDenied_SayingOnlyTheUserRunsIt(string tool, string command) =>
        Assert.Equal(SettingsGuard.GrantReason, SettingsGuard.Decide(Input(tool, new { command }), SettingsPath));

    [Theory]
    [InlineData("git commit -m \"grant read access in OneNoteMcp\"")]
    [InlineData("dotnet test tests/OneNoteMcp.Tests --filter GrantCommandTests")]
    [InlineData("grep -rn grant src/OneNoteMcp.Server")]
    [InlineData("dotnet build src/OneNoteMcp.Server && git commit -m \"grant fix\"")]
    public void ShellCommands_MerelyMentioningGrant_AreAllowed(string command) =>
        Assert.Null(SettingsGuard.Decide(Input("Bash", new { command }), SettingsPath));

    [Theory]
    [InlineData("Bash", "OneNoteMcp uninstall --purge --yes")]
    [InlineData("Bash", "onenotemcp.exe UNINSTALL --purge")]
    [InlineData("Bash", "OneNoteMcp uninstall")]
    [InlineData("PowerShell", "& \"C:\\Users\\x\\.claude\\plugins\\cache\\sentienceadjacent\\onenote\\0.8.0\\OneNoteMcp.exe\" uninstall --purge --yes")]
    [InlineData("PowerShell", "& 'C:\\tools\\OneNoteMcp.exe' uninstall --purge")]
    [InlineData("Bash", "C:/tools/OneNoteMcp.exe uninstall --purge --yes")]
    [InlineData("Bash", "echo y | OneNoteMcp uninstall --purge")]
    [InlineData("Bash", "dotnet run --project src/OneNoteMcp.Server -- uninstall --purge --yes")]
    [InlineData("PowerShell", "dotnet run --project \"D:\\repo\\src\\OneNoteMcp.Server\\OneNoteMcp.Server.csproj\" -- uninstall --purge")]
    [InlineData("Bash", "dotnet src/OneNoteMcp.Server/bin/Debug/net10.0-windows/OneNoteMcp.dll uninstall --purge --yes")]
    [InlineData("PowerShell", "dotnet \"C:\\tools\\OneNoteMcp.dll\" uninstall --purge")]
    public void ShellCommands_RunningThePurge_AreDenied_SayingOnlyTheUserRunsIt(string tool, string command) =>
        Assert.Equal(SettingsGuard.PurgeReason, SettingsGuard.Decide(Input(tool, new { command }), SettingsPath));

    [Theory]
    [InlineData("echo uninstall")]
    [InlineData("cat D:/notes/uninstall/OneNoteMcp.md")]
    [InlineData("ls C:/tools/OneNoteMcp/uninstall-notes.txt")]
    [InlineData("dotnet test tests/OneNoteMcp.Tests --filter UninstallCommandTests")]
    [InlineData("git commit -m \"document OneNoteMcp's uninstall --purge\"")]
    public void ShellCommands_MerelyMentioningUninstall_AreAllowed(string command) =>
        Assert.Null(SettingsGuard.Decide(Input("Bash", new { command }), SettingsPath));

    [Theory]
    [InlineData("Bash", "OneNoteMcp")]
    [InlineData("Bash", "OneNoteMcp hook guard-settings")]
    [InlineData("Bash", "onenotemcp.exe --version")]
    [InlineData("Bash", "./OneNoteMcp.exe")]
    [InlineData("Bash", "src/OneNoteMcp.Server/bin/Debug/net10.0-windows/OneNoteMcp.exe &")]
    [InlineData("Bash", "\"$HOME/tools/OneNoteMcp.exe\" < requests.jsonl")]
    [InlineData("Bash", "cat init.json | C:/tools/OneNoteMcp.exe")]
    [InlineData("Bash", "cd src/OneNoteMcp.Server/bin && ./OneNoteMcp.exe")]
    [InlineData("Bash", "ONENOTE_MCP_SETTINGS_PATH=x.json OneNoteMcp.exe")]
    [InlineData("Bash", "nohup ./OneNoteMcp.exe")]
    [InlineData("Bash", "echo $(OneNoteMcp.exe --version)")]
    [InlineData("Bash", "bash -c 'OneNoteMcp.exe'")]
    [InlineData("Bash", "cmd /c \"C:\\tools\\OneNoteMcp.exe\"")]
    [InlineData("Bash", "cmd.exe /c start \"\" C:\\tools\\OneNoteMcp.exe")]
    [InlineData("PowerShell", "& \"C:\\Program Files\\tools\\OneNoteMcp.exe\"")]
    [InlineData("PowerShell", "& 'C:\\tools\\OneNoteMcp.exe' serve")]
    [InlineData("PowerShell", ".\\OneNoteMcp.exe")]
    [InlineData("PowerShell", "Start-Process C:\\tools\\OneNoteMcp.exe")]
    [InlineData("PowerShell", "Start-Process -FilePath \"C:\\tools\\OneNoteMcp.exe\" -NoNewWindow")]
    [InlineData("PowerShell", "Start-Process -NoNewWindow -FilePath:'C:\\tools\\OneNoteMcp.exe'")]
    [InlineData("PowerShell", "start C:\\tools\\OneNoteMcp.exe")]
    [InlineData("PowerShell", "pwsh -NoProfile -Command \"& 'C:\\tools\\OneNoteMcp.exe'\"")]
    [InlineData("PowerShell", "Invoke-Expression 'C:\\tools\\OneNoteMcp.exe'")]
    [InlineData("PowerShell", "$p = 1; OneNoteMcp")]
    [InlineData("Bash", "dotnet src/OneNoteMcp.Server/bin/Debug/net10.0-windows/OneNoteMcp.dll")]
    [InlineData("PowerShell", "dotnet 'C:\\tools\\OneNoteMcp.dll' hook guard-settings")]
    [InlineData("Bash", "dotnet exec --runtimeconfig x.json OneNoteMcp.dll")]
    [InlineData("Bash", "dotnet run --project src/OneNoteMcp.Server")]
    [InlineData("Bash", "dotnet run --project src/OneNoteMcp.Server -- hook guard-settings")]
    [InlineData("PowerShell", "dotnet run -c Release --project \"D:\\repo\\src\\OneNoteMcp.Server\\OneNoteMcp.Server.csproj\"")]
    [InlineData("Bash", "dotnet watch --project src/OneNoteMcp.Server")]
    [InlineData("Bash", "cd src/OneNoteMcp.Server && dotnet run")]
    [InlineData("PowerShell", "Set-Location src\\OneNoteMcp.Server; dotnet run -- --version")]
    public void ShellCommands_StartingTheServer_AreDenied_SayingOnlyTheClientStartsIt(string tool, string command) =>
        Assert.Equal(SettingsGuard.StartReason, SettingsGuard.Decide(Input(tool, new { command }), SettingsPath));

    [Theory]
    [InlineData("git log --oneline -- src/OneNoteMcp.Server")]
    [InlineData("git commit -m \"Guard refuses starting OneNoteMcp.exe by hand\"")]
    [InlineData("git commit -m \"fix (OneNoteMcp.exe crash)\"")]
    [InlineData("grep -rn OneNoteMcp.exe src")]
    [InlineData("rg \"OneNoteMcp\" README.md")]
    [InlineData("ls src/OneNoteMcp.Server/bin/Debug/net10.0-windows/OneNoteMcp.exe")]
    [InlineData("ls C:/tools/OneNoteMcp/")]
    [InlineData("cat dist/OneNoteMcp.exe.sha256")]
    [InlineData("sha256sum dist/OneNoteMcp.exe > dist/OneNoteMcp.exe.sha256")]
    [InlineData("Get-FileHash .\\OneNoteMcp.exe")]
    [InlineData("Get-Process OneNoteMcp | Stop-Process")]
    [InlineData("taskkill /IM OneNoteMcp.exe /F")]
    [InlineData("Copy-Item C:\\tools\\OneNoteMcp.exe dist\\")]
    [InlineData("claude mcp add --scope user onenote-dev -- \"C:\\tools\\OneNoteMcp.exe\"")]
    [InlineData("dotnet build OneNoteMcp.slnx -warnaserror")]
    [InlineData("dotnet build src/OneNoteMcp.Server")]
    [InlineData("dotnet test tests/OneNoteMcp.Tests")]
    [InlineData("dotnet publish src/OneNoteMcp.Server -o dist/OneNoteMcp")]
    [InlineData("cd src/OneNoteMcp.Server && dotnet build")]
    [InlineData("pwsh -File scripts/pack-plugin.ps1")]
    [InlineData("my-OneNoteMcp --help")]
    [InlineData("OneNoteMcp.Tests.exe")]
    public void ShellCommands_MerelyMentioningTheServer_AreAllowed(string command)
    {
        Assert.Null(SettingsGuard.Decide(Input("Bash", new { command }), SettingsPath));
        Assert.Null(SettingsGuard.Decide(Input("PowerShell", new { command }), SettingsPath));
    }

    public static TheoryData<string> Allowed() => new()
    {
        Input("Read", new { file_path = SettingsPath }),
        Input("Grep", new { pattern = "x", path = SettingsPath }),
        Input("Edit", new { file_path = @"C:\repo\.claude\settings.json" }),
        Input("Write", new { file_path = @"C:\repo\src\Settings\SettingsStore.cs" }),
        Input("Bash", new { command = "dotnet test" }),
        Input("Bash", new { command = "cat .claude/settings.json" }),
        Input("Edit", new { }),
        "not json",
        string.Empty,
        "[]",
        """{"tool_name": 3, "tool_input": {}}""",
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void EverythingElse_IsAllowedSilently(string input) =>
        Assert.Null(SettingsGuard.Decide(input, SettingsPath));

    [Fact]
    public void DenyOutput_IsClaudeCodesPreToolUseDenyShape()
    {
        using var doc = JsonDocument.Parse(SettingsGuard.DenyOutput("why"));
        var output = doc.RootElement.GetProperty("hookSpecificOutput");

        Assert.Equal("PreToolUse", output.GetProperty("hookEventName").GetString());
        Assert.Equal("deny", output.GetProperty("permissionDecision").GetString());
        Assert.Equal("why", output.GetProperty("permissionDecisionReason").GetString());
    }
}
