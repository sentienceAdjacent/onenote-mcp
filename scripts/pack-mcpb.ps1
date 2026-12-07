#Requires -Version 7
<#
.SYNOPSIS
  Builds the Claude desktop app extension: dist/onenote-com-mcp.mcpb.

.DESCRIPTION
  Wraps the exe that scripts/pack-plugin.ps1 staged (dist/stage/onenote-com-mcp/OneNoteMcp.exe, the same bytes the release
  ships as its bare OneNoteMcp.exe) with mcpb/manifest.json into dist/onenote-com-mcp.mcpb, using a pinned packer. Writes
  <Version> from Directory.Build.props into the staged manifest, validates and packs it, then opens the archive and
  checks it holds exactly manifest.json and server/OneNoteMcp.exe, with the staged bytes. Writes the bundle's
  SHA-256 beside it as dist/onenote-com-mcp.mcpb.sha256 (sha256sum format: "<hex>  onenote-com-mcp.mcpb"). The release workflow
  (.github/workflows/release.yml) runs it after pack-plugin.ps1 and uploads exactly these bytes.

  Run scripts/pack-plugin.ps1 first.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$stagedExe = Join-Path $dist 'stage/onenote-com-mcp/OneNoteMcp.exe'
$sourceManifest = Join-Path $root 'mcpb/manifest.json'
$stageDir = Join-Path $dist 'mcpb'
$checkDir = Join-Path $dist 'mcpb-check'
$bundleName = 'onenote-com-mcp.mcpb'
$bundle = Join-Path $dist $bundleName
$shaFile = "$bundle.sha256"
# Pinned so a packer change can't alter a release unannounced. Bump it deliberately.
$packer = '@anthropic-ai/mcpb@2.1.2'

function Invoke-Native([string]$what, [scriptblock]$call) {
    $output = & $call
    if ($LASTEXITCODE -ne 0) {
        $output | Out-Host
        throw "$what failed with exit code $LASTEXITCODE."
    }
    return $output
}

function Get-Sha256([string]$path) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
}

$props = [xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))
$version = "$($props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText)".Trim()
# Keep in sync with VERSION_PATTERN in .github/workflows/release.yml (McpbPackagingTests checks it).
$versionPattern = '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(\.(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?$'
if ($version -cnotmatch $versionPattern) { throw "Unexpected <Version> '$version': expected semver, optionally with a prerelease suffix." }

# Start clean: a stale staging folder, check folder or bundle from an earlier run never leaks in.
foreach ($path in @($stageDir, $checkDir, $bundle, $shaFile)) {
    if (Test-Path -LiteralPath $path) { Remove-Item -Recurse -Force -LiteralPath $path }
}

if (-not (Test-Path -LiteralPath $stagedExe -PathType Leaf)) {
    throw "The staged exe $stagedExe is missing: run scripts/pack-plugin.ps1 first."
}

# Stage: the manifest with the version after its name, and the exe under server/.
New-Item -ItemType Directory -Force (Join-Path $stageDir 'server') | Out-Null
$manifest = Get-Content -Raw $sourceManifest | ConvertFrom-Json -AsHashtable
if ($manifest.Contains('version')) { throw "$sourceManifest must not carry a 'version': this script writes it." }
$ordered = [ordered]@{}
foreach ($key in $manifest.Keys) {
    $ordered[$key] = $manifest[$key]
    if ($key -eq 'name') { $ordered['version'] = $version }
}
if (-not $ordered.Contains('version')) { throw "$sourceManifest has no 'name'." }
$stagedManifest = Join-Path $stageDir 'manifest.json'
($ordered | ConvertTo-Json -Depth 10) + "`n" | Set-Content -NoNewline -Encoding utf8NoBOM $stagedManifest
Copy-Item -Force -LiteralPath $stagedExe -Destination (Join-Path $stageDir 'server/OneNoteMcp.exe')

Invoke-Native 'mcpb validate' { npx -y $packer validate $stagedManifest } | Out-Host
Invoke-Native 'mcpb pack' { npx -y $packer pack $stageDir $bundle } | Out-Host
if (-not (Test-Path -LiteralPath $bundle -PathType Leaf)) { throw "mcpb pack did not produce $bundle." }

# Check what was packed: exactly the two files, with the staged bytes.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($bundle)
try {
    $names = @($archive.Entries | Where-Object { -not $_.FullName.EndsWith('/') } | ForEach-Object { $_.FullName.Replace('\', '/') } | Sort-Object)
} finally {
    $archive.Dispose()
}
$expected = @('manifest.json', 'server/OneNoteMcp.exe')
if (($names -join '|') -cne ($expected -join '|')) {
    throw "$bundleName holds [$($names -join ', ')]; expected exactly [$($expected -join ', ')]."
}
[System.IO.Compression.ZipFile]::ExtractToDirectory($bundle, $checkDir)
$exeHash = Get-Sha256 $stagedExe
$packedExeHash = Get-Sha256 (Join-Path $checkDir 'server/OneNoteMcp.exe')
if ($packedExeHash -cne $exeHash) { throw "The packed OneNoteMcp.exe ($packedExeHash) differs from the staged exe ($exeHash)." }
if ((Get-Sha256 (Join-Path $checkDir 'manifest.json')) -cne (Get-Sha256 $stagedManifest)) {
    throw "The packed manifest.json differs from the staged one."
}
Remove-Item -Recurse -Force -LiteralPath $checkDir

$hash = Get-Sha256 $bundle
"$hash  $bundleName`n" | Set-Content -NoNewline -Encoding utf8NoBOM $shaFile
Write-Output "mcpb:   $bundle"
Write-Output "sha256 file: $shaFile"
Write-Output "sha256: $hash"
Write-Output "exe sha256: $exeHash"
