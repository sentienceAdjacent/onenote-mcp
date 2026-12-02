---
id: 54
type: bug
title: "Small edits rewrite a whole box and lose formatting"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# Small edits rewrite a whole box and lose formatting

## Description

Headless Claude (default model, packed plugin 0.11.0-rc.1), asked to "make the line in the Citation style bold", sent the box rebuilt from its own reading: `quickStyleIndex` values renumbered and per-line style attributes (fonts, sizes, colours) dropped. 27 lines changed, the write gave 9 `readBackDiffers` warnings, and the run then hit its $1 budget. Asked to delete one line, it also changed 2 others (2026-12-01, measured, spike 46's Claude tasks on `MCP Test Throwaway Content`, one run each). The server accepts a write that silently drops attributes from OEs it was told to keep (same `objectID`).

## Acceptance Criteria

Expected: an everyday small edit changes only the line asked for. The plan picks from the fix candidates: the guide tells the model to edit only the target OE and copy every other OE byte for byte from the read; and/or the server warns, or refuses, when a kept OE (same `objectID`) loses attributes or its style.

Verify: unit tests on captured XML for any server check: a kept OE with a dropped attribute, a changed `quickStyleIndex` or a dropped `style` gives the plan's warning or refusal; an OE changed only in its text doesn't. Live: rerun spike 46's Claude tasks "make bold" (t07) and "delete a paragraph" (t14) on a fresh copy of the hand-made text page; each changes only its target line.

## Boundaries

- An intended formatting change on the target OE still goes through.
- Backlog 44's renumbering of new styles is its own bug.

## References

- parent — none (standalone backlog leaf)
- `plugin/skills/guide/references/page-writes.md`: Page XML for a write ("Copy the OEs you don't change exactly as you read them") and recipe 1 (Change text on a page)
- `plugin/skills/guide/SKILL.md`, Writing
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `Validate` (where a kept-OE check would sit) and `CompareReadBack`
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.Validate` and `ReadBackWarnings`
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description)
- AD-7 `PageWrite` and AD-17 in the spine; backlog 44

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the rewritten box, the warning count, the budget stop and the extra changed lines, from the Claude-task summary. Inferred: the model rebuilt the box from its own reading rather than copying it.
- Cost: each everyday task cost $0.57–1.04 on the default model ($13.50 for 15), mostly reading the skill and the page.
