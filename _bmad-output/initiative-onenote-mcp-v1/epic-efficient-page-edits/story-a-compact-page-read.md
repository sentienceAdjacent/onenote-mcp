---
tracker_id: 292
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/292
tracker_status: backlog
id: 1
type: story
title: "A compact page read"
parent: epic-efficient-page-edits
covers: [P1]
after: []
hitl: true
risk: medium
---

# A compact page read

## Description

Adds compact: true to get_page_content (default false). Below the one:Page root, the EditedByAttributes group and lastModifiedTime are cut by text span, as the z cut is, never re-serialised. meta.basis comes from the full read; an oversized compact result is stored compact, and each part's elementHashes come from the full piBasic read, paired by objectID. Contract addition (0.14).

## Acceptance Criteria

Verify: Unit tests on a captured large page: compact output is smaller, CDATA and whitespace are byte-identical outside the cut attributes, and every element's hash equals the full read's (compared per element); meta.basis size is recorded beside the body's. Live: minimal OEs written on a page with two authors keep each line's own author attributes, compared attribute by attribute.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-efficient-page-edits/epic-efficient-page-edits.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md, §4.1
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-4 (compact read), AD-20

## Notes

- Added 2026-12-08 by the approved change "efficient page edits" (Phill).
- Unknown: Whether OneNote keeps or inherits author attributes left out of a write (the live check decides; if it inherits, the guide must say so).
