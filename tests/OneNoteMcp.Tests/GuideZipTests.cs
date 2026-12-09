using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OneNoteMcp.Server;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>Packs the desktop guide once, into a temporary folder, for <see cref="GuideZipTests"/>.</summary>
public sealed class PackedGuide : IDisposable
{
    private readonly TempDirectory temp = new();

    public PackedGuide()
    {
        var (exitCode, output) = GuideZipTests.RunPackScript(temp.Path);
        Assert.True(exitCode == 0, $"scripts/pack-guide.ps1 failed ({exitCode}):\n{output}");
        Zip = temp.Combine(GuideZipTests.SkillName() + ".zip");
    }

    public string Zip { get; }

    public void Dispose() => temp.Dispose();
}

/// <summary>
/// #251: the guide as a skill desktop-app users upload, onenote-com-mcp-guide.zip. Its text is the server's served guide
/// (GuideSkill, #256: the plugin's tool-name prefix removed), with only the frontmatter name changed to the folder's name,
/// so plugin/skills/guide stays the one source. The release workflow attaches it and its .sha256.
/// </summary>
public sealed class GuideZipTests(PackedGuide packed) : IClassFixture<PackedGuide>
{
    private const string PackScript = "scripts/pack-guide.ps1";
    private const string ReleaseWorkflow = ".github/workflows/release.yml";

    private static string ReadText(string relativePath) => File.ReadAllText(RepoPaths.Combine(relativePath.Split('/')));

    /// <summary>The skill's name, from the one place it is set: the pack script's <c>$SkillName</c>.</summary>
    internal static string SkillName()
    {
        var match = Regex.Match(ReadText(PackScript), @"^\$SkillName = '(?<name>[^']+)'\s*$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{PackScript} must set $SkillName.");
        return match.Groups["name"].Value;
    }

    internal static (int ExitCode, string Output) RunPackScript(string outputDirectory, string? guideDirectory = null, string? pluginDirectory = null)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", RepoPaths.Combine("scripts", "pack-guide.ps1"), "-OutputDirectory", outputDirectory })
        {
            start.ArgumentList.Add(arg);
        }

        if (guideDirectory is not null)
        {
            start.ArgumentList.Add("-GuideDirectory");
            start.ArgumentList.Add(guideDirectory);
        }

        if (pluginDirectory is not null)
        {
            start.ArgumentList.Add("-Plugin");
            start.ArgumentList.Add("-PluginDirectory");
            start.ArgumentList.Add(pluginDirectory);
        }

