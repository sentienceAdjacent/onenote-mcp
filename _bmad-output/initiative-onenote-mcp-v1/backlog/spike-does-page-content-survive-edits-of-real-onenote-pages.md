---
id: 46
type: spike
title: "Does page content survive edits of real OneNote pages?"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# Does page content survive edits of real OneNote pages?

## Description

Writing page content is the most visible thing the server does, and one formatting demo page found two bugs in minutes (44, 45). Our tests check the write path's safety (grants, stale edits, the journal) mostly on plain pages: only two captured fixture pages hold a tag, and no integration test edits a block with one. The question: which kinds of content OneNote makes, when edited through `update_page_content`, `delete_page_content` and `restore_from_journal`, fail, warn wrongly, or come back changed?

Three parts:
1. **Pages made by hand in OneNote** (Phill's step, about 20 minutes, in a throwaway notebook): to-dos and other tags, tables, every list kind, math, ink, images, attachments, a recording, links, a page from a template, right-to-left text, and anything else the plan lists from the 2013 schema.
2. **An automated matrix** over every Outline of those pages: resend unchanged (must succeed with no warnings and an unchanged page), change one OE, add an OE of the same kind, delete one OE, restore the page from the journal. Each run records the result per content kind.
3. **Claude doing everyday edits** through the packed plugin, headless: for example "add a to-do", "tick the third one", "add a row to this table", "make that bold". This checks the tools' instructions as well as the server.

Who waits: bugs 44 and 45 (a finding may change their fix) and the 1.0 release. The answer goes in a findings doc beside this ticket. Each failure is filed as its own bug, if Phill agrees.

## Acceptance Criteria

Verify: a findings doc with a matrix of content kind × operation (pass, fail, wrong warning, changed on read-back), the Claude-task results, and a recommended bug list; the matrix test is kept as an opt-in integration test so it can rerun before 1.0.

## Boundaries

- Throwaway notebook only; never MCP Test's seeded pages or Phill's own notebooks.
- No product code change in this spike, beyond the opt-in test.
- Never runs the grant command; Phill grants.

## References

- parent — none (standalone backlog leaf)
- Bugs 44 and 45, and the 2026-12-01 demo page they came from
- AD-4, AD-7 `PageWrite` and AD-17 in the spine
- OneMore's docs ("OneNote Defects", "Editing Text") and code: prior art on page XML quirks

## Notes

- Filed 2026-12-01; Phill chose it before 38, 39, 40 and 43 (Inbox, 2026-12-01).
