using System.Reflection;
using ModelContextProtocol.Extensions.Skills;

namespace OneNoteMcp.Server;

/// <summary>
/// The plugin's guide skill, served as an MCP skill (AD-15, Skills over MCP) so a client that adds the server without the
/// plugin gets it. The files are embedded from <c>plugin/skills/guide</c> at build, so there is one source of the text.
/// The plugin sets <see cref="PluginVariable"/> to <c>1</c>, and then the server doesn't serve it, so the guide never shows twice.
/// </summary>
public static class GuideSkill
{
    /// <summary>Set to exactly <c>1</c> by the plugin's <c>.mcp.json</c>; any other value, or none, serves the skill.</summary>
    public const string PluginVariable = "ONENOTE_MCP_PLUGIN";

    /// <summary>The plugin's tool-name prefix. Without the plugin the client names the server itself, so the served text
    /// uses bare tool names (Phill, 2026-12-06, decision 1).</summary>
    public const string PluginToolPrefix = "mcp__plugin_onenote-com-mcp_desktop__";

    private const string ResourcePrefix = "OneNoteMcp.Server.Guide/";

    /// <summary>Whether the skill is served, given the server's environment.</summary>
    public static bool Serves(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment(PluginVariable) != "1";
    }

    /// <summary>The served files: each embedded guide file by its path in the skill (<c>SKILL.md</c>,
    /// <c>references/…</c>), with the plugin's tool-name prefix removed.</summary>
    public static IReadOnlyList<(string Path, string Text)> Files()
    {
        var assembly = typeof(GuideSkill).Assembly;
        var files = new List<(string, string)>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The embedded guide file {name} is missing.");
            using var reader = new StreamReader(stream);
            var path = name[ResourcePrefix.Length..].Replace('\\', '/');
            files.Add((path, Serve(reader.ReadToEnd())));
        }

        if (!files.Any(f => f.Item1 == "SKILL.md"))
        {
            throw new InvalidOperationException("The embedded guide has no SKILL.md.");
        }

        return files;
    }

    /// <summary>The one rewrite the served text gets: the plugin's tool-name prefix removed.</summary>
    public static string Serve(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace(PluginToolPrefix, string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The skill package: every guide file, its manifest computed from the served bytes.</summary>
    public static McpServerSkillPackage Package() =>
        McpServerSkillPackage.Create(
            Files().Select(f => McpServerSkillFile.FromText(f.Path, f.Text, "text/markdown")),
            new McpServerSkillPackageCreateOptions());
}
