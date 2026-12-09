#Requires -Version 7
<#
.SYNOPSIS
  Story 1.13's clean-machine check: shows that `OneNoteMcp uninstall --purge` removed only OneNoteMcp's files.

.DESCRIPTION
  Run it twice around the purge:

    pwsh -File scripts/clean-install-check.ps1 -Phase Before
    & "<path>\OneNoteMcp.exe" uninstall --purge
    pwsh -File scripts/clean-install-check.ps1 -Phase After

  Each phase snapshots:
    - every file and folder under the shared folder %USERPROFILE%\.onenote-mcp (story #260, AD-10) and the old
      folders %APPDATA%\OneNoteMcp and %LOCALAPPDATA%\OneNoteMcp, which purge still clears (recursively);
    - the top-level listing of %USERPROFILE%, %APPDATA% and %LOCALAPPDATA% (their parents);
    - every file under the plugin's install folder, %USERPROFILE%\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp,
      which purge must leave alone.

  After compares the two snapshots and prints counts and PASS or FAIL only: never a path, a file name or any file
  content, so its output can be committed. The snapshots themselves (paths and sizes, no content) stay in -OutDir
  for a local look; never commit them.

  PASS means: something was removed from the OneNoteMcp folders, nothing is left in them except files purge
  doesn't own (counted as foreign) and opened copies purge skipped (it keeps any copy it can't tell is closed in
  OneNote, which is every copy when OneNote isn't running), nothing else at the top of %USERPROFILE%, %APPDATA% or
  %LOCALAPPDATA% disappeared, and the plugin's install folder is unchanged.

  Exit code: 0 PASS, 1 FAIL, 2 bad usage (After without Before).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Before', 'After')]
    [string]$Phase,

    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'onenote-mcp-clean-check'),

    # Rehearsal only: stand-ins for %USERPROFILE%, %APPDATA%, %LOCALAPPDATA% and the plugin's install folder, so the
    # script can be tried on a temp tree with the files laid out (and removed) by hand. With ONENOTE_MCP_SETTINGS_PATH
    # pointing into the %APPDATA% stand-in, the journal, the pending-write records and the opened copies follow it into
    # 'journal', 'pending-writes' and 'opened' folders beside it, unless their own overrides are set. Don't rehearse
    # with the exe: purge always clears this user's real %USERPROFILE%\.onenote-mcp and old folders too, whatever the
    # overrides say (UninstallCommand's PurgeFolders).
    [string]$UserProfileRoot = [Environment]::GetFolderPath('UserProfile'),
    [string]$AppDataRoot = [Environment]::GetFolderPath('ApplicationData'),
    [string]$LocalAppDataRoot = [Environment]::GetFolderPath('LocalApplicationData'),
    [string]$PluginRoot = (Join-Path ([Environment]::GetFolderPath('UserProfile')) '.claude\plugins\cache\sentienceadjacent\onenote-com-mcp')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$userProfile = $UserProfileRoot
$appData = $AppDataRoot
$localAppData = $LocalAppDataRoot
$sharedRoot = Join-Path $userProfile '.onenote-mcp'
$roamingRoot = Join-Path $appData 'OneNoteMcp'
$localRoot = Join-Path $localAppData 'OneNoteMcp'
$ownRoots = @($sharedRoot, $roamingRoot, $localRoot)
$parents = @($userProfile, $appData, $localAppData)

# The exact places purge targets (src/OneNoteMcp.Server/Cli/UninstallCommand.cs and the name patterns it uses from
# JournalFiles, PendingWrites, ApprovalsStore, DarkModeMarkerFile and FileLog; default locations, top level only). A
# file anywhere else under the OneNoteMcp folders is foreign, even when its name looks like one of ours. Opened copies
# are handled apart (Test-OpenedCopyFile).
$guid = '(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})'
$entry = "\d{8}T\d{9}-\d+-$guid"
$settingsPattern = '^(settings\.json|\.settings\..+\.tmp|approvals\.json|\.approvals\..+\.tmp)$'
$journalPattern = "^(${entry}\.json\.gz|\.${entry}\.json\.gz\.tmp)$"
$backupPattern = "^${entry}\.one$"
$copyPattern = "^(${entry}\.(?:0|[1-9]\d{0,8})\.bin|\.${entry}\.(?:0|[1-9]\d{0,8})\.bin\.tmp)$"
$pendingPattern = '^\d{8}T\d{9}-\d+-[0-9a-fA-F]{32}\.pending$'
$logPattern = '^onenote-mcp-.*\.log$'
$markerPattern = '^dark-mode-switch\.json$'

