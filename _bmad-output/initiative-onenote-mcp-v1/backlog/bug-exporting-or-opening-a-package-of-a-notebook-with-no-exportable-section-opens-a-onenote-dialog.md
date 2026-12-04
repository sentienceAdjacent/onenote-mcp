---
id: 65
type: bug
title: "Exporting or opening a package of a notebook with no exportable section opens a OneNote dialog"
parent: none
covers: [R8]
after: []
assignee: ""
refined: false
hitl: true
risk: low
severity: P1
estimate: ""
---

# Exporting or opening a package of a notebook with no exportable section opens a OneNote dialog

## Description

`publish` or `open_package` on a notebook that has no section it can export makes OneNote show a modal dialog. The dialog says the notebook only holds sections with sensitivity labels and cannot be saved as a `.onepkg`. While it is open, writes fail with `0x80042030`, so the user must close it by hand. The server should see this case first and refuse before it calls COM.

## Reproduction

1. In an empty throwaway MCP Test notebook (no section, or only sections that can't be exported), call `publish` as a package, or `open_package`, on the notebook.
2. Actual: OneNote shows the modal dialog, and the next write fails with `0x80042030`.
3. Expected: a plain refusal that says the notebook has nothing to export. No dialog.

Seen in the v0.12.0-rc.1 integration run (2026-12-04).

## Cause Hypothesis

The notebook is sent to OneNote without checking that it holds an exportable section. This is a guess until the code is read.

## Acceptance Criteria

Expected: the call is refused before any COM export call, and no dialog opens.

Verify:
- A unit test shows a notebook with no exportable section is refused, and the export call is never made.
- A live check on an empty throwaway MCP Test notebook shows the refusal and no dialog (a person watches OneNote).

## References

- AD-21 Exports
- `0x80042030` in CLAUDE.md (modal dialog open)

## Notes

- Phill chose to fix this before v1.0.0 (Inbox, 2026-12-04).
