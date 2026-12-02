---
id: 55
type: bug
title: "Claude can't find the page's named styles"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# Claude can't find the page's named styles

## Description

Asked to highlight "the line in the Quote style" and to make "the line in the Code style" Heading 2, headless Claude (default model, packed plugin 0.11.0-rc.1) said the page had no such style: that it defined only `PageTitle` and `Normal`. The page's `QuickStyleDef`s include `blockquote`, `code`, `cite` and `h1`–`h6` (2026-12-01, measured, spike 46's Claude tasks on `MCP Test Throwaway Content`, one run each). Possibly (inferred) the page was large enough to come back as an index (`read_result`) and Claude didn't expand it.

## Acceptance Criteria

Expected: asked about a line in a named OneNote style (Quote, Code, Citation, Heading 1–6, Normal, Title), Claude finds it, including on a page that comes back as a large-result index.

Verify: the guide maps OneNote's style names to `QuickStyleDef` names (`h1`…`h6`, `cite`, `blockquote`, `code`, `p`, `PageTitle`) and says where they are in a large result; live: rerun spike 46's Claude tasks "highlight" (t08) and "Heading 2" (t11) on a fresh copy of the hand-made text page; each finds and changes the right line.

## Boundaries

- Guide text first; a server change only if the plan finds the large-result index hides the style definitions.

## References

- parent — none (standalone backlog leaf)
- `plugin/skills/guide/SKILL.md`: Page XML ("Headings": names `h1`…`h6`, `p`, `PageTitle`, `cite`, `code`, but not `blockquote` or the names OneNote shows) and Large results
- `plugin/skills/guide/references/page-writes.md` (oversized pages)
- AD-20 (large-result delivery) in the spine

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the two "no such style" answers. Inferred: the large-result cause; whether the page came back as an index wasn't checked.
