using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>AD-14/AD-15/AD-19: the checked-in plugin source and release workflow stay consistent with the pack script's output.
/// The catalog lives in sentienceAdjacent/plugins, which pins our release zips by the asset name checked here.</summary>
public sealed class PluginPackagingTests
{
    private const string PluginManifest = "plugin/.claude-plugin/plugin.json";
    private const string McpConfig = "plugin/.mcp.json";
    private const string RemovedMarketplace = ".claude-plugin/marketplace.json";
    private const string ReleaseWorkflow = ".github/workflows/release.yml";
    private const string CiWorkflow = ".github/workflows/ci.yml";
    private const string PinCatalogWorkflow = ".github/workflows/pin-catalog.yml";
    private const string PackScript = "scripts/pack-plugin.ps1";
    private const string RepoUrl = "https://github.com/sentienceAdjacent/onenote-mcp";

    private static readonly Regex ArchiveUrlVersion =
        new(@"/releases/download/v(?<ver>[^/]+)/onenote-com-mcp-\k<ver>-win-x64\.zip$", RegexOptions.CultureInvariant);

    private static string ReadText(string relativePath) => File.ReadAllText(RepoPaths.Combine(relativePath.Split('/')));

    private static JsonElement ReadJson(string relativePath)
    {
        using var doc = JsonDocument.Parse(ReadText(relativePath));
        return doc.RootElement.Clone();
    }

    private static string PropsVersion() =>
        XDocument.Load(RepoPaths.Combine("Directory.Build.props")).Descendants("Version").Single().Value.Trim();

    /// <summary>The release-asset URL suffix for a version, which the sentienceAdjacent/plugins catalog pins.</summary>
    private static string ArchiveUrlSuffix(string version) => $"/releases/download/v{version}/onenote-com-mcp-{version}-win-x64.zip";

    /// <summary>The version an archive URL names, or null when its tag and file name disagree.</summary>
    private static string? VersionOfArchiveUrl(string url)
    {
        var match = ArchiveUrlVersion.Match(url);
        return match.Success ? match.Groups["ver"].Value : null;
    }

    private static string WorkflowVersionPattern()
    {
        var match = Regex.Match(ReadText(ReleaseWorkflow), @"^\s*VERSION_PATTERN:\s*'(?<p>[^']+)'\s*$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{ReleaseWorkflow} must declare VERSION_PATTERN.");
        return match.Groups["p"].Value;
    }

    [Fact]
    public void PluginManifest_HasNoVersion()
    {
        // The pack script writes <Version> into the staged copy; a checked-in version would drift (research note, Release flow 2).
        Assert.False(ReadJson(PluginManifest).TryGetProperty("version", out _), $"{PluginManifest} must not carry a 'version'.");
    }

    [Fact]
    public void PluginName_IsOnenoteComMcp()
    {
        Assert.Equal("onenote-com-mcp", ReadJson(PluginManifest).GetProperty("name").GetString());
    }

    [Fact]
    public void McpConfig_DeclaresTheSingleServerDesktop()
    {
        var name = Assert.Single(ReadJson(McpConfig).GetProperty("mcpServers").EnumerateObject()).Name;
        Assert.Equal("desktop", name);
    }

    [Fact]
    public void Repo_IsNotAMarketplace()
    {
        // The catalog moved to sentienceAdjacent/plugins (AD-15).
        Assert.False(File.Exists(RepoPaths.Combine(RemovedMarketplace.Split('/'))), $"{RemovedMarketplace} must not exist in this repo.");
    }