        using var process = Process.Start(start)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{PackScript} did not finish in 2 minutes.");
        }

        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string ReadEntry(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    /// <summary>What each zipped file must hold: the served guide, with SKILL.md's name line set to the skill's name.</summary>
    internal static Dictionary<string, string> ExpectedFiles()
    {
        var name = SkillName();
        return GuideSkill.Files().ToDictionary(
            f => $"{name}/{f.Path}",
            f => f.Path == "SKILL.md" ? Regex.Replace(f.Text, @"(?m)^name: guide(?=\r?$)", "name: " + name) : f.Text,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Zip_HoldsTheSkillFolderAtItsTopLevel_WithEveryGuideFile()
    {
        using var zip = ZipFile.OpenRead(packed.Zip);
        var entries = zip.Entries.Select(e => e.FullName).Where(n => !n.EndsWith('/')).Order(StringComparer.Ordinal).ToList();

        Assert.All(entries, n => Assert.DoesNotContain('\\', n));
        Assert.Equal(ExpectedFiles().Keys.Order(StringComparer.Ordinal), entries);
        Assert.Contains($"{SkillName()}/SKILL.md", entries);
        Assert.Equal(12, entries.Count); // SKILL.md and 11 references/*.md (#319)
    }

    [Fact]
    public void Zip_HoldsTheServedGuide_WithOnlyTheNameChanged()
    {
        using var zip = ZipFile.OpenRead(packed.Zip);
        var expected = ExpectedFiles();
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            var text = ReadEntry(entry);
            Assert.Equal(expected[entry.FullName], text);
            Assert.DoesNotContain(GuideSkill.PluginToolPrefix, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Zip_SkillFrontmatter_NamesTheFolder_AndItsDescriptionFitsTheLimit()
    {
        using var zip = ZipFile.OpenRead(packed.Zip);
        var name = SkillName();
        var lines = ReadEntry(zip.GetEntry($"{name}/SKILL.md")!).ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("---", lines[0]);
        var frontmatter = lines[1..Array.IndexOf(lines, "---", 1)];

        Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", name);
        Assert.True(name.Length <= 64);
        Assert.Equal($"name: {name}", Assert.Single(frontmatter, l => l.StartsWith("name:", StringComparison.Ordinal)));
        var description = Assert.Single(frontmatter, l => l.StartsWith("description:", StringComparison.Ordinal))["description:".Length..].Trim();
        Assert.InRange(description.Length, 1, 1024);
    }

    [Fact]
    public void Sha256File_MatchesTheZip_InSha256sumFormat()
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(packed.Zip)));
        Assert.Equal($"{hash}  {SkillName()}.zip\n", File.ReadAllText(packed.Zip + ".sha256"));
    }

    [Fact]
    public void PackScript_StartsClean_SoAStaleStageFileNeverShips()
    {
        using var temp = new TempDirectory();
        var stale = Path.Combine(temp.Path, "guide-stage", SkillName(), "stale.md");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllText(stale, "left over\n");
        File.WriteAllText(temp.Combine(SkillName() + ".zip"), "not a zip");

        var (exitCode, output) = RunPackScript(temp.Path);

        Assert.True(exitCode == 0, output);
        using var zip = ZipFile.OpenRead(temp.Combine(SkillName() + ".zip"));
        Assert.DoesNotContain(zip.Entries, e => e.Name == "stale.md");
    }

    [Fact]
    public void PackScript_WithoutSkillMd_FailsAndWritesNoZip()
    {
        using var temp = new TempDirectory();
        var guide = Directory.CreateDirectory(temp.Combine("guide")).FullName;
        File.WriteAllText(Path.Combine(guide, "other.md"), "# not a skill\n");
        var output = Directory.CreateDirectory(temp.Combine("out")).FullName;

        var (exitCode, text) = RunPackScript(output, guide);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("SKILL.md", text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(output, SkillName() + ".zip")));
    }

    [Fact]
    public void ReleaseWorkflow_PacksAndAttachesTheGuide_UnderTheScriptsName()
    {
        var yaml = ReadText(ReleaseWorkflow).ReplaceLineEndings("\n");
        var name = Regex.Match(yaml, @"^\s*GUIDE_NAME:\s*(?<n>\S+)\s*$", RegexOptions.Multiline);
        Assert.True(name.Success, $"{ReleaseWorkflow} must declare GUIDE_NAME.");
        Assert.Equal(SkillName(), name.Groups["n"].Value);

        var pack = yaml.IndexOf("pwsh -NoProfile -File scripts/pack-guide.ps1", StringComparison.Ordinal);
        var add = yaml.IndexOf("name: Add the desktop guide to the release assets", StringComparison.Ordinal);
        var upload = yaml.IndexOf("uses: actions/upload-artifact", StringComparison.Ordinal);
        Assert.True(pack > 0 && add > pack && upload > add, "The guide is packed, then added to dist/release, before the upload.");

        Assert.Matches(@"gh release create [^\n]*\\\n(\s+[^\n]*\\\n)*\s+[^\n]*""\$GUIDE_NAME\.zip"" ""\$GUIDE_NAME\.zip\.sha256""", yaml);
        Assert.Equal(2, Regex.Matches(yaml, @"(?m)^\s*sha256sum -c [^\n]*""\$GUIDE_NAME\.zip\.sha256""\s*$").Count);
    }

    [Fact]
    public void Readme_NamesTheGuideZip()
    {
        Assert.Contains($"`{SkillName()}.zip`", ReadText("README.md"), StringComparison.Ordinal);
    }
}
