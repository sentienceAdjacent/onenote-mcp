---
id: 50
type: bug
title: "A refused write still moves the page's date"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# A refused write still moves the page's date

## Description

An `update_page_content` that OneNote refused as `InvalidXml` (0x80042001) can still move the page's `lastModifiedTime` (03:05:21 to 03:06:52 once), with the content hash unchanged (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code). In the clean matrix run it happened on 2 of 39 refusals, both on the Tags page; the other 37, including 14 refused by OneNote for the same cause, left the date alone (the log's `dateMovedOnFailure`). When it happens, a model that retries with its old basis gets `StaleWrite`, which says the page changed, though nothing on it did. The `InvalidXml` error's `userAction` says only to fix the XML and retry.

## Acceptance Criteria

Expected: after OneNote refuses a page write, the caller knows its basis is no longer good: either the error's `userAction` says to re-read the page before retrying, or the server re-reads it and returns the new basis in the error. The plan picks one.

Verify: unit tests with the fake gateway: a COM refusal from `UpdatePageContent` gives the chosen `userAction` or a fresh basis in the error. Live: on a page in `MCP Test Throwaway Content`, send XML OneNote refuses as `InvalidXml`, then follow the error's advice; the corrected write succeeds without a `StaleWrite`.

## Boundaries

- Writes are never retried automatically (AD-7, AD-17); this only changes what the caller is told.
- No change to the basis check itself.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `PageWrite.CheckBasis` (the date compare that gives `StaleWrite`), `CallNamingEntryAsync`, `UpdatePageContentWrite.CallAsync`
- `src/OneNoteMcp.Core/Results/ToolErrors.cs` (the default `InvalidXml` `userAction`)
- `plugin/skills/guide/SKILL.md`, Errors and warnings (`StaleWrite` and `InvalidXml` rows)
- AD-9 (error set and `userAction`) and AD-17 (caller basis) in the spine

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Live check (2026-12-03, dev server on 50's branch, throwaway content notebook, a new page in Run): a `one:TagDef` the caller sent with type and symbol 9999 passed the server's gates and OneNote refused it, `0x80042001`, with the new advice; six refusals, page date unmoved each time, content unchanged; then re-read, fixed (a real To Do tag) and resent with the new basis: ok, no `StaleWrite`. The moved date wasn't reproduced (0 of 6); the fix doesn't depend on it.
- Measured: the date move with the hash unchanged, once. Inferred: the same may follow other COM refusals of `UpdatePageContent`; not checked.
