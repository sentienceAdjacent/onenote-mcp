using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Entry 3 (#240): the checked-in Claude desktop app extension manifest, its pack script and the release workflow stay
/// consistent: the release ships the staged exe's exact bytes as onenote-com-mcp.mcpb, with a .sha256 checked before and after publishing.
/// </summary>
public sealed class McpbPackagingTests
{
    private const string Manifest = "mcpb/manifest.json";
    private const string PackScript = "scripts/pack-mcpb.ps1";
    private const string ReleaseWorkflow = ".github/workflows/release.yml";

    private static string ReadText(string relativePath) => File.ReadAllText(RepoPaths.Combine(relativePath.Split('/')));

    private static JsonElement ReadJson(string relativePath)
    {
        using var doc = JsonDocument.Parse(ReadText(relativePath));
        return doc.RootElement.Clone();
    }

    private static string WorkflowVersionPattern()
    {
        var match = Regex.Match(ReadText(ReleaseWorkflow), @"^\s*VERSION_PATTERN:\s*'(?<p>[^']+)'\s*$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{ReleaseWorkflow} must declare VERSION_PATTERN.");
        return match.Groups["p"].Value;
    }

    private static JsonElement McpConfig() => ReadJson(Manifest).GetProperty("server").GetProperty("mcp_config");

    [Fact]
    public void Manifest_IsNamedOnenote_WithNoVersion()
    {
        // The pack script writes <Version> into the staged copy, as pack-plugin.ps1 does for plugin.json.
        var manifest = ReadJson(Manifest);
        Assert.Equal("onenote-com-mcp", manifest.GetProperty("name").GetString());
        Assert.False(manifest.TryGetProperty("version", out _), $"{Manifest} must not carry a 'version'.");
    }

    [Fact]
    public void Manifest_RunsTheBinaryUnderServer_FromTheBundleFolder()
    {
        var server = ReadJson(Manifest).GetProperty("server");
        Assert.Equal("binary", server.GetProperty("type").GetString());
        Assert.Equal("server/OneNoteMcp.exe", server.GetProperty("entry_point").GetString());
        Assert.Equal("${__dirname}/server/OneNoteMcp.exe", McpConfig().GetProperty("command").GetString());
    }

    [Fact]
    public void Manifest_PassesTheKeepColoursOption_AndNotThePluginVariable()
    {
        // The .mcpb carries no guide skill, so the server must serve its own guide: ONENOTE_MCP_PLUGIN stays unset.
        var env = McpConfig().GetProperty("env");
        Assert.Equal("${user_config.keep_colours_in_dark_mode}", env.GetProperty(Core.Settings.SettingsStore.KeepColoursVariable).GetString());
        Assert.False(env.TryGetProperty(Server.GuideSkill.PluginVariable, out _), $"{Manifest} must not set {Server.GuideSkill.PluginVariable}.");
        Assert.Equal([Core.Settings.SettingsStore.KeepColoursVariable, Core.Settings.SettingsStore.UpdateCheckVariable], env.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());

        // Default true: the desktop app then passes "true" rather than a value the server warns about (entry 3, Design Notes).
        var option = ReadJson(Manifest).GetProperty("user_config").GetProperty("keep_colours_in_dark_mode");
        Assert.Equal("boolean", option.GetProperty("type").GetString());
        Assert.True(option.GetProperty("default").GetBoolean());
    }

    [Fact]
    public void Manifest_PassesTheUpdateCheckSwitch_OnByDefault()
    {
        // #279: a switch with default true, so the desktop app passes "true" or "false", never a value the server warns about.
        Assert.Equal("${user_config.update_check}", McpConfig().GetProperty("env").GetProperty(Core.Settings.SettingsStore.UpdateCheckVariable).GetString());
        var option = ReadJson(Manifest).GetProperty("user_config").GetProperty("update_check");
        Assert.Equal("boolean", option.GetProperty("type").GetString());
        Assert.True(option.GetProperty("default").GetBoolean());
        Assert.False(option.GetProperty("required").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(option.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(option.GetProperty("description").GetString()));
    }

    [Fact]
    public void Manifest_IsForWindowsOnly()
    {
        var platforms = ReadJson(Manifest).GetProperty("compatibility").GetProperty("platforms");
        Assert.Equal(["win32"], platforms.EnumerateArray().Select(p => p.GetString()).ToArray());
    }

    [Fact]
    public void PackScript_UsesTheWorkflowVersionPattern()
    {
        var match = Regex.Match(ReadText(PackScript), @"^\$versionPattern\s*=\s*'(?<p>[^']+)'\s*$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{PackScript} must declare $versionPattern.");
        Assert.Equal(WorkflowVersionPattern(), match.Groups["p"].Value);
    }

    [Fact]
    public void PackScript_PinsThePackerToAnExactVersion()
    {
        var match = Regex.Match(ReadText(PackScript), @"@anthropic-ai/mcpb@(?<v>[^'""\s]+)");
        Assert.True(match.Success, $"{PackScript} must name @anthropic-ai/mcpb with a version.");
        Assert.Matches(@"^\d+\.\d+\.\d+$", match.Groups["v"].Value);
    }

    [Fact]
    public void ReleaseWorkflow_PacksTheMcpbAfterThePlugin_AndShipsItWithItsHash()
    {
        var yaml = ReadText(ReleaseWorkflow).ReplaceLineEndings("\n");
        var plugin = yaml.IndexOf("pwsh -NoProfile -File scripts/pack-plugin.ps1", StringComparison.Ordinal);
        var mcpb = yaml.IndexOf("pwsh -NoProfile -File scripts/pack-mcpb.ps1", StringComparison.Ordinal);
        Assert.True(plugin >= 0, $"{ReleaseWorkflow} must run pack-plugin.ps1.");
        Assert.True(mcpb > plugin, $"{ReleaseWorkflow} must run pack-mcpb.ps1 after pack-plugin.ps1.");

        var create = Regex.Match(yaml, @"gh release create(?:[^\n]*\\\n)*[^\n]*");
        Assert.True(create.Success, $"{ReleaseWorkflow} must create the release with gh release create.");
        Assert.Contains("onenote-com-mcp.mcpb onenote-com-mcp.mcpb.sha256", create.Value, StringComparison.Ordinal);

        // Both verify steps, before and after publishing, check the bundle's hash.
        var checks = Regex.Matches(yaml, @"(?m)^\s*sha256sum -c .*$").Select(m => m.Value).ToList();
        Assert.Equal(2, checks.Count);
        Assert.All(checks, line => Assert.Contains("onenote-com-mcp.mcpb.sha256", line, StringComparison.Ordinal));
    }
}
