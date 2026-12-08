---
tracker_id: 296
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/296
tracker_status: backlog
id: 5
type: story
title: "A Markdown page read"
parent: epic-efficient-page-edits
covers: [P5]
after: [4]
hitl: false
risk: medium
---

# A Markdown page read

## Description

Adds format: "markdown" to get_page_content (default xml): the title, lines in order with list marks and indents, tables, links, and placeholders for objects; each line ends with one objectID marker, and page text is escaped so it can't fake one; meta.basis has elementHashes only with includeHashes: true; every AD-21 removal applies first. The body travels in the new markdown field; oversized results are parted at line boundaries. Read-only.

## Acceptance Criteria

Verify: On captured fixtures (headings, nested lists, a table, a link, an image, an equation, a line whose text looks like a marker): every line's text and order kept, each marker names the line's objectID, marker-like text comes out escaped, nothing withheld without a read grant appears; an oversized result's parts carry the right hashes when asked.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-efficient-page-edits/epic-efficient-page-edits.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md, §4.2
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-4 (Markdown read), AD-9, AD-20

## Notes

- Added 2026-12-08 by the approved change "efficient page edits" (Phill).
