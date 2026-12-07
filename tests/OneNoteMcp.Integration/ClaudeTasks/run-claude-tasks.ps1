#Requires -Version 7
<#
.SYNOPSIS
  Backlog 46, Claude part: runs everyday OneNote edits headless through the packed plugin and records what happened.

.DESCRIPTION
  For each model and each task in tasks.json: a read-only snapshot of every Run page (the content-snapshot scenario),
  one "claude -p" run of the task through the plugin zip, a second snapshot, and one summary row: the tool calls, the
  isError results with their codes, the warning codes, and the pages and element hashes that changed. No page text goes
  into the summary. Everything is written under %LOCALAPPDATA%\OneNoteMcp-Test\probes\, outside the repo. Judging
  whether the right change landed stays with the person reading the summary (plan, Claude part).

  Before the tasks, one preflight run per model checks the init event: it must list exactly one onenote MCP server,
  plugin:onenote-com-mcp:desktop, connected, and no onenote-com-mcp or older onenote plugin loaded from the installed
  plugins folder. The runner stops if a preflight or a task shows no onenote server from the zip, or more than one onenote
  server (the old plugin's plugin:onenote:desktop counts as one).

  It never runs the grant command and never edits a settings file: -SettingsPath must name a scratch settings.json that
  already holds the write grant for the throwaway notebook (Phill runs OneNoteMcp.exe grant --write himself with
  ONENOTE_MCP_SETTINGS_PATH set to it). The installed plugin, under its new and its old name, is turned off per run with
  --settings (a file this script writes in its run folder), and other MCP servers (such as onenote-dev) stay loaded but their tools are
  denied (--allowedTools names only the plugin's tools). Measured 2026-12-01: --strict-mcp-config also drops the
  plugin's own server, so it is off unless -StrictMcp is given.

  Each model starts from untouched pages. Before a model's tasks the runner takes a snapshot and stops if two Run pages
  share a title or any page is a restored copy from the content-survival matrix (so run the matrix on its own copy of
  Originals, or replace Run before this script). Before every model after the first it pauses and asks Phill to replace
  Run with a fresh OneNote copy of Originals (delete Run, copy Originals into the same notebook, rename the copy Run),
  because the earlier model's tasks changed those pages.

  Needs OneNote running with the throwaway notebook open, and Phill present (it writes to that notebook).

.EXAMPLE
  pwsh -File tests/OneNoteMcp.Integration/ClaudeTasks/run-claude-tasks.ps1 -Zip dist/onenote-com-mcp-0.13.0-rc.1-win-x64.zip -SettingsPath C:\scratch\cs46\settings.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$SettingsPath,
    [string]$TasksFile = (Join-Path $PSScriptRoot 'tasks.json'),
    [string[]]$Models,
    [string[]]$Only,
    [string[]]$DisablePlugin = @('onenote-com-mcp@sentienceadjacent', 'onenote@sentienceadjacent'),
    [switch]$StrictMcp,
    [switch]$SkipBuild,
    [decimal]$MaxBudgetUsd = 1
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$integration = Join-Path $repo 'tests\OneNoteMcp.Integration'
$probes = Join-Path $env:LOCALAPPDATA 'OneNoteMcp-Test\probes'
$snapshots = Join-Path $probes 'content-snapshots'
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss')
$runDir = Join-Path $probes "claude-tasks-$stamp"
$summary = Join-Path $probes "claude-tasks-$stamp.jsonl"
$cwd = Join-Path $runDir 'cwd'

# --- Checks before anything runs ------------------------------------------------------------------------------------

$Zip = (Resolve-Path $Zip).Path
if (-not $Zip.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase)) { throw '-Zip must be the plugin zip from scripts/pack-plugin.ps1.' }
$SettingsPath = (Resolve-Path $SettingsPath).Path
$liveSettings = Join-Path $env:USERPROFILE '.onenote-mcp\settings.json' # SettingsStore's default (AD-10: %USERPROFILE%\.onenote-mcp)
if ([string]::Equals([IO.Path]::GetFullPath($SettingsPath), [IO.Path]::GetFullPath($liveSettings), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Refusing: -SettingsPath is the real settings file. Use a scratch settings.json (plan, Claude part).'
}

$config = Get-Content -Raw $TasksFile | ConvertFrom-Json
if (-not $Models) { $Models = @($config.models) }
$tasks = @($config.tasks | Where-Object { -not $Only -or $Only -contains $_.id })
if ($tasks.Count -eq 0) { throw 'No task to run.' }

New-Item -ItemType Directory -Force $cwd | Out-Null
$settingsOverride = Join-Path $runDir 'claude-settings.json'
$disabled = @{}
foreach ($id in $DisablePlugin) { $disabled[$id] = $false }
@{ enabledPlugins = $disabled } | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $settingsOverride
$emptyMcp = Join-Path $runDir 'empty-mcp.json'
'{ "mcpServers": {} }' | Set-Content -Encoding utf8 $emptyMcp

if (-not $SkipBuild) {
    dotnet build $integration -nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }
}

# --- Helpers --------------------------------------------------------------------------------------------------------

function Use-Env([hashtable]$vars, [scriptblock]$body) {
    $saved = @{}
    foreach ($k in $vars.Keys) {
        $saved[$k] = [Environment]::GetEnvironmentVariable($k)
        [Environment]::SetEnvironmentVariable($k, $vars[$k])
    }
    try { & $body } finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
}

# The content-snapshot scenario (read-only): every Run page's hashes and content kinds, under the label.
function Invoke-Snapshot([string]$label) {
    $log = Join-Path $runDir "$label.snapshot.log"
    Use-Env @{
        ONENOTE_MCP_INTEGRATION = '1'
        ONENOTE_MCP_SCENARIO = 'content-snapshot'
        ONENOTE_MCP_CONTENT_NOTEBOOK = $config.notebook
        ONENOTE_MCP_SNAPSHOT_LABEL = $label
    } {
        dotnet test $integration --no-build --filter 'FullyQualifiedName~ContentSurvivalProbes.ContentSnapshot' *> $log
    }
    if ($LASTEXITCODE -ne 0) { throw "Snapshot $label failed (exit $LASTEXITCODE); see $log." }
    $file = Join-Path $snapshots "$label.json"
    if (-not (Test-Path $file)) { throw "Snapshot $label wrote no file; see $log." }
    return Get-Content -Raw $file | ConvertFrom-Json -AsHashtable
}

# One headless run; its stream goes to $out. Returns the exit code.
function Invoke-Claude([string]$prompt, [string]$model, [string]$out) {
    $arguments = @(
        '-p', $prompt,
        '--plugin-dir', $Zip,
        '--output-format', 'stream-json', '--verbose',
        '--no-session-persistence',
        '--allowedTools', 'mcp__plugin_onenote-com-mcp_desktop__*',
        '--disallowedTools', 'Bash PowerShell Edit Write mcp__onenote-dev',
        '--max-budget-usd', "$MaxBudgetUsd",
        '--settings', $settingsOverride
    )
    if ($model -ne 'default') { $arguments += @('--model', $model) }
    if ($StrictMcp) { $arguments += @('--strict-mcp-config', '--mcp-config', $emptyMcp) }
    Push-Location $cwd
    try {
        Use-Env @{ ONENOTE_MCP_SETTINGS_PATH = $SettingsPath } {
            & claude @arguments 2>&1 | Out-File -Encoding utf8 $out
        }
        return $LASTEXITCODE
    }
    finally { Pop-Location }
}

function Get-Prop($object, [string]$name) {
    if ($null -eq $object) { return $null }
    if ($object -is [System.Collections.IDictionary]) { return $object[$name] }
    $p = $object.PSObject.Properties[$name]
    if ($p) { return $p.Value }
    return $null
}

# A property that holds a JSON array, always as an array (PowerShell unrolls a one-item array to the item).
function Get-Items($object, [string]$name) {
    $value = Get-Prop $object $name
    if ($null -eq $value) { return , @() }
    return , @($value)
}

# Reads a stream-json file: the init check, the tool calls, isError results with their codes, warning codes, the result.
function Read-Stream([string]$file) {
    $events = @(foreach ($line in Get-Content $file) {
        if ($line.TrimStart().StartsWith('{')) { try { $line | ConvertFrom-Json -Depth 64 } catch { } }
    })
    $init = $events | Where-Object { (Get-Prop $_ 'type') -eq 'system' -and (Get-Prop $_ 'subtype') -eq 'init' } | Select-Object -First 1
    $servers = Get-Items $init 'mcp_servers'
    $onenote = @($servers | Where-Object { (Get-Prop $_ 'name') -match '^plugin:onenote(-com-mcp)?:' })
    $allPlugins = Get-Items $init 'plugins'
    $plugins = @($allPlugins | Where-Object { (Get-Prop $_ 'name') -in @('onenote-com-mcp', 'onenote') })
    $installed = @($plugins | Where-Object { "$(Get-Prop $_ 'path')" -match '[\\/]\.claude[\\/]plugins[\\/]' })
    $initOk = ($null -ne $init) -and ($onenote.Count -eq 1) -and ((Get-Prop $onenote[0] 'name') -ceq 'plugin:onenote-com-mcp:desktop') -and ((Get-Prop $onenote[0] 'status') -eq 'connected') -and ($plugins.Count -le 1) -and ($installed.Count -eq 0)

    $calls = [System.Collections.Generic.List[string]]::new()
    $byId = @{}
    $errors = [System.Collections.Generic.List[object]]::new()
    $warnings = [System.Collections.Generic.List[string]]::new()
    foreach ($e in $events) {
        foreach ($block in (Get-Items (Get-Prop $e 'message') 'content')) {
            $kind = Get-Prop $block 'type'
            if ($kind -eq 'tool_use') {
                $name = "$(Get-Prop $block 'name')"
                $calls.Add($name)
                $byId["$(Get-Prop $block 'id')"] = $name
            }
            elseif ($kind -eq 'tool_result') {
                $raw = Get-Prop $block 'content'
                $parts = Get-Items $block 'content'
                $text = if ($raw -is [string]) { $raw } else { ($parts | ForEach-Object { Get-Prop $_ 'text' }) -join '' }
                $body = $null
                try { $body = $text | ConvertFrom-Json -Depth 64 } catch { }
                foreach ($w in (Get-Items $body 'warnings')) { $warnings.Add("$(Get-Prop $w 'code')") }
                if (Get-Prop $block 'is_error') {
                    $errors.Add([ordered]@{ tool = $byId["$(Get-Prop $block 'tool_use_id')"]; code = Get-Prop (Get-Prop $body 'error') 'code' })
                }
            }
        }
    }
    $result = $events | Where-Object { (Get-Prop $_ 'type') -eq 'result' } | Select-Object -Last 1
    return [ordered]@{
        initOk = $initOk
        onenoteServers = @($onenote | ForEach-Object { "$(Get-Prop $_ 'name'):$(Get-Prop $_ 'status')" })
        onenotePlugins = $plugins.Count
        installedPluginLoaded = $installed.Count -gt 0
        toolCalls = @($calls)
        errors = @($errors)
        warnings = @($warnings)
        result = [ordered]@{
            subtype = Get-Prop $result 'subtype'
            isError = Get-Prop $result 'is_error'
            turns = Get-Prop $result 'num_turns'
            costUsd = Get-Prop $result 'total_cost_usd'
        }
    }
}

# Which pages and element hashes changed between two snapshots (hashtables from ConvertFrom-Json -AsHashtable).
function Compare-Snapshot($before, $after) {
    $pages = [System.Collections.Generic.List[object]]::new()
    $b = @{}
    foreach ($p in $before.pages) { $b[$p.id] = $p }
    $a = @{}
    foreach ($p in $after.pages) { $a[$p.id] = $p }
    foreach ($id in (@($b.Keys) + @($a.Keys) | Select-Object -Unique)) {
        $x = $b[$id]
        $y = $a[$id]
        if ($null -eq $x) { $pages.Add([ordered]@{ id = $id; page = $y.name; appeared = $true }); continue }
        if ($null -eq $y) { $pages.Add([ordered]@{ id = $id; page = $x.name; disappeared = $true }); continue }
        if ($x.pageHash -eq $y.pageHash) { continue }
        $hx = $x.elementHashes
        $hy = $y.elementHashes
        $pages.Add([ordered]@{
            id = $id
            page = $y.name
            changed = @($hx.Keys | Where-Object { $hy.ContainsKey($_) -and $hy[$_] -ne $hx[$_] } | Sort-Object)
            added = @($hy.Keys | Where-Object { -not $hx.ContainsKey($_) } | Sort-Object)
            removed = @($hx.Keys | Where-Object { -not $hy.ContainsKey($_) } | Sort-Object)
        })
    }
    return , @($pages)
}

function Write-Row($row) {
    $json = $row | ConvertTo-Json -Compress -Depth 10
    $json | Add-Content -Encoding utf8 $summary
    Write-Host $json
}

# --- Run ------------------------------------------------------------------------------------------------------------

Write-Host "Summary: $summary"
$firstModel = $true
foreach ($model in $Models) {
    if (-not $firstModel) {
        Write-Host ''
        Write-Host "Before the $model tasks: in OneNote, replace Run with a fresh copy of Originals (delete Run; right-click Originals > Move or Copy > Copy into this notebook; rename the copy Run)."
        Read-Host 'Press Enter when Run is a fresh copy' | Out-Null
    }
    $firstModel = $false

    # The pages must be untouched: no restored copies, no two pages with one title.
    $start = Invoke-Snapshot "$stamp-$model-start"
    $restoredCopies = @($start.pages | Where-Object { $_.restoredCopy })
    $dupTitles = @($start.pages | Group-Object { $_.name } | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
    if ($restoredCopies.Count -gt 0 -or $dupTitles.Count -gt 0) {
        throw "Stopped before the $model tasks: Run holds $($restoredCopies.Count) restored cop(ies) from the matrix and $($dupTitles.Count) title(s) used by more than one page. Replace Run with a fresh OneNote copy of Originals, then run again."
    }

    $pre = Join-Path $runDir "$model-preflight.jsonl"
    $exit = Invoke-Claude 'Reply with the single word ready. Do not call any tool.' $model $pre
    $check = Read-Stream $pre
    Write-Row ([ordered]@{ ts = (Get-Date).ToUniversalTime().ToString('o'); model = $model; task = 'preflight'; exit = $exit; initOk = $check.initOk; onenoteServers = $check.onenoteServers; installedPluginLoaded = $check.installedPluginLoaded; stream = (Split-Path -Leaf $pre) })
    if (-not $check.initOk) { throw "Stopped: the $model preflight's init event doesn't show exactly one onenote server from the zip ($($check.onenoteServers -join ', ')). See $pre." }

    foreach ($task in $tasks) {
        $pageTitle = $config.pages.($task.page)
        $prompt = $config.prompt.Replace('{notebook}', $config.notebook).Replace('{section}', $config.section).Replace('{page}', $pageTitle).Replace('{task}', $task.task)
        $label = "$stamp-$model-$($task.id)"
        $before = Invoke-Snapshot "$label-before"
        $stream = Join-Path $runDir "$model-$($task.id).jsonl"
        $exit = Invoke-Claude $prompt $model $stream
        $after = Invoke-Snapshot "$label-after"
        $read = Read-Stream $stream
        Write-Row ([ordered]@{
            ts = (Get-Date).ToUniversalTime().ToString('o')
            model = $model
            task = $task.id
            page = $task.page
            exit = $exit
            initOk = $read.initOk
            onenoteServers = $read.onenoteServers
            toolCalls = $read.toolCalls
            toolCallCount = $read.toolCalls.Count
            isErrorResults = $read.errors.Count
            errors = $read.errors
            warnings = $read.warnings
            result = $read.result
            pagesChanged = Compare-Snapshot $before $after
            stream = (Split-Path -Leaf $stream)
            verdict = $null
        })
        if (-not $read.initOk) { throw "Stopped at $($task.id): the init event doesn't show exactly one onenote server from the zip. See $stream." }
    }
}
Write-Host "Done. Summary: $summary"
