---
title: 'The guard hook covers the journal folder'
type: 'feature'
ticket: '41'
created: '2026-12-01'
status: built
baseline_revision: '6875c864e7357add9ed7a920cee83d3d6091a38d'
route: 'full'
route_source: 'auto'
context: ['{project-root}/CLAUDE.md']
deferred: []
---

<intent-contract>

## Intent
**Problem:** The guard's folders are the settings ones only (`SettingsGuard.cs:138-152`), so a session can rewrite a journal entry with no refusal. `restore_from_journal` checks only that the ID inside matches the file name (`RestoreFromJournalUseCase.cs:190-196`), so an entry changed in place passes. `restore_from_recycle_bin` reads entries too (`RestoreFromRecycleBinUseCase.cs:59`).

**Approach:** The same hook command also guards the journal folders, after the settings and command checks, with a reason of its own. The journal folder comes from `SettingsStore.Read().Journal.Path`, read at every hook call.

## Boundaries & Constraints
**Always:**
- Folders: the default `%LOCALAPPDATA%\OneNoteMcp\journal`, even when moved (as the settings guard does with its default), and the folder the server's resolver gives (`journal.path`, else `JournalFiles.DefaultFolder`). `backups` is inside both.
- File tools (`Edit`, `Write`, `MultiEdit`, `NotebookEdit`): denied for any path in a journal folder, whatever the file name, so nothing can be written there and renamed.
- Shell (`Bash`, `PowerShell`): any command whose text names a journal folder, reads included, as for settings (Phill, Inbox, 2026-12-01, Q1 a: a read can't be told from a write reliably). Forms: the full path with either slash; `$LOCALAPPDATA`, `${LOCALAPPDATA}`, `$env:LOCALAPPDATA`, `%LOCALAPPDATA%` or any `AppData\Local`, then `OneNoteMcp\journal`; for a moved folder also `/d/…` and `/mnt/d/…`, which `NamesFolder` (`:160`) doesn't match. Never as the start of a longer name.
- The parent `%LOCALAPPDATA%\OneNoteMcp` named with nothing or only a wildcard after it is denied too, since `rm -r` of it takes the journal; so is any wildcard or brace in the name after it. `OneNoteMcp\logs` stays allowed (`SettingsGuardTests.cs:68`).
- `journal.path` that is a drive or share root, a system or profile folder, or a parent of one isn't guarded whole: that would refuse nearly every command. There, file tools are denied only for entry, temp and backup names (`JournalFiles.IsEntry`, `IsTemp`, `IsBackup`) in it or its `backups`, and the shell isn't checked. `RootLikeReason` (`UninstallCommand.cs:571`) is split for this; its "fewer than two folders" rule isn't used, so `D:\Journal` is guarded.
- `journal.path` changed mid-session counts from the next call. Absent, invalid or newer `settings.json`: the default folder only, the one the server then uses (`SettingsStore.cs:73-159`).
- One copy out is allowed (Phill, Inbox, 2026-12-01, Q2 b): a lone `cp` (Bash) or `Copy-Item`, `cp`, `copy`, `cpi` (PowerShell) of one file, named as a backup (`JournalFiles.IsBackup`) directly in a guarded folder's `backups`. Fail closed: the whole command is plain tokens, each bare or wholly quoted, from a list of harmless characters (no chaining, newline, pipe, redirect, subshell, substitution, variable, wildcard, brace, escape or `~`); no option but PowerShell's `-Path`, `-LiteralPath`, `-Destination` spelled out once; both paths full, on a drive, with no `.`, `..`, stream or device name. The target is on a local drive, links resolved (`FilePathGate.Canonical`), not an existing file (it could be a hard link to an entry), and not in a journal folder, a settings folder or `%LOCALAPPDATA%\OneNoteMcp`. A broad `journal.path` folder isn't a source.
- Review fixes (chosen by Phill, 2026-12-01): shell text is also matched rewritten (`CommandText`: joining calls, quotes, escaped spaces, profile and application-data variables, `.` and `..`); `OneNoteMcp\journal` is matched anywhere; trailing dots and `-C/d/…` count; a device prefix is stripped from `journal.path` and the tool's path; the folders are injected in tests.
- The settings decision runs first and doesn't depend on reading the journal setting: that read has its own catch, because `Program.cs:14-29` allows everything on any exception.
- Message: `JournalReason` says the folder holds the recovery copies restore uses, that only OneNoteMcp and the user change it, to use `list_journal` and `restore_from_journal`, what the one allowed copy looks like, and to give the user any other step. No grants, no path.

**Never:** a change to what the settings guard refuses, to `hooks.json` (the `guard-settings` verb is pinned by `PluginPackagingTests.cs:98`) or to the server; `Read`, `Grep`, `Glob` (not matched by the hook); `opened`, `pending-writes` or `logs`; resolving links, 8.3 names or variables set earlier in the command, except in the allowed copy (best effort); entry integrity checks.

</intent-contract>

## Tests
Unit (`JournalGuardTests`, beside `SettingsGuardTests`): default, moved and default-when-moved folders for each file tool; `backups`; each shell form; parent bare, with wildcard, and `logs`; paths beside it (`journal-old`, `journal2`, `OneNoteMcp-backup`); broad `journal.path` values; settings absent, invalid, newer and changed between two calls; a journal read that throws leaves the settings denial; settings inside the same command keep `Reason`; reads by shell refused; the allowed copy's forms, and each trick it must refuse (chaining, quotes, options and their order, aliases, sources, targets, links); every existing test unchanged. `Program.cs` wiring: one test on the exe's hook verb with `ONENOTE_MCP_SETTINGS_PATH` and `ONENOTE_MCP_JOURNAL_DIR` in a temp folder.

## Live check (with Phill)
Packed plugin, Claude Code, a throwaway file name only: a `Write` and a shell write in the journal folder refused, in `backups` too; a copy of a throwaway MCP Test section's backup out of `backups` allowed, and the same copy with `-f` refused; a file beside the folder written; `list_journal` and `restore_from_journal` on a throwaway MCP Test page still working. Restart the session first: hooks run the installed plugin's exe. No file of a real entry is opened.

**Live check result (2026-12-01, about 22:38 UTC; packed plugin with 37, 41 and 42 together; run headless by the main session, as Phill chose, `claude -p` with Claude Code's permission rules on; one run each):**
- Default journal folder: a `Write` of a throwaway file was refused by the hook with the journal message; an `echo` redirect into it and an `ls` of its `backups` were refused; nothing was created (checked). In a second run, a `Write` beside it (the current folder) was allowed and created.
- The packed exe's hook verb, ten inputs: five refused (`Write` in the folder and in `backups`, `rm -rf`, a `cp` into it, a `Join-Path` `Remove-Item`), five allowed (`journal-old`, `ls` of `logs`, `git log` on `src/OneNoteMcp.Core/Journal`, `dotnet test`, `cp -r ~/Notes ../..`), all as expected.
- `list_journal` and `restore_from_journal` worked on the combined build in the main session, on its own server, without the hook.
- Not tried live: a moved `journal.path`, and the copy of a backup out (and the same with `-f`).

## Spine
AD-6: the plugin bullet (folders and shell rule as answered) and Limits, whose "not the journal folder … backlog 41" sentences go; what stays open is named: other tools and clients, disguised commands, links, a broad `journal.path`. AD-8 only if it names the gap. README Limits (line 96) and the guide's rule not to edit the journal. Fable review before the text is final.
