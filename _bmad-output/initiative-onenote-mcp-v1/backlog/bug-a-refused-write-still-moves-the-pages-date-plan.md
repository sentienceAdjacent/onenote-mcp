---
title: "A refused write still moves the page's date"
type: 'bugfix'
ticket: '50'
created: '2026-12-02'
status: 'built'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '652b9695527dd5c8910bea50a21ab18bbba4b639'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** When OneNote itself refuses an `update_page_content` as `InvalidXml` (0x80042001), it sometimes moves the page's `lastModifiedTime` anyway, content unchanged (spike 46: 2 of 39 refusals, both on the Tags page). The error's `userAction` says only "fix the XML and retry", so a caller that retries with its old basis gets `StaleWrite` ("the page changed") though nothing on it did.

**Approach:** (Phill, Inbox 2026-12-03: "Re-read advice"; plan approved.) The `InvalidXml` error that came from OneNote at step 7 gets its own `userAction`: re-read the page, fix the XML on what it holds now, and send it with the new `meta.basis`. No extra COM call; the server's own `InvalidXml` gates keep the old advice.

</frozen-after-approval>

## Implementation Notes

Oneshot: about 40 lines.

- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.CallAsync` catches a `OneNoteException` from step 7 with `Code == InvalidXml` and rethrows it with `RefusedByOneNoteUserAction`, keeping code, message (with the journal note), HRESULT and flags. Built: the catch sits in `UpdatePageContentWrite`, not in the shared `CallNamingEntryAsync` the plan first named, because `delete_page_content` sends no XML to fix. The server's own `InvalidXml` gates (parse, DOCTYPE, XSD, `z` cut) throw before step 7 and keep the old advice.
- `src/OneNoteMcp.Core/Results/ToolErrors.cs`: unchanged. The default `InvalidXml` advice stays for the gates and for reads.
- Considered giving every refusal from OneNote the re-read advice; going with `InvalidXml` only, because it is the only one measured, `StaleWrite` already says to re-read, and a retry after `ModalDialogOpen` that meets a moved date gets `StaleWrite`, whose advice is right.
- `plugin/skills/guide/SKILL.md`: `InvalidXml` row (from a write with `error.hresult`: re-read first and use the new `meta.basis`).
- Spine: one line under the page-write HRESULT notes (AD-9, near line 545) recording the measurement and the advice. This is a spine change, so it gets a Fable review (model fable, effort low).
- Tests (`UpdatePageContentToolTests.cs`, two facts): the fake gateway throws `InvalidXml` with HRESULT 0x80042001 from `UpdatePageContentAsync`. The tool error carries the new `userAction`, and the journal note is still in the message. A server-gate `InvalidXml` keeps the default advice.
- Out of scope: `restore_from_journal` also calls `UpdatePageContent`. It is not measured, and a restore takes no caller basis.

## Review Triage Log

Quick lens, one pass: 0 high, 0 medium, 3 low, 1 false.
- low, patched: the guide's `InvalidXml` row offered the re-read advice for any write with `error.hresult`; it now names `update_page_content` only.
- low, patched: the `!ex.OutcomeUnknown` guard can't fire (the pipeline sets `OutcomeUnknown` after `CallAsync`, and `InvalidXml` is never ambiguous); removed.
- low, patched via F3 below: the catch also covers `0x80042000` and `0x80042020`; the spine line now says only `0x80042001` was measured.
- false: "no Fable review of the spine line": it ran in parallel.

Fable review (model fable, effort low) of the spine line: 7 confirmed, 3 dropped (when the date moves: a guess; write-grant-only callers already write without a basis; an optional Deferred row). Phill, Inbox 2026-12-03: fix all seven. F1 gates keep their own advice (spine and code comment); F2 "can be StaleWrite"; F3 2 of 16 `0x80042001` refusals of one cause, one run, one page, other codes inferred; F4 "unit tests only; live check pending"; F5 guide `StaleWrite` row names the refused-write cause; F6 AD-17 pointer; F7 one sentence per claim.

## Live Check

Live check (2026-12-03, dev server on 50's branch, throwaway content notebook, a new page in Run): a `one:TagDef` the caller sent with type and symbol 9999 passed the server's gates and OneNote refused it, `0x80042001`, with the new advice; six refusals, page date unmoved each time, content unchanged; then re-read, fixed (a real To Do tag) and resent with the new basis: ok, no `StaleWrite`. Not reproduced: the moved date itself (0 of 6).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Live (main session, after Phill reconnects /mcp):** on a page in `MCP Test Throwaway Content`, send XML that passes the server's gates but that OneNote refuses as `InvalidXml`, follow the error's advice, and the corrected write succeeds without `StaleWrite`. Since 45, the spike's missing-`one:TagDef` refusal no longer reaches OneNote, so the first step is to find XML that still does (search spike 46's run log for OneNote refusals of another cause). The date moved on only 2 of 39 refusals, so the check shows that the advice works; it may not reproduce the moved date.