function Get-DataTargets([string]$root) {
    # What purge clears in the shared folder and the old local folder: the journal with its backups and copies of
    # attachments, the logs, the pending-write records and AD-7's page-background marker.
    $journal = Join-Path $root 'journal'
    @(
        @{ Folder = $journal; Pattern = $journalPattern },
        @{ Folder = (Join-Path $journal 'backups'); Pattern = $backupPattern },
        @{ Folder = (Join-Path $journal 'files'); Pattern = $copyPattern },
        @{ Folder = (Join-Path $root 'logs'); Pattern = $logPattern },
        @{ Folder = (Join-Path $root 'pending-writes'); Pattern = $pendingPattern },
        @{ Folder = $root; Pattern = $markerPattern }
    )
}

$purgeTargets = @(
    # The shared folder (story #260): settings.json and approvals.json with their temporary files, and every data file.
    @{ Folder = $sharedRoot; Pattern = $settingsPattern }
    Get-DataTargets $sharedRoot
    # The old folders, which stay in place after the move and are still purged: settings in %APPDATA%, data in %LOCALAPPDATA%.
    @{ Folder = $roamingRoot; Pattern = $settingsPattern }
    Get-DataTargets $localRoot
    # With ONENOTE_MCP_SETTINGS_PATH in the %APPDATA% stand-in (the rehearsal above), the journal and the pending-write
    # records sit beside the settings file.
    @{ Folder = (Join-Path $roamingRoot 'journal'); Pattern = $journalPattern },
    @{ Folder = (Join-Path $roamingRoot 'pending-writes'); Pattern = $pendingPattern }
)

# Opened copies (story 3.8): purge removes, whole, each folder in an 'opened' folder that holds this marker file.
$openedFolders = @((Join-Path $sharedRoot 'opened'), (Join-Path $localRoot 'opened'), (Join-Path $roamingRoot 'opened'))
$openedMarker = '.onenote-mcp-opened'

function Test-PurgeTarget([string]$path) {
    $folder = Split-Path -Parent $path
    $name = Split-Path -Leaf $path
    [bool]($purgeTargets | Where-Object { $folder -ieq $_.Folder -and $name -match $_.Pattern })
}

# The opened copies in a snapshot's entries: folders directly in an 'opened' folder that hold the marker file.
function Get-MarkedCopies($entries) {
    @($entries | Where-Object { -not $_.Folder -and (Split-Path -Leaf $_.Path) -ieq $openedMarker } |
        ForEach-Object { Split-Path -Parent $_.Path } |
        Where-Object { $parent = Split-Path -Parent $_; @($openedFolders | Where-Object { $_ -ieq $parent }).Count -gt 0 })
}

function Test-InCopy([string]$path, $copies) {
    [bool](@($copies | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }).Count)
}

# Mark-of-the-Web on the plugin's installed exe (story-release-pipeline-plan.md moved this check here). Reported only.
function Get-MarkOfTheWeb {
    $exe = Get-ChildItem -LiteralPath $PluginRoot -Filter 'OneNoteMcp.exe' -Recurse -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $exe) { return 'no plugin exe found' }
    if (Get-Item -LiteralPath $exe.FullName -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue) { 'yes' } else { 'no' }
}

function Get-Entries([string]$folder, [switch]$Recurse) {
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) { return @() }
    @(Get-ChildItem -LiteralPath $folder -Force -Recurse:$Recurse -ErrorAction SilentlyContinue |
        ForEach-Object {
            [pscustomobject]@{
                Path   = $_.FullName
                Folder = $_.PSIsContainer
                Length = if ($_.PSIsContainer) { 0 } else { $_.Length }
            }
        })
}

