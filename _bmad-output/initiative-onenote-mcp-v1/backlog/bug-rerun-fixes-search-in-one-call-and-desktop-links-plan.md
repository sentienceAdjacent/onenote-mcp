---
title: 'rc.2 re-run fixes: a search result comes back in one call; link wording for the desktop app'
type: 'bugfix'
ticket: '316'
created: '2026-12-08'
status: 'built'
baseline_revision: '370c1de0458e387545fd1f851b51a8068b5fef47'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** (1) `ResultDelivery.Deliver` measures the body and `meta.filtered` together; when ~1,170 `noMatch` entries push a small search result over `results.inlineMaxChars`, it stores the whole body and returns an index, so even a one-page hit needs a `read_result` call (GitHub #316, rc.2 re-run example 2). (2) The Claude desktop app's chat shows an `onenote:` link as plain text that can't be clicked (example 15).

**Approach:** (1) Before storing the body, move `meta.filtered` (then `meta.withheld`) to its stored list; if the result then fits, return the body inline with `filteredCount`/`filteredResultId` (and the withheld pair when moved). Otherwise the existing path runs unchanged. No contract change; nothing dropped (AD-20). (2) The two link tools' descriptions and the guide say: in the desktop app's chat, when the user asks for a link, offer to open the page in OneNote (`navigate_to`) and give the web link (`get_web_hyperlink_to_object`); in Claude Code the `onenote:` link stays the default.

</frozen-after-approval>

## Implementation Notes

Oneshot: about 100 lines across ResultDelivery, its tests and wording in five text places.

- `ResultDelivery.InlineAfterMovingLists`: runs after the inline check fails and before the body is stored. It picks the lists' result IDs first, measures the response with the moved meta, and stores the lists only when the response then fits; otherwise it stores nothing and the old path (body stored, header moves judged on the first index) runs unchanged, so a big body whose list fits its index header keeps the list inline as before. `StoreList` takes an optional ID.
- The rule is in the delivery step, so `get_hierarchy`'s `meta.withheld` gets it too; its description now says so.
- Tests: `FindResultCapTests` — the old `ASmallBody_…_IsStored` test asserted the behaviour this issue fixes and now asserts inline (body unchanged, `filteredResultId` set, list reads back whole); added both-lists, withheld-only and too-big-body-stores-no-extra-list cases. `LiveRunWordingTests` — the link rule for the desktop app's chat.
- Wording: the two link tools, both guide copies (`pack-guide.ps1 -Plugin`; its rewrite of `guide-plugin/.claude-plugin/plugin.json` was line endings only and was reverted), README row, spine AD-20 (#316 sentence).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks:**
- On rc.3, fresh desktop chats: example 2 (no read_result after find_pages), example 15 (offer to open + web link).

### Pass 1 (quick lens) — high 0, medium 2, low 3, false 0, maybe-false 0

| Finding | Verdict | Route | Evidence |
|---|---|---|---|
| Guide "Get a link" still said "Only when the user asks for a web link", against the new desktop bullet | medium | patch | Real (both guide copies). Now "Outside the desktop app's chat, only when …"; guide-plugin regenerated. |
| `get_hierarchy` description says withheld moves only when a too-large result's header is too long | medium | patch | Real: the inline path applies to every read tool. Now "would make the result, or a too-large result's header, too long". |
| README row "only when" reads as contradicting the desktop sentence | low | patch | Added "though" to mark the exception. |
| Spine sentence cites no decision | low | patch | Now cites Phill's issue #316 (2026-12-08), which states the fix. |
| "offer to open the page" though links can name a notebook or section | low | reject | The issue's own wording; the case it covers is a page link, and navigate_to takes any hierarchy ID, so the offer still works. |
| No test of a lapsed grant on a list moved on the inline path | low | reject | Same `StoreList` with the same grants as the stored path, which `AMovedWithheldList_UnderALapsedGrant_…` covers. Coverage gap, no defect. |
