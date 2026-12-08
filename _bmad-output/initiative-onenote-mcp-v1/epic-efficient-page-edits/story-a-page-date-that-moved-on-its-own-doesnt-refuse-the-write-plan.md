---
title: 'A page date that moved on its own does not refuse the write'
type: 'feature'
ticket: '3'
created: '2026-12-07'
status: 'built'
route: 'full'
route_source: 'auto'
baseline_revision: '667cde334e4d98ecb0dd7bf8d282c43addca50c4'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** OneNote can move a page's `lastModifiedTime` with nothing on the page changed (after `create_page` with `parentPageId` elsewhere in the section, or a late bump after the caller's own write; reported, not reproduced here). AD-17 refuses every date mismatch, so `update_page_content` and `delete_page_content` fail with a spurious `StaleWrite`.

**Approach:** In the shared page-write basis check (step 5), when the basis date differs from step 3's but the basis `pageHash` equals step 3's, go on: send step 3's date to COM and add the warning `dateMoved`. Only for `update_page_content` and `delete_page_content` (spine AD-17 "A date that moved with nothing else", change Q6 and O3). Everything else keeps today's rule.

## Boundaries & Constraints

**Always:** the rule applies only when the basis carries a `pageHash` equal to step 3's, compared ordinally; the date sent to COM is then step 3's date exactly as read; the element-hash checks still run after it; `dateMoved` names the page ID only (no date, no content) and its userAction says no action is needed; a basis date that isn't a date stays `InvalidArgument`.

