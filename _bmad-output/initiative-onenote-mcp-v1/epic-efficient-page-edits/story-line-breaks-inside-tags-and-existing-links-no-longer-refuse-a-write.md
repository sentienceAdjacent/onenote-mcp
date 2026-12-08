---
tracker_id: 293
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/293
tracker_status: backlog
id: 2
type: story
title: "Line breaks inside tags and existing links no longer refuse a write"
parent: epic-efficient-page-edits
covers: [P2]
after: []
hitl: true
risk: medium
---

# Line breaks inside tags and existing links no longer refuse a write

## Description

First captures a real page with line breaks inside <a> and <span> tags and an onenote:#…&base-path= link as a fixture, and words the rule from it. Then a one:T counts as unchanged when equal after whitespace runs inside tags (as Tokenize finds them) count as one space; a text the two tag scans disagree on counts as changed. An onenote: link whose href equals a real link's in the same OE on the read passes the link-form check; every other part of the HTML check, the AD-7 character refusals included, still applies.

## Acceptance Criteria

Verify: The captured page resent on one line passes the HTML check; the same link moved to another OE, a new disallowed link, and an existing link holding a control character still fail; the fixture's line-break form is recorded in the plan.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-efficient-page-edits/epic-efficient-page-edits.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md, §4.4
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-7 (`PageWrite` HTML check)

## Notes

- Added 2026-12-08 by the approved change "efficient page edits" (Phill).
- Unknown: Where OneNote puts the line break inside a tag (between attributes or inside a quoted value); the fixture decides the exact rule.
