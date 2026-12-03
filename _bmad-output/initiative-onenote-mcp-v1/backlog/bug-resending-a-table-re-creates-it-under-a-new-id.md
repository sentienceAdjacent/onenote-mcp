---
id: 52
type: bug
title: "Resending a table re-creates it under a new ID"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# Resending a table re-creates it under a new ID

## Description

Every `update_page_content` that sends an Outline whose OE holds a `one:Table`, even unchanged, makes OneNote delete that OE and re-create it under a new `objectID`; the write warns `readBackDiffers` ("OneNote deleted it and re-created it under a new objectID") (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code, one run). Content is kept, but the ID the model held is gone. Stripping `lastModifiedTime` from `Table`, `Row` and `Cell`, removing `lastModifiedByInitials`, or locking column widths didn't stop it (one try each).

## Acceptance Criteria

Expected (the plan decides which): the tool's description and the guide say that a table's OE comes back under a new ID after any write to its Outline, and/or the result returns the new IDs so the model can go on without a re-read; either way, the warning doesn't read as if the write failed.

Verify: unit tests on captured XML of a table page cover the chosen result shape or warning text. Live: on the hand-made tables page in `MCP Test Throwaway Content`, resend a table's box unchanged and change one cell; the result gives what the plan chose, and a follow-up edit with it succeeds.

## Boundaries

- No attempt to stop OneNote re-creating the OE; the three tries above didn't.
- Other read-back checks unchanged.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `CompareReadBack` (the `ObjectIdChanged` diff)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.ReadBackWarnings` (the message) and `AfterCallAsync` (`meta.basis` from the re-read)
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description's `readBackDiffers` line)
- `plugin/skills/guide/SKILL.md`, Page XML (Tables); `plugin/skills/guide/references/page-writes.md`, Page XML for a write
- AD-7 `PageWrite` read-back and AD-17 (element hashes) in the spine

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the re-create on every write holding a table, and the three tries that didn't stop it.
- 2026-12-03: on a 2x2 table resent unchanged, only the OE holding the table changed ID; the table, rows, cells and their OEs kept theirs. Live check (2026-12-03, dev server on 52's branch, Run › Tables, first table box): resent unchanged, ok with one `readBackDiffers` saying the table's OE came back under a new ID as expected, and the no-re-read advice; then one cell changed ("(52 check)" added) using that new ID and the write's `meta.basis`, with no re-read: ok, the text landed, and the OE got another new ID with the same expected text.