function New-Snapshot {
    [pscustomobject]@{
        TakenAt = (Get-Date).ToUniversalTime().ToString('o')
        Own     = @($ownRoots | ForEach-Object {
                if (Test-Path -LiteralPath $_ -PathType Container) { [pscustomobject]@{ Path = $_; Folder = $true; Length = 0 } }
                Get-Entries $_ -Recurse
            })
        Parents = @($parents | ForEach-Object { Get-Entries $_ })
        Plugin  = @(Get-Entries $pluginRoot -Recurse | Where-Object { -not $_.Folder })
    }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$beforeFile = Join-Path $OutDir 'before.json'
$afterFile = Join-Path $OutDir 'after.json'

if ($Phase -eq 'Before') {
    $snapshot = New-Snapshot
    $snapshot | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $beforeFile -Encoding utf8NoBOM
    Remove-Item -LiteralPath $afterFile -ErrorAction SilentlyContinue
    $ownFiles = @($snapshot.Own | Where-Object { -not $_.Folder })
    Write-Output "Before: $($ownFiles.Count) files in the OneNoteMcp folders, $($snapshot.Plugin.Count) files in the plugin's install folder."
    Write-Output "Mark-of-the-Web (Zone.Identifier) on the plugin's OneNoteMcp.exe: $(Get-MarkOfTheWeb)"
    Write-Output "Now run: OneNoteMcp.exe uninstall --purge, then this script with -Phase After."
    exit 0
}

if (-not (Test-Path -LiteralPath $beforeFile)) {
    Write-Output "No 'Before' snapshot in -OutDir. Run with -Phase Before first."
    exit 2
}

$before = Get-Content -Raw -LiteralPath $beforeFile | ConvertFrom-Json
$after = New-Snapshot
$after | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $afterFile -Encoding utf8NoBOM

function New-PathSet($paths) {
    $set = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($path in @($paths)) { if ($path) { [void]$set.Add($path) } }
    , $set
}

$afterOwn = New-PathSet ($after.Own | ForEach-Object { $_.Path })
$removedOwn = @($before.Own | Where-Object { -not $afterOwn.Contains($_.Path) })
$removedOwnFiles = @($removedOwn | Where-Object { -not $_.Folder })
$removedOwnFolders = @($removedOwn | Where-Object { $_.Folder })
$copiesBefore = @(Get-MarkedCopies $before.Own)
$removedNotOwnName = @($removedOwnFiles | Where-Object { -not (Test-PurgeTarget $_.Path) -and -not (Test-InCopy $_.Path $copiesBefore) })

$leftFiles = @($after.Own | Where-Object { -not $_.Folder })
$leftOwnName = @($leftFiles | Where-Object { Test-PurgeTarget $_.Path })
$copiesAfter = @(Get-MarkedCopies $after.Own)
$leftCopyFiles = @($leftFiles | Where-Object { -not (Test-PurgeTarget $_.Path) -and (Test-InCopy $_.Path $copiesAfter) })
$leftForeign = $leftFiles.Count - $leftOwnName.Count - $leftCopyFiles.Count

$afterParents = New-PathSet ($after.Parents | ForEach-Object { $_.Path })
$ownRootSet = New-PathSet $ownRoots
$removedElsewhere = @($before.Parents | Where-Object { -not $afterParents.Contains($_.Path) -and -not $ownRootSet.Contains($_.Path) })

$pluginKey = { param($e) "$($e.Path)|$($e.Length)" }
$pluginBefore = @(@($before.Plugin | ForEach-Object { & $pluginKey $_ }) | Sort-Object)
$pluginAfter = @(@($after.Plugin | ForEach-Object { & $pluginKey $_ }) | Sort-Object)
$pluginSame = (@($pluginBefore) -join "`n") -ceq (@($pluginAfter) -join "`n")

$checks = [ordered]@{
    'Files removed from the OneNoteMcp folders'                  = @($removedOwnFiles.Count, ($removedOwnFiles.Count -gt 0))
    'Folders removed from them'                                  = @($removedOwnFolders.Count, $true)
    'Removed files purge does not own (must be 0)'               = @($removedNotOwnName.Count, ($removedNotOwnName.Count -eq 0))
    'OneNoteMcp files left behind (must be 0)'                   = @($leftOwnName.Count, ($leftOwnName.Count -eq 0))
    'Opened copies purge skipped (kept)'                         = @($copiesAfter.Count, $true)
    'Foreign files left in the OneNoteMcp folders (kept)'        = @($leftForeign, $true)
    'Other top-level entries gone from the profile or AppData (must be 0)' = @($removedElsewhere.Count, ($removedElsewhere.Count -eq 0))
    "Plugin install files, before / after (must be unchanged)"   = @("$($pluginBefore.Count) / $($pluginAfter.Count)", $pluginSame)
}

$pass = $true
foreach ($check in $checks.GetEnumerator()) {
    $value, $ok = $check.Value
    $pass = $pass -and $ok
    Write-Output ('{0,-4} {1}: {2}' -f ($(if ($ok) { 'ok' } else { 'FAIL' })), $check.Key, $value)
}

Write-Output "Mark-of-the-Web (Zone.Identifier) on the plugin's OneNoteMcp.exe: $(Get-MarkOfTheWeb)"
Write-Output $(if ($pass) { 'PASS' } else { 'FAIL (the snapshots in -OutDir show which paths; keep them local)' })
exit $(if ($pass) { 0 } else { 1 })
