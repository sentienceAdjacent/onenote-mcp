---
tracker_id: 260
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/260
tracker_status: backlog
id: 15
type: story
title: "Move shared files to a folder both apps can see"
parent: epic-docs-site-and-desktop-install
covers: [D6]
after: [11]
hitl: false
risk: high
---

# Move shared files to a folder both apps can see

## Description

The Claude desktop app's sandbox sends new AppData files to a private copy, so a grant made in the desktop app would not reach Claude Code. Moves every shared file (settings, the default journal, approvals, pending writes, the dark-mode marker, logs, opened copies) to %USERPROFILE%\.onenote-mcp, as the architecture's AD-7, AD-9, AD-10 and AD-21 now say. On first start it copies the old settings.json across under the settings lock and raises the old file's schemaVersion in place, so older servers go read-only; it reads the old journal where it is as a second, read-only source; the guard recognises the new folder in every path form; uninstall --purge removes it; and it adds the warnings oldSettingsNotCopied and journalPathInAppData.

## Acceptance Criteria

Verify: Unit tests on temporary folders cover the first-start copy, the in-place schemaVersion raise, both journals in list_journal and restore, the guard's path forms and purge; an existing install's grants still work after the upgrade.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: Whether a packaged desktop process shares Local\ mutexes with Claude Code; #254's live check confirms it.
