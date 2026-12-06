---
title: 'Move shared files to a folder both apps can see'
type: 'feature'
ticket: '15'
created: '2026-12-05'
status: 'built'
baseline_revision: '4267a9f8d530acde050d17948be714958ca7d626'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Under the Claude desktop app's MSIX virtualisation a new file in %APPDATA% or %LOCALAPPDATA% lands in the package's private copy, so a grant (or journal entry, pending-write record, marker, log, opened copy) made from the desktop app never reaches Claude Code (spike #253, seen).

**Approach:** Every shared file moves to `%USERPROFILE%\.onenote-mcp\` (AD-10 Where the files live). On first start the old `%APPDATA%\OneNoteMcp\settings.json` is copied once under the settings mutex and its `schemaVersion` raised in place; the old default journal is read in place as a second, read-only source; the guard, purge, protected-by-path rule, opened-copies sweep and own-folder list learn the new folder and keep the old ones; two new warnings, `oldSettingsNotCopied` and `journalPathInAppData`.

## Boundaries & Constraints

**Always:** Spine AD-6 (guard bullets 188-190), AD-7 open_package, AD-8, AD-9 (warnings), AD-10 Where the files live, AD-13, AD-18, AD-19 Uninstall, AD-21 path rule are binding. The tests' override variables keep working unchanged. Tests use temporary folders only; no test reads or writes the real profile, %APPDATA% or %LOCALAPPDATA% folders (inject paths; legacy locations resolve to null whenever `ONENOTE_MCP_SETTINGS_PATH` is set). Warnings and logs name no page content.
**Never:** approvals.json or anything of the in-chat form (story #254). No copy of the old journal, logs, records or copies. No rewrite of any entry in the old journal. No new error code. No new environment variable. No change to Claude Code's settings or CLAUDE.md. No real user paths or names in files.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior |
|---|---|---|
| Copy | new settings absent, old valid v1 | old bytes copied as-is; old file's `schemaVersion` set in place to the moved marker value; grants work |
| Race | two processes start together | mutex + re-check: one copy, one raise |
| New exists | new settings.json present | nothing copied or changed |
| Old invalid/newer | old file invalid, or newer | not copied, not changed; reads warn `oldSettingsNotCopied` with reason until a new file exists |
| No old | neither file | defaults, no warning |
| Overridden | `ONENOTE_MCP_SETTINGS_PATH` set | no copy, no legacy journal source |
| Old journal | `%LOCALAPPDATA%\OneNoteMcp\journal` exists, journal.path elsewhere | list_journal, restore_from_journal, restore_from_recycle_bin lookup and the pruner see it; writes go to new journal only |
| Same folder | journal.path names the old default | it is the one journal, no second source; `journalPathInAppData` |
| AppData journal | journal.path under %APPDATA%/%LOCALAPPDATA% | reads warn `journalPathInAppData`; writes go on |
| Guard forms | `%USERPROFILE%`, `~`, `$HOME`, `$env:USERPROFILE`, `%HOMEDRIVE%%HOMEPATH%`, relative `.onenote-mcp` with cwd in the profile | denied; `.onenote-mcp-other` allowed |
| Backup copy | lone cp of one backup out of new default journal's backups | allowed (journal rule wins over settings rule); target in any of the three own folders denied |
| Purge | files in new, old Roaming and old Local folders | all server files removed from all three; marked old opened copies by the same rule |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Settings/SettingsStore.cs` -- ResolvePath (:69) default -> new folder; Read/ReadFile; Validate's schemaVersion check. Gains optional legacy locations + AppData roots (ctor params), computes warnings and old journal source per Read.
- `src/OneNoteMcp.Core/Settings/SettingsWriter.cs` -- RunLocked (mutex `Local\OneNoteMcp.Settings`), Write (temp + Replace/Move): reuse for the copy.
- `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs` -- add `LocationWarnings` (ToolWarning list), legacy locations and `OldJournalPath` (set only when that folder exists and differs from Journal.Path).
- `src/OneNoteMcp.Core/Journal/JournalFiles.cs` DefaultFolder; `Writes/OpenedCopies.cs` DefaultFolder + OpenedCopySweep; `Writes/PendingWrites.cs` DefaultFolder; `OneNoteMcp.Com/DarkMode/DarkModeMarker.cs` DarkModeMarkerFile.DefaultFolder; `OneNoteMcp.Server/Logging/FileLog.cs` ResolveDirectory -- last fallback -> new folder; overrides unchanged.
- `src/OneNoteMcp.Core/Journal/JournalListing.cs` (single folder ctor), `UseCases/ListJournalUseCase.cs`:53, `UseCases/RestoreFromJournalUseCase.cs` ReadEntry :298 (entryFolder drives attachment copies, keep), `Journal/SoftDeleteEntries.cs` + `UseCases/RestoreFromRecycleBinUseCase.cs`:59, `Journal/JournalPruner.cs` -- read/prune the second source.
- `src/OneNoteMcp.Core/Access/Protection.cs` RootsOf :86 -- add old journal's backups and old opened folder. `Access/ReadAccess.cs` Protection() :81 -- append snapshot.LocationWarnings in every branch. `UseCases/ListGrantsUseCase.cs`:99 -- add them too.
- `src/OneNoteMcp.Core/Writes/NotebookFolders.cs` OwnFolders :50 -- add new default folder.
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- two constants.
- `src/OneNoteMcp.Server/Program.cs` -- run the copy after host.Build before first Read, and at the start of `grant`.
- `src/OneNoteMcp.Server/Hooks/{SettingsGuard,JournalGuard,CommandText,GuardFolders}.cs` -- CommandText.Plain already maps `~`/`$HOME`/`%USERPROFILE%`/`%HOMEDRIVE%%HOMEPATH%` to GuardFolders.UserProfile; SettingsGuard.NamesSettings doesn't use Plain yet; SettingsFolders reads real AppData (switch to GuardFolders).
- `src/OneNoteMcp.Server/Cli/UninstallCommand.cs` -- UninstallPaths/Resolve :26, Plan :396, OwnFolderName parent rule :499; tests' fake folders in `tests/OneNoteMcp.Tests/UninstallCommandTests.cs`.
- Docs: `README.md` (lines naming the old folders; Uninstall; add "restart open sessions after upgrading"), `plugin/skills/guide/SKILL.md`:79, `plugin/skills/guide/references/exports-and-packages.md`:39, `src/OneNoteMcp.Server/Tools/OpenPackageTool.cs`:32, `scripts/clean-install-check.ps1` (roots), `tests/OneNoteMcp.Integration/ClaudeTasks/run-claude-tasks.ps1`:65 (path only; not run).
- Tests that pin old defaults: SettingsStoreTests :123-131, :680; OpenedCopiesTests :35; PendingWritesTests :126; JournalTests :81; TestEnvironmentTests; UninstallCommandTests :751.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/Settings/SharedFolders.cs` (new) -- `FolderName=".onenote-mcp"`, `Default()` = profile + name, legacy record `LegacyLocations(SettingsPath, JournalFolder, OpenedFolder, LocalFolder, RoamingFolder)` from real AppData roots, null when `ONENOTE_MCP_SETTINGS_PATH` is set -- one resolver for every caller.
- [x] defaults in JournalFiles, OpenedCopies, PendingWrites, DarkModeMarkerFile, FileLog, SettingsStore.ResolvePath -- new folder as last fallback -- AD-10.
- [x] `src/OneNoteMcp.Core/Settings/SettingsMove.cs` (new) -- `Run(newPath, legacy, runLocked)`: if new exists return; under mutex re-check; read old via SettingsStore; Ok -> copy bytes (temp in new folder, then Move), then rewrite old in place (FileMode.Open, SetLength(0)) with `schemaVersion` = moved marker (1000); Invalid/Newer/Absent -> nothing. Raise failure logged, copy stays. Returns outcome for the startup log.
- [x] SettingsStore/SettingsSnapshot -- per Read: `oldSettingsNotCopied` (status Absent, legacy set, old Invalid or NewerSchema; reason names the field, or "already moved" for the marker value); `journalPathInAppData` (Journal.Path under an AppData root, whole-segment compare); `OldJournalPath` -- AD-10.
- [x] journal readers + pruner -- enumerate both folders, merge newest-first; Find in main then old; prune each folder with the same settings -- AD-8.
- [x] Protection.RootsOf, ReadAccess, ListGrants, NotebookFolders, OpenedCopySweep -- old roots kept, new added, warnings attached -- AD-21, AD-7.
- [x] `src/OneNoteMcp.Server/Program.cs` -- call SettingsMove at server start and before the grant CLI; log outcome (no paths beyond folder kinds).
- [x] guard files -- new folder in SettingsFolders (via GuardFolders), NamesSettings checks CommandText.Plain readings; `.onenote-mcp[\\/]settings.json` and `.onenote-mcp[\\/]journal` wherever; settings.json in a `.onenote-mcp` folder; bare-tail on both journal parents; relative `.onenote-mcp` when hook `cwd` (else process cwd) is in the profile or the command names the bare profile; leading `~` in file-tool paths; backup copy-out checked before the settings rule; IsProtectedTarget covers the three own folders -- AD-6.
- [x] `src/OneNoteMcp.Server/Cli/UninstallCommand.cs` -- UninstallPaths gains the shared default folder and the legacy Roaming/Local folders (Resolve from real folders, injectable); Plan purges each location by the same rules (old settings under the settings lock, old journal, logs, records, marked copies, old marker through the locked marker step); parent rule also for `.onenote-mcp` -- AD-19.
- [x] docs and scripts listed in the Code Map.
- [x] tests (temp folders only) -- copy/raise/race/skip cases, warnings, both journals in list_journal and restore, pruning of old, protection roots, guard path forms (+ `.onenote-mcp-other` allowed, backup copy-out, cwd cases), purge of all three locations, updated default-path tests.

**Acceptance Criteria:**
- Given an existing install's valid old settings.json with grants, when the new server starts, then a write to a granted notebook passes the access check with no new dialog and an older server reading the old file runs read-only.
- Given the build and the unit tests, when run, then both pass with no warnings.

## Implementation Notes

- Run only the unit tests; never run tests/OneNoteMcp.Integration. Leave changes uncommitted; no git stash. Don't stop or rebuild a running OneNoteMcp.exe outside this worktree.
- The first implementer was cut off by the 10-minute tool limit after Core, the guard and Program; the rest (purge, docs, tests) was finished in the main session.
- Purge: `UninstallPaths.OtherFolders` (`PurgeFolders`: shared default, old Roaming, old Local) is always filled by `Resolve`, even with the settings override, as AD-19 says; `Resolve` takes an optional special-folder resolver and the one existing test that runs a purge on `Resolve`d paths now passes made-up folders. Each location is purged by the same rules; all settings files are re-listed under one settings lock.
- The marker step now takes the marker's path (`Func<string, DarkModeRecovery>`; `DarkModeSwitch.ForThisUser(folder)`), so the old folder's marker is recovered and removed under the write lock like the new one.
- The guard reads the journal setting only for a command shaped like the one backup copy (`BackupCopy.TryParse`), so the settings checks still never depend on it (existing test). The settings check now also reads a Git Bash drive (`/c/...`), so one existing JournalGuard test now expects the settings reason for `/c/Data/Set/x.one`.
- Deferred: `scripts/clean-install-check.ps1` still snapshots only the old AppData folders; extending it to `%USERPROFILE%\.onenote-mcp` is left for the next clean-machine check.
- Tests: SharedFolderMoveTests (copy, raise, race, skip cases, warnings, both journals, pruning, roots), SharedFolderGuardTests (path forms, relative cwd cases, backup copy), UninstallCommandTests (three locations, old marker, Resolve), RestoreFromJournalToolTests (entry in the old journal, old folder unchanged), OpenedCopiesTests (old folder swept). Unit tests: 5830 passed, 4 skipped, 0 failed.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, run as two reviewers split by area to fit the tool time limit): 2 medium, 4 low, 1 false, 1 rejected by rule, 1 matches the spine.

| # | Finding | Verdict | Route | Evidence / action |
|---|---|---|---|---|
| 1 | Pruner prunes the old journal with default limits while the old settings.json couldn't be copied | medium | patch | Real: status Absent skips the invalid-settings guard. Old journal now left alone while `oldSettingsNotCopied` holds; test added. |
| 2 | `Raise` fails on an old file with a repeated key, so an older server keeps writing | low | patch | Real: the check parses with duplicates allowed, the raise didn't. Raise now copies members through a duplicate-tolerant JsonDocument; test added. |
| 3 | An old journal that can't be searched fails `restore_from_journal` | low | patch | Real; inconsistent with the listing's best effort. Old-folder search errors now read as not found. |
| 4 | Remembered protection roots get the legacy roots twice | low | patch | Real but harmless; one Distinct. |
| 5 | Legacy opened folder kept when only the opened-copies override is set | low | reject | Every unit test sets the settings override (TestEnvironment), so Legacy is null; matches the plan's decision. |
| 6 | A failed start-up copy followed by any grant write creates the new file and hides the old grants for good | medium | patch | Real (CLI and dialog). SettingsWriter now runs the copy inside its lock when no new file exists, and refuses the write if the copy fails; test added. |
| 7 | Purge before the first copy misses a custom journal named only in the old settings.json | medium | patch | Real. Purge now also reads the old file's journal.path while the new file is absent; test added. |
| 8 | Shell reads of logs and opened copies are now denied | false | reject | Spine AD-6 bullet 188 guards "anything else in its folder", and the folder now holds logs and copies; README line 97 says any command naming the folder is denied. |
| 9 | Plan ticks "docs and scripts" though clean-install-check.ps1 is deferred | low | reject | Fix would edit this build's plan; the script is recorded in deferred-work.md instead. |
| 10 | Old opened folder swept twice when the override names it | false | reject | `OpenedCopySweep.SweepAsync` takes Distinct folders (OrdinalIgnoreCase). |

## Design Notes

Decision: the moved marker `schemaVersion` is 1000, a value no real schema will take, so a reason can say "already moved" (spine: "newer than any released server knows").
Decision: the copy also runs before the grant CLI, else a CLI grant made before the first server start would create the new file and the old grants would never be copied.
Decision: the schemaVersion raise happens only right after a copy (spine); a crash between copy and raise leaves the old file at v1 (accepted, logged).
Decision: legacy locations (copy, old journal source, old opened folder) are null whenever `ONENOTE_MCP_SETTINGS_PATH` is set, and the old journal source also needs `ONENOTE_MCP_JOURNAL_DIR` unset, so tests never reach real folders and no new variable is added. Purge's own default/legacy folders come from UninstallPaths (tests build it with temp folders).
Decision: "reads carry" = every read whose access check carries protection warnings, plus list_journal and list_grants (settingsInvalid's routes).
Decision: restore_from_recycle_bin's soft-delete lookup also reads the old journal (read-only, consistent with "second source").
Decision: relative `.onenote-mcp` counts only when the hook's cwd is in the profile or the command names the bare profile, so a repo that merely mentions the name isn't blocked.
Decision: plan above 1600 tokens kept whole: the move is one atomic change (Phill approved the scope).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
- `git grep -n -E "LocalApplicationData|SpecialFolder.ApplicationData" -- src` -- expected: only legacy-location, AttachmentCopies cache, system-folder and AppData-root uses
