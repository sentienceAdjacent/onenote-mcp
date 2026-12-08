---
tracker_id: 291
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/291
tracker_status: backlog
type: epic
title: "Efficient page edits"
parent: initiative-onenote-mcp-v1
covers: [R1, R6]
after: []
assignee: ""
risk: medium
---

# Efficient page edits

## Description

Editing a big OneNote page through the server costs far more than the edit: one reported update of one page (16 new table rows, 9 cell edits) took about 514k tokens and 34 minutes, because every edit resends whole Outlines, every line carries about 600 characters of author and time attributes, line breaks inside tags make unchanged text look changed, and a date that moved on its own refuses the write. This epic adds a tool that edits single lines and table rows by ID, a compact read and a Markdown read, and fixes the date and line-break problems, as the approved change "efficient page edits" and the amended spine (AD-4, AD-7, AD-17 and others) set out.

## Outcome

An agent edits a few lines or rows of a large page without resending the page, and reads a page in a fraction of today's size. The signal: the reported update (16 rows, 9 cell edits), repeated with `update_page_elements`, costs a small fraction of 514k tokens, measured in story 4's live check.

## Requirements

- P1 (R1): `compact: true` on `get_page_content`: author and time attributes cut by text span below the root; per-element hashes equal a full read's. (spine AD-4 compact read, AD-20)
- P2 (R6): unchanged-text check ignores whitespace inside tags; an existing `onenote:` link in the same OE passes the link-form check. (spine AD-7 HTML check)
- P3 (R6): a moved page date with a matching `pageHash` is written with `dateMoved`, for `update_page_content` and `delete_page_content`. (spine AD-17, AD-9)
- P4 (R6): `update_page_elements`: replace, insert, append and remove of OEs and table rows by `objectID`, server-side rebuild under the lock, target-hash basis, small result. (spine AD-7 Element edits, AD-17, AD-9, AD-11, AD-21)
- P5 (R1): `format: "markdown"` on `get_page_content`: read-only, escaped line ID markers, hashes only with `includeHashes`. (spine AD-4 Markdown read, AD-9, AD-20)
- P6 (R7): guide, README and site updated; permission-form wording; contract snapshot 0.14. (change §4.9; spine AD-14)

## Done when

1. A compact read of a large captured page is smaller than the full read, with equal per-element hashes.
2. A page with line breaks inside tags and an `onenote:#…&base-path=` link, resent on one line, passes the HTML check.
3. An edit after `create_page` with `parentPageId` goes through with `dateMoved` when the page's content didn't change.
4. Live: a row appended, a cell edited and a row removed on a large table page with `update_page_elements`; `restore_from_journal` restores the old content as a new page.
5. A Markdown read keeps every line's text and order, with each line's `objectID`.
6. The guide, README and site name only shipped tools and options; `claude plugin validate --strict` passes; the contract snapshot is 0.14.

## Boundaries

Changes the server's page reads and page writes, the guide, the README and the site. Doesn't change grants, the journal format, hierarchy writes or search. The whole-Outline path of `update_page_content` stays as it is.

## References

- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-4, AD-7, AD-9, AD-14, AD-17, AD-20, AD-21
- rationale — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/.memlog.md, entries of 2026-12-07/08
- prior art — _bmad-output/initiative-onenote-mcp-v1/epic-read-only-release/research-onemore-lessons.md, rows 1, 31, 32, 36

## Notes

- Decision (Phill, 2026-12-08): lands before the 1.0 integration run; six stories (Q10).
- Assumption: the figures that motivated it are reported from one session on a cloud notebook, not reproduced here.
- Unknown: the desktop app's real update step for the guide plugin (O4, tested separately); story 6 waits on it or leaves it marked open.
- Unknown: whether a compact write keeps each line's own author attributes on a multi-author page; story 1's live check settles it before release.
