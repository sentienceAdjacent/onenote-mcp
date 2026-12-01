---
id: 41
type: story
title: "The guard hook covers the journal folder"
parent: none
covers: [R4, R7]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# The guard hook covers the journal folder

## Description

The plugin's guard hook refuses a session's file writes and shell commands in the settings folders only. The journal is in another folder (`%LOCALAPPDATA%\OneNoteMcp\journal`, or `journal.path`), so a session can change an entry with no refusal, and a restore then uses what the entry says (backlog 36, read from the code, not tried). Phill decided (Inbox, 2026-12-01) to file a ticket for it.

Phill's step: a short live check in Claude Code with the packed plugin.

## Acceptance Criteria

- The guard refuses a session's writes in the journal folder, the `backups` folder included, at the default place and at `journal.path`.
- The tools that use the journal keep working, and the user's own documented steps aren't blocked.

Verify: unit tests on the hook show the default folder, a moved one, and paths beside it that stay allowed; a live check in Claude Code shows a write to a throwaway file there refused, and `list_journal` and `restore_from_journal` still working; AD-6 Limits in the spine and the README's account of the guard say what was built.

## Boundaries

- Best effort and Claude Code only, as the guard is now (AD-6 Limits).
- No change to what the settings-folder guard refuses.
- No live check on real journal entries.

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-may-restore-send-onenotes-own-cache-folder-copies-findings.md`: "A forged path", and Phill's decision 5 (2026-12-01)
- AD-6 Limits and AD-8 in the spine
- `src/OneNoteMcp.Server/Hooks/SettingsGuard.cs`; `plugin/hooks/hooks.json`

## Notes

- Filed 2026-12-01 from backlog 36.
- Who uses the folder (read): `list_journal` and `restore_from_journal` run in the server and need no shell; no step in the plugin's skill opens an entry file. The README tells the user to copy a section backup out of the folder, and the guide names a backup's file (`hierarchy-writes.md`, recipe 5). Not checked: whether sessions on this repo read entries by shell in live sittings, as scripts may.
- Open: reads. The guard's file tools are writes only, but a shell command that names a settings folder is refused whether it reads or writes; the same for the journal would block reading or copying an entry or a backup.
- Open: `journal.path` can change while a session runs, and what the hook does when `settings.json` can't be read.
- Open: the message, since the present one speaks of grants.
