---
tracker_id: 295
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/295
tracker_status: backlog
id: 4
type: story
title: "Edit single lines and table rows by ID"
parent: epic-efficient-page-edits
covers: [P4]
after: [3]
hitl: true
risk: high
---

# Edit single lines and table rows by ID

## Description

Adds update_page_elements(pageId, edits[], basis?): replace, insertBefore, insertAfter, append and remove of OEs and table rows, applied in order to step 3's read under the lock; the touched Outlines are rebuilt from that read and sent in one UpdatePageContent through the whole PageWrite pipeline. Basis: the targets' hashes only (a missing one is InvalidArgument); a moved date warns dateMoved. Result: changed hashes, meta.newObjectIds and meta.replacedObjectIds. Includes the refusals of AD-7 Element edits (empty containers, wrong kind, sent objectIDs) and the redraw bounce.

## Acceptance Criteria

Verify: Unit tests per edit kind and refusal. Live on a large table page: a row appended, a cell edited, a row removed; an OE added in the same Outline between the read and the write survives; restore_from_journal restores the old content as a new page; row edits in a merged table, a nested table and a cloud notebook are tried and any failing case is refused with NotSupported; the token cost of the reported 16-row, 9-cell update is measured.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-efficient-page-edits/epic-efficient-page-edits.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md, §4.3, §4.5, §4.8
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-7 (Element edits), AD-17, AD-9, AD-11, AD-21

## Notes

- Added 2026-12-08 by the approved change "efficient page edits" (Phill).
- Unknown: Row inserts and removes in merged, nested and cloud tables (spine Deferred).
- Sizing: the largest story; if its plan runs past one bmad-build session, split it there into line edits and row edits, with the Verify split to match.