    [Fact]
    public void McpConfig_RunsOneNoteMcpExeFromThePluginRoot()
    {
        var server = ReadJson(McpConfig).GetProperty("mcpServers").GetProperty("desktop");
        var command = server.GetProperty("command").GetString();
        Assert.NotNull(command);
        Assert.StartsWith("${CLAUDE_PLUGIN_ROOT}/", command, StringComparison.Ordinal);
        Assert.EndsWith("/OneNoteMcp.exe", command, StringComparison.Ordinal);
        Assert.DoesNotContain("/bin/", command, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeepColoursOption_IsABooleanWithNoDefault_PassedToTheServerInItsVariable()
    {
        // Backlog 63: no default and not required, so an unset option reaches the server as "" and changes nothing.
        var option = ReadJson(PluginManifest).GetProperty("userConfig").GetProperty("keep_colours_in_dark_mode");
        Assert.Equal("boolean", option.GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(option.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(option.GetProperty("description").GetString()));
        Assert.False(option.TryGetProperty("default", out _), "keep_colours_in_dark_mode must have no default.");
        Assert.False(option.TryGetProperty("required", out _), "keep_colours_in_dark_mode must not be required.");

        var env = ReadJson(McpConfig).GetProperty("mcpServers").GetProperty("desktop").GetProperty("env");
        Assert.Equal("${user_config.keep_colours_in_dark_mode}", env.GetProperty(Core.Settings.SettingsStore.KeepColoursVariable).GetString());
    }

    [Fact]
    public void UpdateCheckOption_IsABooleanWithNoDefault_PassedToTheServerInItsVariable()
    {
        // #279: as keep_colours_in_dark_mode, an unset option reaches the server as "" and leaves settings.json in charge.
        var option = ReadJson(PluginManifest).GetProperty("userConfig").GetProperty("update_check");
        Assert.Equal("boolean", option.GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(option.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(option.GetProperty("description").GetString()));
        Assert.False(option.TryGetProperty("default", out _), "update_check must have no default.");
        Assert.False(option.TryGetProperty("required", out _), "update_check must not be required.");

        var env = ReadJson(McpConfig).GetProperty("mcpServers").GetProperty("desktop").GetProperty("env");
        Assert.Equal("${user_config.update_check}", env.GetProperty(Core.Settings.SettingsStore.UpdateCheckVariable).GetString());
    }

    [Fact]
    public void McpConfig_TellsTheServerItRunsInThePlugin_SoItServesNoSecondGuide()
    {
        // AD-15: the plugin ships its own guide skill, so its server must not serve the guide over MCP too.
        var env = ReadJson(McpConfig).GetProperty("mcpServers").GetProperty("desktop").GetProperty("env");
        Assert.Equal("1", env.GetProperty(Server.GuideSkill.PluginVariable).GetString());
        Assert.Equal(["ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE", "ONENOTE_MCP_PLUGIN", "ONENOTE_MCP_UPDATE_CHECK"], env.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Hooks_GuardSettingsJson_WithThePluginsOwnExe()
    {
        // AD-6: the plugin blocks the model from editing settings.json. The pack script copies plugin/ as-is, so the staged
        // plugin carries hooks/hooks.json too.
        var preToolUse = Assert.Single(ReadJson("plugin/hooks/hooks.json").GetProperty("hooks").GetProperty("PreToolUse").EnumerateArray());
        Assert.Equal("Edit|Write|MultiEdit|NotebookEdit|Bash|PowerShell", preToolUse.GetProperty("matcher").GetString());
        var hook = Assert.Single(preToolUse.GetProperty("hooks").EnumerateArray());
        Assert.Equal("command", hook.GetProperty("type").GetString());
        Assert.Equal("\"${CLAUDE_PLUGIN_ROOT}/OneNoteMcp.exe\" hook guard-settings", hook.GetProperty("command").GetString());
        Assert.Contains("Copy-Item -Recurse -Force -Destination $stageDir", ReadText(PackScript), StringComparison.Ordinal);

        var staged = RepoPaths.Combine("dist", "stage", "onenote-com-mcp", "hooks", "hooks.json");
        if (Directory.Exists(RepoPaths.Combine("dist", "stage", "onenote-com-mcp")))
        {
            Assert.True(File.Exists(staged), "The staged plugin must carry hooks/hooks.json; rerun scripts/pack-plugin.ps1.");
        }
    }

    [Fact]
    public void ArchiveUrl_ForAPrereleaseVersion_IsTheExpectedUrl()
    {
        var url = RepoUrl + ArchiveUrlSuffix("0.4.0-rc.1");
        Assert.Equal("https://github.com/sentienceAdjacent/onenote-mcp/releases/download/v0.4.0-rc.1/onenote-com-mcp-0.4.0-rc.1-win-x64.zip", url);
        Assert.Equal("0.4.0-rc.1", VersionOfArchiveUrl(url));
    }

    [Theory]
    [InlineData("0.4.0")]
    [InlineData("0.4.0-rc.1")]
    [InlineData("1.12.3-beta-2.7")]
    public void ArchiveUrl_RoundTripsTheVersion(string version)
    {
        Assert.Equal(version, VersionOfArchiveUrl(RepoUrl + ArchiveUrlSuffix(version)));
    }

    [Theory]
    [InlineData(RepoUrl + "/releases/download/v0.4.0-rc.1/onenote-com-mcp-0.4.0-rc.2-win-x64.zip")]
    [InlineData(RepoUrl + "/releases/download/0.4.0/onenote-com-mcp-0.4.0-win-x64.zip")]
    [InlineData(RepoUrl + "/releases/download/v0.4.0/onenote-com-mcp-0.4.0.zip")]
    public void ArchiveUrl_WhoseTagAndFileDisagree_HasNoVersion(string url)
    {
        Assert.Null(VersionOfArchiveUrl(url));
    }

    [Fact]
    public void Props_FitTheReleaseTagPattern()
    {
        Assert.Matches(WorkflowVersionPattern(), PropsVersion());
    }

    [Fact]
    public void PackScript_UsesTheWorkflowVersionPattern()
    {
        var match = Regex.Match(ReadText(PackScript), @"^\$versionPattern\s*=\s*'(?<p>[^']+)'\s*$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{PackScript} must declare $versionPattern.");
        Assert.Equal(WorkflowVersionPattern(), match.Groups["p"].Value);
    }

    [Theory]
    [InlineData("0.4.0", true)]
    [InlineData("0.4.0-rc.1", true)]
    [InlineData("10.20.30-alpha-1.0", true)]
    [InlineData("0.4", false)]
    [InlineData("v0.4.0", false)]
    [InlineData("01.4.0", false)]
    [InlineData("0.4.0+abc", false)]
    [InlineData("0.4.0-", false)]
    [InlineData("0.4.0-rc..1", false)]
    [InlineData("0.4.0-rc.01", false)]
    [InlineData("0.4.0-0rc.1", true)]
    public void VersionPattern_AcceptsSemverWithAnOptionalPrerelease(string version, bool accepted)
    {
        Assert.Equal(accepted, Regex.IsMatch(version, WorkflowVersionPattern()));
    }

    [Fact]
    public void ReleaseWorkflow_RefusesATagOtherThanVPropsVersion_BeforeBuilding()
    {
        var yaml = ReadText(ReleaseWorkflow).ReplaceLineEndings("\n");
        Assert.Matches(@"(?m)^on:\n\s+push:\n\s+tags:\s*\['v\*'\]\s*$", yaml);

        // The check reads <Version> from the props and compares the tag, case-sensitively, with "v<Version>".
        var check = yaml.IndexOf("name: Check tag against <Version>", StringComparison.Ordinal);
        Assert.True(check >= 0, $"{ReleaseWorkflow} must have the 'Check tag against <Version>' step.");
        Assert.Contains("$tag = $env:GITHUB_REF_NAME", yaml, StringComparison.Ordinal);
        Assert.Contains("Get-Content -Raw Directory.Build.props", yaml, StringComparison.Ordinal);
        Assert.Contains("SelectSingleNode('/Project/PropertyGroup/Version')", yaml, StringComparison.Ordinal);
        Assert.Contains("$version -cnotmatch $env:VERSION_PATTERN", yaml, StringComparison.Ordinal);
        Assert.Contains("$tag -cne \"v$version\"", yaml, StringComparison.Ordinal);

        // Nothing is restored, built or packed before the check.
        foreach (var step in new[] { "name: Restore", "name: Build", "name: Pack plugin" })
        {
            Assert.True(yaml.IndexOf(step, StringComparison.Ordinal) > check, $"'{step}' must come after the tag check.");
        }
    }

    [Fact]
    public void ReleaseWorkflow_RunsEveryCiCheck_WithTheSamePins()
    {
        var release = ReadText(ReleaseWorkflow);
        var ci = ReadText(CiWorkflow);
        foreach (var line in new[]
        {
            "dotnet build OneNoteMcp.slnx --no-restore -c Release -warnaserror",
            "dotnet test tests/OneNoteMcp.Tests --no-build -c Release",
            "dotnet test tests/OneNoteMcp.Integration --no-build -c Release",
            "pwsh -NoProfile -File scripts/pack-plugin.ps1",
            "claude plugin validate --strict guide-plugin",
        })
        {
            Assert.Contains(line, ci, StringComparison.Ordinal);
            Assert.Contains(line, release, StringComparison.Ordinal);
        }

        // The repo root is no longer a marketplace, so neither workflow validates it as one.
        foreach (var yaml in new[] { ci, release })
        {
            Assert.Matches(@"(?m)claude plugin validate --strict dist/stage/onenote-com-mcp\s*$", yaml);
            Assert.DoesNotMatch(@"(?m)claude plugin validate --strict \.\s*$", yaml);
        }

        var pin = new Regex(@"@anthropic-ai/claude-code@(?<v>\S+)");
        var releasePin = pin.Match(release).Groups["v"].Value;
        Assert.NotEqual("", releasePin);
        Assert.Equal(pin.Match(ci).Groups["v"].Value, releasePin);

        foreach (var key in new[] { "dotnet-version", "node-version" })
        {
            var setting = new Regex($@"{key}:\s*'(?<v>[^']+)'");
            var releaseValue = setting.Match(release).Groups["v"].Value;
            Assert.NotEqual("", releaseValue);
            Assert.Equal(setting.Match(ci).Groups["v"].Value, releaseValue);
        }

        // Every action ci.yml uses is used by release.yml at the same version.
        var action = new Regex(@"uses:\s*(?<name>actions/[\w-]+)@(?<v>\S+)");
        var ciActions = action.Matches(ci).ToDictionary(m => m.Groups["name"].Value, m => m.Groups["v"].Value);
        Assert.NotEmpty(ciActions);
        foreach (var (name, version) in ciActions)
        {
            var used = action.Matches(release).Where(m => m.Groups["name"].Value == name).Select(m => m.Groups["v"].Value).ToList();
            Assert.True(used.Count > 0, $"{ReleaseWorkflow} must use {name} like {CiWorkflow}.");
            Assert.All(used, v => Assert.Equal(version, v));
        }
    }

    [Fact]
    public void ReleaseWorkflow_GrantsContentsWriteToOneJobOnly()
    {
        var yaml = ReadText(ReleaseWorkflow);
        Assert.Matches(@"(?m)^permissions:\s*\{\}\s*$", yaml);
        Assert.Single(Regex.Matches(yaml, @"(?m)^\s+contents:\s*write\s*$"));
    }

    /// <summary>The text of one top-level job in a workflow: from its "  name:" line to the next job or the end.</summary>
    private static string JobText(string yaml, string job)
    {
        var lines = yaml.ReplaceLineEndings("\n").Split('\n');
        var start = Array.IndexOf(lines, $"  {job}:");
        Assert.True(start >= 0, $"The workflow must have a job '{job}'.");
        var end = Array.FindIndex(lines, start + 1, l => Regex.IsMatch(l, @"^  [\w-]+:\s*$") || Regex.IsMatch(l, @"^\S"));
        return string.Join('\n', lines[start..(end < 0 ? lines.Length : end)]);
    }

    [Fact]
    public void ReleaseWorkflow_PinsTheCatalogAfterPublish_ForStableReleasesOnly()
    {
        // #338, AD-15: after publish, so a failure never blocks or undoes the release; stable only (Phill, 2026-12-10).
        var job = JobText(ReadText(ReleaseWorkflow), "pin-catalog");
        Assert.Matches(@"(?m)^\s+needs:\s*\[build,\s*publish\]\s*$", job);
        Assert.Matches(@"(?m)^\s+if:\s*needs\.build\.outputs\.prerelease == 'false'\s*$", job);
        Assert.Matches(@"(?m)^\s+permissions:\s*\{\}\s*$", job);
        Assert.Matches(@"(?m)^\s+uses:\s*\./\.github/workflows/pin-catalog\.yml\s*$", job);
        Assert.Matches(@"(?m)^\s+tag:\s*\$\{\{ github\.ref_name \}\}\s*$", job);
    }

    [Fact]
    public void CatalogSyncToken_IsPassedOnlyToPinCatalog()
    {
        // The one cross-repo secret (AD-15) reaches no build or publish step: release.yml names it once, inside pin-catalog,
        // and no workflow other than release.yml and pin-catalog.yml names it at all.
        const string Secret = "secrets.CATALOG_SYNC_TOKEN";
        var release = ReadText(ReleaseWorkflow);
        Assert.Single(Regex.Matches(release, Regex.Escape(Secret)));
        Assert.Contains(Secret, JobText(release, "pin-catalog"), StringComparison.Ordinal);

        var others = Directory.GetFiles(RepoPaths.Combine(".github", "workflows"), "*.yml")
            .Where(f => Path.GetFileName(f) is not ("release.yml" or "pin-catalog.yml"))
            .Where(f => File.ReadAllText(f).Contains("CATALOG_SYNC_TOKEN", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Empty(others);
    }

    [Fact]
    public void PinCatalogWorkflow_DispatchesTheCatalogSync_WithNoOtherPermission()
    {
        var yaml = ReadText(PinCatalogWorkflow).ReplaceLineEndings("\n");

        // Callable from release.yml, and by hand to pin again or to try the failure paths without a release.
        Assert.Matches(@"(?m)^  workflow_call:\s*$", yaml);
        Assert.Matches(@"(?m)^  workflow_dispatch:\s*$", yaml);
        Assert.Matches(@"(?m)^permissions:\s*\{\}\s*$", yaml);
        Assert.Matches(@"(?m)^    permissions:\s*\{\}\s*$", yaml);
        Assert.DoesNotMatch(@"(?m)^\s+(contents|actions):\s*(read|write)\s*$", yaml);

        // The tag reaches the shell through env only, never spliced into a script.
        Assert.Contains("TAG: ${{ inputs.tag }}", yaml, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(yaml, @"\$\{\{\s*inputs\."));
        Assert.Contains("CATALOG: sentienceAdjacent/plugins", yaml, StringComparison.Ordinal);
        Assert.Contains("gh workflow run sync -R \"$CATALOG\" --ref main", yaml, StringComparison.Ordinal);

        int Step(string name)
        {
            var at = yaml.IndexOf($"- name: {name}", StringComparison.Ordinal);
            Assert.True(at >= 0, $"{PinCatalogWorkflow} must have the step '{name}'.");
            return at;
        }

        var tag = Step("Check the tag is a stable release tag");
        var token = Step("Check the token is set");
        var dispatch = Step("Start the catalog's sync");
        var expiry = Step("Warn before the token expires");
        var confirm = Step("Confirm the pin reached the tag");
        Assert.True(tag < token && token < dispatch && dispatch < expiry && expiry < confirm, "The steps must run in this order.");

        // The expiry warning never fails the job.
        Assert.Matches(@"^- name: Warn before the token expires\n\s+continue-on-error: true\n", yaml[expiry..]);
    }

    private const string GuideSkill = "plugin/skills/guide/SKILL.md";
    private const string ToolPrefix = "mcp__plugin_onenote-com-mcp_desktop__";

    private static IReadOnlyList<string> ContractToolNames() =>
        ContractSnapshot.Tools().Select(t => t!["name"]!.GetValue<string>()).ToList();

    /// <summary>
    /// The contract's tools that the skill and the README must name: all of them since story 3.10 documented round 2
    /// (it emptied and removed the exemption stories 3.3–3.8 kept for their tools).
    /// </summary>
    private static IReadOnlyList<string> DocumentedContractToolNames() => ContractToolNames();

    [Fact]
    public void GuideSkill_HasFrontmatterNamedGuide()
    {
        var lines = ReadText(GuideSkill).ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("---", lines[0]);
        var end = Array.IndexOf(lines, "---", 1);
        Assert.True(end > 0, $"{GuideSkill} must close its YAML frontmatter with '---'.");

        var frontmatter = lines[1..end];
        Assert.Contains("name: guide", frontmatter);
        var description = Assert.Single(frontmatter, l => l.StartsWith("description:", StringComparison.Ordinal));
        Assert.NotEqual("", description["description:".Length..].Trim());
    }

    [Fact]
    public void GuideSkill_DescriptionFitsTheLimit()
    {
        // Story 2.12's convention: the frontmatter description stays within 1,024 characters (story 4.10 rewrote it to fit).
        var lines = ReadText(GuideSkill).ReplaceLineEndings("\n").Split('\n');
        var description = Assert.Single(lines[1..Array.IndexOf(lines, "---", 1)], l => l.StartsWith("description:", StringComparison.Ordinal));
        var text = description["description:".Length..].Trim();
        Assert.True(text.Length <= 1024, $"{GuideSkill}'s description is {text.Length} characters; the limit is 1,024.");
    }

    [Fact]
    public void GuideSkill_StaysWithinFifteenThousandCharacters()
    {
        // #319: every client loads SKILL.md whole whenever the guide is used, so it keeps only the rules that always apply,
        // search and the basics; the rest is in references/*.md, read when a task needs it. Counted with LF line endings,
        // so the checkout's line endings don't change the count.
        var length = ReadText(GuideSkill).ReplaceLineEndings("\n").Length;
        Assert.True(length <= 15_000, $"{GuideSkill} is {length:N0} characters; the limit is 15,000. Move text into a references/*.md file.");
    }

    [Fact]
    public void GuideSkill_ReadThisFileTable_LinksEveryReferenceFile()
    {
        // #319: a topic file the table doesn't name is never read, so every references/*.md has a row, and every row's
        // link names a file that exists.
        var lines = ReadText(GuideSkill).ReplaceLineEndings("\n").Split('\n');
        var heading = Array.FindIndex(lines, l => l.StartsWith("## Read this file when", StringComparison.Ordinal));
        Assert.True(heading >= 0, $"{GuideSkill} must have a '## Read this file when…' section.");
        var table = lines.Skip(heading + 1).SkipWhile(l => !l.StartsWith('|')).TakeWhile(l => l.StartsWith('|')).ToList();
        var linked = table
            .SelectMany(l => Regex.Matches(l, @"\]\(references/(?<file>[^)]+)\)"))
            .Select(m => m.Groups["file"].Value)
            .ToHashSet(StringComparer.Ordinal);

        var references = RepoPaths.Combine("plugin", "skills", "guide", "references");
        var files = Directory.EnumerateFiles(references, "*.md", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(references, f).Replace('\\', '/'))
            .ToList();
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.True(linked.Contains(f), $"{GuideSkill}'s 'Read this file when…' table must link references/{f}."));
        Assert.All(linked, f => Assert.True(File.Exists(Path.Combine(references, f)), $"{GuideSkill}'s table links references/{f}, which doesn't exist."));
    }

    [Fact]
    public void GuideSkill_SaysNoDialogAsksForATypedName()
    {
        // #254 and #255 made the write and permanent-delete confirmations one click, in the dialogs and the form (entry 14).
        var stale = new Regex(@"type (its|the object's|the notebook's) name|typed another name", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Assert.All(GuideSkillTexts(), text => Assert.DoesNotMatch(stale, text));
    }

    [Fact]
    public void GuideSkill_MentionsEveryContractTool()
    {
        // AD-14: a tool added to the contract snapshot fails here until the skill covers it.
        // Whole names only, so get_hierarchy isn't satisfied by get_hierarchy_parent.
        var named = NamedTools();
        var names = DocumentedContractToolNames();
        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.True(named.Contains(name), $"{GuideSkill} or its references/*.md must name {ToolPrefix}{name}."));
    }

    [Fact]
    public void GuideSkill_NamesOnlyContractTools()
    {
        var names = ContractToolNames().ToHashSet(StringComparer.Ordinal);
        var named = NamedTools();
        Assert.NotEmpty(named);
        Assert.All(named, name => Assert.True(names.Contains(name), $"{GuideSkill} or its references/*.md names '{ToolPrefix}{name}', which is not in the tool contract."));
    }

    /// <summary>
    /// The prefix Claude Code gives the plugin's tools, built from the manifests: <c>mcp__plugin_&lt;plugin name&gt;_&lt;server key&gt;__</c>.
    /// Hyphens in the plugin name stay as they are (story 1.10 called <c>mcp__plugin_onenote-mcp_onenote__get_hierarchy</c>).
    /// </summary>
    private static string ManifestToolPrefix()
    {
        var plugin = ReadJson(PluginManifest).GetProperty("name").GetString();
        var server = Assert.Single(ReadJson(McpConfig).GetProperty("mcpServers").EnumerateObject()).Name;
        return $"mcp__plugin_{plugin}_{server}__";
    }

    [Fact]
    public void ToolPrefix_IsTheOneTheManifestsGive()
    {
        // #275: renaming the plugin or its server key fails here until GuideSkill's prefix (which the guide zip reads)
        // and this file's own literal follow.
        var prefix = ManifestToolPrefix();
        Assert.Equal(ToolPrefix, prefix);
        Assert.Equal(OneNoteMcp.Server.GuideSkill.PluginToolPrefix, prefix);

        // The guide also names the plugin's server on its own (plugin_<name>_desktop), without the mcp__ around it.
        var server = prefix["mcp__".Length..^"__".Length];
        var named = GuideSkillTexts().SelectMany(text => Regex.Matches(text, @"plugin_[A-Za-z0-9-]+_desktop")).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        Assert.All(named, name => Assert.Equal(server, name));
    }

    [Fact]
    public void PluginToolNames_FitTheSixtyFourCharacterLimit()
    {
        // #275: a tool name may be 1 to 64 letters, digits, '_' or '-', and the plugin's names carry the prefix. Every
        // tool any connection role sees counts, so the form's request_permission and answer_permission do too.
        var prefix = ManifestToolPrefix();
        var roles = ContractSnapshot.ReadCompact()["roles"]!.AsObject().Select(r => r.Key);
        var names = ContractToolNames().Concat(roles.SelectMany(ContractSnapshot.RoleTools)).Distinct(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(names);
        var valid = new Regex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
        var tooLong = names.Select(n => prefix + n).Where(n => !valid.IsMatch(n)).Select(n => $"{n} ({n.Length})").ToList();
        Assert.True(tooLong.Count == 0, $"Over 64 characters or not [A-Za-z0-9_-]: {string.Join(", ", tooLong)}.");
    }

    /// <summary>
    /// Every whole tool name the skill writes after <see cref="ToolPrefix"/>, in <c>SKILL.md</c> and in the files of its
    /// <c>references</c> folder, which the skill tells the model to read (story 2.12 Q2).
    /// </summary>
    private static HashSet<string> NamedTools() =>
        GuideSkillTexts()
            .SelectMany(text => Regex.Matches(text, Regex.Escape(ToolPrefix) + @"(?<name>\w+)"))
            .Select(m => m.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> GuideSkillTexts()
    {
        yield return ReadText(GuideSkill);
        var references = RepoPaths.Combine("plugin", "skills", "guide", "references");
        if (Directory.Exists(references))
        {
            foreach (var file in Directory.EnumerateFiles(references, "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                yield return File.ReadAllText(file);
            }
        }
    }

    private const string Readme = "README.md";

    [Fact]
    public void Readme_NamesEveryContractTool()
    {
        // Whole names in backticks, so get_hierarchy isn't satisfied by get_hierarchy_parent.
        var readme = ReadText(Readme);
        var names = DocumentedContractToolNames();
        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.True(readme.Contains($"`{name}`", StringComparison.Ordinal), $"{Readme} must name `{name}`."));
    }

    [Fact]
    public void Readme_DocumentsPurge_AsBuilt()
    {
        // Story 1.13 (AD-19): purge exists, so no "(planned)" sentence may describe it. The journal exists too (story
        // 2.8; the README's Recovery journal section, story 2.12). The README also says what purge leaves alone and that
        // the journal holds note content.
        var readme = ReadText(Readme).ReplaceLineEndings("\n");
        Assert.DoesNotMatch(@"(?i)\(planned[^)]*\)\**\s*[^.\n]*purge", readme);
        Assert.DoesNotContain("by hand", readme, StringComparison.Ordinal);
        Assert.Contains("uninstall --purge", readme, StringComparison.Ordinal);
        Assert.Contains("tool-results", readme, StringComparison.Ordinal);
        Assert.Contains("copies of your note content", readme, StringComparison.Ordinal);
        Assert.Contains("plugin's install folder", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void PluginSource_HasNoBinFolder()
    {
        Assert.False(Directory.Exists(RepoPaths.Combine("plugin", "bin")), "plugin/bin must not exist (AD-15).");
    }
}
