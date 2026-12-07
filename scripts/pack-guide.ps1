#Requires -Version 7
<#
.SYNOPSIS
  Builds the desktop guide skill: dist/onenote-com-mcp-guide.zip.

.DESCRIPTION
  The Claude desktop app's chat doesn't load a skill served over MCP, so its users upload the guide
  themselves (Customize > Skills). This packs the plugin's guide (plugin/skills/guide) as that skill:
  the skill folder at the zip's top level, the plugin's tool-name prefix removed exactly as the server
  does when it serves the guide (GuideSkill.Serve), and the frontmatter name set to the folder's name.
  Nothing else changes, so the text stays the one source. GuideZipTests checks the output against
  GuideSkill.Files().

  Writes <name>.zip and <name>.zip.sha256 (sha256sum format: "<hex>  <file name>") to
  -OutputDirectory (default dist), and prints the zip path and the hash. The release workflow
  (.github/workflows/release.yml) runs it and attaches exactly these bytes.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    # The guide to pack; tests point it elsewhere. Default: plugin/skills/guide.
    [string]$GuideDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The skill's name, its folder and the zip's name. The one place to change it: release.yml's
# GUIDE_NAME and the README are checked against it (GuideZipTests).
$SkillName = 'onenote-com-mcp-guide'

$root = Split-Path -Parent $PSScriptRoot

# The plugin's tool-name prefix, read from its one definition, GuideSkill.PluginToolPrefix in the server, so a
# plugin rename changes it in one place (GuideZipTests compares the output with GuideSkill.Files()).
$guideSkillSource = Join-Path $root 'src/OneNoteMcp.Server/GuideSkill.cs'
$prefixMatches = [regex]::Matches((Get-Content -Raw $guideSkillSource), 'const string PluginToolPrefix = "(?<p>[^"]+)";')
if ($prefixMatches.Count -ne 1) { throw "Expected one PluginToolPrefix constant in $guideSkillSource; found $($prefixMatches.Count)." }
$pluginToolPrefix = $prefixMatches[0].Groups['p'].Value
$source = if ($GuideDirectory) { [System.IO.Path]::GetFullPath($GuideDirectory) } else { Join-Path $root 'plugin/skills/guide' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'dist' }
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$stageRoot = Join-Path $OutputDirectory 'guide-stage'
$stage = Join-Path $stageRoot $SkillName
$zipName = "$SkillName.zip"
$zip = Join-Path $OutputDirectory $zipName
$shaFile = "$zip.sha256"

if (-not (Test-Path -PathType Leaf (Join-Path $source 'SKILL.md'))) { throw "The guide has no SKILL.md in $source." }

# Start clean: a stale stage or zip from an earlier run never leaks in.
foreach ($path in @($stageRoot, $zip, $shaFile)) {
    if (Test-Path $path) { Remove-Item -Recurse -Force $path }
}
New-Item -ItemType Directory -Force $stage | Out-Null

$utf8 = [System.Text.UTF8Encoding]::new($false)
$files = Get-ChildItem -Recurse -File -Filter '*.md' $source
foreach ($file in $files) {
    $relative = [System.IO.Path]::GetRelativePath($source, $file.FullName)
    $text = [System.IO.File]::ReadAllText($file.FullName).Replace($pluginToolPrefix, '')
    if ($relative -eq 'SKILL.md') {
        $pattern = '(?m)^name: guide(?=\r?$)'
        $count = [regex]::Matches($text, $pattern).Count
        if ($count -ne 1) { throw "SKILL.md must have exactly one 'name: guide' line; found $count." }
        $text = [regex]::Replace($text, $pattern, "name: $SkillName")
    }
    $target = Join-Path $stage $relative
    New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null
    [System.IO.File]::WriteAllText($target, $text, $utf8)
}

# The skill folder at the zip's top level; .NET writes entry names with '/'.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
"$hash  $zipName`n" | Set-Content -NoNewline -Encoding utf8NoBOM $shaFile
Write-Output "zip:    $zip"
Write-Output "sha256 file: $shaFile"
Write-Output "sha256: $hash"