**Never:** no change to a page soft delete (`delete_hierarchy_object` on a page: `SoftDeleteUseCase` keeps `StaleWrite` on any date mismatch), `permanently_delete_object`, hierarchy writes or `set_page_level`; no change to protected sections without a read grant (their basis can't carry a hash, so a moved date stays `StaleWrite`); no version bump or contract-snapshot change (story 6 owns 0.14); no guide/README/site edits (story 6); no live OneNote checks in this build.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Match (update, delete) | basis date ≠ step 3's, basis `pageHash` = step 3's, target hashes match | ok; warning `dateMoved`; COM gets step 3's date; journal entry taken | No error expected |
| Mismatch (update, delete) | basis date ≠ step 3's, basis `pageHash` ≠ step 3's | `StaleWrite`, no snapshot, no COM call | as today |
| Missing pageHash (update, delete) | basis date ≠ step 3's, no `pageHash` | `StaleWrite`, no snapshot, no COM call | as today |
| Same date | basis date = step 3's | as today (caller's date to COM, no `dateMoved`) | — |
| Moved date, stale target | pageHash matches but a target's element hash differs | `StaleWrite` | element check still runs |
| Page soft delete | `delete_hierarchy_object` on a page, moved date, matching `pageHash` | `StaleWrite` (unchanged) | page delete keeps its rule |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `PageWrite.CheckBasis(basis, targets, comparePageHash)` (~l.261) is step 5 for all page writes; the date compare at ~l.283-294 throws `StaleWrite`. Callers: `UpdatePageContentWrite.CheckBasisAsync` (~l.831), `DeletePageContentWrite.CheckBasisAsync` (~l.1192), `SoftDeleteUseCase` (l.244, `comparePageHash: true`, must not change). `current` is `PageBasis.From(BasicXml)` (step 3's read). `NamesIds` false only in a protected section without a read grant.
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- warning codes; add `DateMoved = "dateMoved"` with an XML doc (AD-9).
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs`, `DeletePageContentTool.cs` -- `[Description]` sentence on basis/StaleWrite; add one short clause on `dateMoved` (descriptions are stripped from the contract snapshot).
- `tests/OneNoteMcp.Tests/UpdatePageContentToolTests.cs` -- `StaleDate_IsStaleWrite_WithNoComWrite` (l.465) uses the read's real `pageHash` with an old date, so it now succeeds: replace it with the match/mismatch/missing tests. Helpers: `BasisArgument(date, hash)`, `AfterWrite`, `Ok`, `Error`, `Codes`, `AssertRefusedAsync`, `gateway.UpdateCalls`, `ReadDate`.
- `tests/OneNoteMcp.Tests/DeletePageContentToolTests.cs` -- same for `StaleDate_IsStaleWrite_WithNoComDelete` (l.189); helpers `Deletes`, `gateway.DeleteCalls`.
- `tests/OneNoteMcp.Tests/SoftDeleteToolTests.cs` -- `Page_StaleDate_IsStaleWrite_NoSnapshot_NoCom` (l.275) already passes `ReadBasis.PageHash` with an old date and expects `StaleWrite`: it is the guard that a page delete keeps its rule; keep it green, unchanged.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- add `DateMoved` -- AD-9 warning code.
- [x] `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- give `CheckBasis` an opt-in (`allowMovedDate`, default false); on a date mismatch with the opt-in and an ordinally equal non-null basis `pageHash`, use step 3's date for COM and add `dateMoved`, else `StaleWrite` as now; pass it true from the update and delete-content writes; update the XML docs (step 5 summaries) -- spine AD-17.
- [x] `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs`, `DeletePageContentTool.cs` -- one clause each: a date that moved while `pageHash` matched is written with `dateMoved`, which needs no action.
- [x] `tests/OneNoteMcp.Tests/UpdatePageContentToolTests.cs`, `DeletePageContentToolTests.cs` -- replace each StaleDate test with: match (ok, `dateMoved` only, COM date = `ReadDate`, one journal entry), mismatch pageHash (`StaleWrite`, refused), missing pageHash (`StaleWrite`, refused); plus update: moved date with a stale target hash is `StaleWrite`.

**Acceptance Criteria:**
- Given a moved date and a matching `pageHash`, when `update_page_content` or `delete_page_content` runs, then the result's warnings contain `dateMoved` and its message names neither date nor page text.
- Given `delete_hierarchy_object` on a page with a moved date and matching `pageHash`, then it is `StaleWrite` (existing test stays green).
- Given the full unit suite, then it passes with `-warnaserror` and the contract snapshot is unchanged.

## Implementation Notes

- `PageWrite.DateMovedUserAction` (public const) holds the `dateMoved` userAction, beside `NoBasisUserAction`, so tests assert it.
- Build `-warnaserror` 0/0; unit suite 6630 passed, 4 skipped (pre-existing skips), 0 failed, 2026-12-07; no snapshot file changed.

- Live check: PASSED 2026-12-08 (main session, combined build of #299/#300/#301, cloud test notebook). With page A **not displayed**, a subpage under B, a subpage under A and a 30 s wait never moved A's date: the stale-date write went through with no warning. With page A **displayed** in OneNote, a subpage under B moved A's date (14:24:58 → 14:25:40) with pageHash unchanged: `update_page_content` with the earlier basis returned ok + `dateMoved`; repeated for `delete_page_content` of a spare Outline (14:25:45 → 14:25:50): ok + `dateMoved`. So the drift seen live needs the page on screen.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, 2026-12-07): high 0, medium 1, low 2, false 0, maybe-false 0. All patched by the implementer; build -warnaserror clean, 6631 passed, 4 skipped (unrelated ProtectedByPathToolTests), 0 failed.
- medium / patch -- `PageWrite.CheckBasis` moved-date arm: a step 3 read with no `lastModifiedTime` took the arm and sent an empty date to COM with `dateMoved`, where it was `StaleWrite` before (verified: `ToUtc(null)` can't equal a parsed date, so the arm was reached). Fixed: the arm also requires `current.LastModifiedTime` non-null.
- low / patch -- tool descriptions read as if the date were written/deleted. Reworded to "if only the page's date moved and its pageHash still matches, the write (delete) goes through with the warning dateMoved, which needs no action".
- low / patch -- no delete test for a moved date with a matching pageHash but a stale Outline hash. Added `MovedDate_MatchingPageHash_AStaleOutline_IsStaleWrite_WithNoComDelete`.

## Design Notes

Decisions made without a human (Phill pre-approved tonight's plans, 2026-12-08; recorded here as asked):
- D1: opt-in parameter on the shared `CheckBasis`, not a copy per write, so the soft delete (also a caller) keeps its rule by default.
- D2: COM gets step 3's date as read (the string from `PageBasis.From(BasicXml)`), matching the `noBasis` path; the caller's stale date would make OneNote refuse with 0x80042010 on a displayed page.
- D3: no `<Version>`/snapshot bump here: warning codes aren't in the output schema, so the snapshot doesn't change; the 0.14 bump is story 6's (Verify "contract snapshot is 0.14") and one bump avoids conflicts between parallel lanes.
- D4: `dateMoved` carries a userAction ("nothing to do; use this result's meta.basis") so clients that show only userAction get the "no action" message.
- D5: a moved date doesn't also add `partialBasis`; it's a full basis whose date was superseded.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live check (hitl, pending, main session): in a test notebook section with two pages, read page A (`get_page_content`, keep `meta.basis`); `create_page` with `parentPageId` = page B in the same section; re-read A only to see whether its `lastModifiedTime` moved with `pageHash` unchanged; then `update_page_content` (one small OE edit) on A with the earlier basis -> ok with `dateMoved` (if the date didn't move, record that and the write simply goes through without it); repeat with `delete_page_content` of a spare Outline. Record whether page A was displayed in OneNote during the run.
