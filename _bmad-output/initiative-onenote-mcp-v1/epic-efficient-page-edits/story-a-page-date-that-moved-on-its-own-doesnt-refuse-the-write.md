---
tracker_id: 294
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/294
tracker_status: backlog
id: 3
type: story
title: "A page date that moved on its own doesn't refuse the write"
parent: epic-efficient-page-edits
covers: [P3]
after: []
hitl: true
risk: low
---

# A page date that moved on its own doesn't refuse the write

## Description

For update_page_content and delete_page_content: when the basis date differs from step 3's but the basis pageHash equals step 3's, the write goes on with step 3's date sent to COM and the warning dateMoved; otherwise StaleWrite as before. A page delete and protected sections without a read grant keep their rules. Adds dateMoved to the envelope (0.14).

## Acceptance Criteria

Verify: Unit tests for match, mismatch and missing pageHash on both tools. Live: create_page with parentPageId, then an edit of a sibling page with the earlier basis goes through with dateMoved; the plan records whether the page was displayed.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-efficient-page-edits/epic-efficient-page-edits.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md, §4.5
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-17 (a date that moved), AD-9

## Notes

- Added 2026-12-08 by the approved change "efficient page edits" (Phill).
