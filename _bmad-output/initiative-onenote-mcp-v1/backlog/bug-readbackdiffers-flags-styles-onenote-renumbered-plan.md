---
title: 'readBackDiffers flags styles OneNote renumbered'
type: 'bugfix'
ticket: '44'
created: '2026-12-02'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 1
baseline_revision: '84676d2170ba6170a1a4dc4c4fe211dfe9bb44ab'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** OneNote renumbers `QuickStyleDef` indexes on a write: new styles in first-use order (the demo page: ~50 warnings) and, on a first write to a box, the page's existing ones (measured again 2026-12-02 after 45: 4 warnings on the Text and Styles box, 3 on each Lists box, every style kept). Each OE keeps its style by name, but the read-back compares raw `quickStyleIndex` values and warns `readBackDiffers`, so a correct write looks half-failed and a model may resend it.

**Approach:** In the read-back compare, a `quickStyleIndex` whose raw value differs counts as the same when the definition it names in the sent XML and the one it names in the read-back are the same style: the read-back definition has the same `name` and the same value for every other attribute the sent definition carries (`index` aside; attributes OneNote fills in itself are ignored). Since 45, the sent XML carries every definition its content uses, so both sides can be looked up.

## Boundaries & Constraints

**Always:** a real style change OneNote didn't apply still warns; when either side's definition can't be found, compare the raw index as today; values compare with the existing `SameValue` rules (numbers by value, booleans by meaning).

**Never:** change what is written; touch other attributes' comparison, tags (`Tag@index`, not seen renumbered) or other read-back checks.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| New styles renumbered | Sent defs 1=h1, 3=p; OEs use 1, 3; read-back defs 1=p, 2=h1, OEs 2, 1 | No `quickStyleIndex` diff | none |
| Existing styles renumbered | Box resent with defs 0–9 (45 added them); read-back defs renumbered, each OE the same name | No diff | none |
| Real change ignored | OE sent with cite's index; read-back OE still on code's index | `AttributeDiffers` quickStyleIndex | none |
| Same name, other attributes | Sent def p with `font="Consolas"`; read-back OE on a p def with Aptos | Diff (the style the caller sent wasn't kept) | none |
| Definition missing | Sent or read-back has no def at that index | Raw index compare, as today | none |
| Same index, same def | Unchanged | No diff | none |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- `CompareReadBack` (:267) builds `sent` and `after` roots; `CompareAttributes` (:444) is the only place `quickStyleIndex` is compared (via `SameValue`, :467); callers at :322, :384, :433 already pass `afterRoot` -- add the sent root the same way (or reach it with `sent.Document?.Root`). `StyleIsItsQuickStyle` (:504-540) shows the existing def lookup by `@index` with `SameValue`; reuse its pattern. XName `QuickStyleDef` exists (:104-109).
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `UpdatePageContentWrite` passes `SentXml` (now with 45's added defs) to the compare (:690); `ReadBackUserAction` text (renumbering hint from 45) -- leave unless it now misleads.
- `tests/OneNoteMcp.Tests/PageWriteCheckTests.cs` -- read-back compare tests; fixtures under `tests/OneNoteMcp.Tests/Fixtures/synthetic/` (`styled-tagged-page-Basic.xml` from 45 has defs 0–10).
- Spine AD-7 read-back bullet (~:251) -- one clause: quickStyleIndex compares by the definition it names.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- in `CompareAttributes`, for `quickStyleIndex` on a raw mismatch, look up the sent def (sent root) and the read-back def (`afterRoot`) by index; equal when both exist and every attribute the sent def carries, but `index`, is on the read-back def with a `SameValue` value (`font`, `fontColor` and `highlightColor` ignoring case, as `StyleIsItsQuickStyle` does); fall back to the raw `SameValue` compare only when either definition can't be found -- the fix
- [x] `tests/OneNoteMcp.Tests/PageWriteCheckTests.cs` -- one test per I/O matrix row, on synthetic XML shaped like the measured renumbering
- [x] Spine AD-7 read-back bullet -- add the clause; `PageWriteCheck.CompareReadBack` doc comment -- same clause

**Acceptance Criteria:**
- Given a new page in "Probe 45", when the formatting-demo-style write (new styles h1, h2, p, cite and so on, with their definitions) is sent, then no `quickStyleIndex` `readBackDiffers` is raised.
- Given a fresh copy of the Originals Text and Styles page, when its styled box is resent unchanged (first write), then no `readBackDiffers` is raised and all 10 styles are kept.
- Given a box on a Probe 45 page, when one line's style is changed (cite to code, with definitions), then it applies with no warning.

## Implementation Notes

- `CompareAttributes` (and `CompareOutline`/`Walk`) now take the sent root; every `quickStyleIndex` compares through `SameQuickStyle` (loop 1: raw values equal or not): when both defs are found by `QuickStyleDefAt`, the sent def's attributes but `index` must all be on the read-back def with a `SameValue` value (`font`, `fontColor`, `highlightColor` also equal ignoring case), `name` required; when either is missing, the raw indexes compare by `SameValue`. `StyleIsItsQuickStyle` reuses `QuickStyleDefAt`. `ReadBackUserAction` (loop 1) now says a quickStyleIndex is reported only when the definition it names differs from the one sent, not "compare by name".
- Tests: 10 cases in `PageWriteCheckTests` (one per matrix row, plus read-back-only attributes ignored; missing def is a two-case theory; loop 1 added a style change renumbered onto the same raw index, and font/colours in another case). Unit suite 5138 passed, 3 skipped; build 0 warnings (2026-12-02). Live acceptance checks not run (no OneNote here).

### Live acceptance checks (2026-12-02, onenote-dev on this branch's build)
- New styles (the demo-style write, 10 definitions on a new "Probe 45" page): ok, 0 warnings (the same write on 45's build gave 7), all 10 styles kept.
- Style change cite → code on that page: ok, 0 warnings (2 before 44), applied.
- Untouched boxes in "Run" resent unchanged (Links ×6, Page setup - template, Page setup - insert): ok, 0 warnings, styles kept.

## Plan Change Log

- **Loop 1 (2026-12-02).** Trigger: review finding 1 (equal raw indexes bypass the definition compare). Amended: Tasks -- compare definitions for every quickStyleIndex, raw fallback only when a definition is missing; case-insensitive font and colours; ReadBackUserAction text; spine clause states the three cases separately; two more tests. Known-bad state avoided: a renumbered page where an ignored style change lands on the same raw number passes silently. KEEP: `SameQuickStyle` (sent attributes ⊆ read-back, `index` aside, `name` required), the `QuickStyleDefAt` helper reused by `StyleIsItsQuickStyle`, threading `sentRoot` through `CompareOutline`/`Walk`/`CompareAttributes`, and the 8 tests for the matrix rows.

## Review Triage Log

### Pass 1 (quick lens + Fable spine review, 2026-12-02)

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | Equal raw indexes skip the definition compare, so a style change OneNote ignored can pass when renumbering lands it on the same number | medium | bad_plan | `CompareAttributes` calls `SameQuickStyle` only after `!SameValue`; the plan's task said "on a raw mismatch", contradicting Always ("a real style change … still warns"); renumbering is measured on first writes, so equal numbers no longer mean the same style |
| 2 | `ReadBackUserAction` still says "compare styles by the QuickStyleDef name", which misleads for the same-name, other-attributes warning | low | bad_plan (folded) | `PageWrite.cs:462-463`; after the fix the remaining quickStyleIndex warnings are real |
| 3 | Definition attributes compare case-sensitively; `StyleIsItsQuickStyle` compares font and fontColor ignoring case | maybe-false | bad_plan (folded) | Whether OneNote changes case is unmeasured; the fix is to use the same rule as `StyleIsItsQuickStyle` for font and colour attributes |
| 4 | Spine and doc comment give the wrong cause ("when either can't be found … so … still warns") | low | bad_plan (folded) | Both cases warn because the definitions differ, not because one is missing |
| 5 | Spine :252 still reports 2 readBackDiffers for cite→code as current; no memlog entry; evidence labelled measured though live checks pending | low | Fable findings to Phill | Spine text; memlog has no backlog 44 line |

### Pass 2 (quick lens, 2026-12-02)

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | A sent def attribute OneNote omits as a default fails `SameQuickStyle` | medium | patch | Real OneNote read `Fixtures/cloud/page-Basic.xml:10-25` omits highlightColor and the booleans; XSD :889-900 defaults; fix compares a missing attribute to its schema default |
| 2 | Test helper hides that case | low | patch | `Def` puts highlightColor on both sides |
| 3 | `ReadBackUserAction` text is incomplete and shown on unrelated warnings | low | patch | Shared by ObjectIdChanged, Missing, OeCountDiffers and the count-only warning (:765-779, :814) |
| 4 | Plan file status differs between staged diff and working copy | false | reject | The diff was written before the status change; the commit takes the working copy |

## Design Notes

Name alone isn't enough: backlog 36 measured that a definition sent at a used index gets a new index, so a page can hold two `p` definitions with different fonts; a caller's custom `p` that OneNote mapped to the page's plain `p` must still warn. Comparing every attribute the sent definition carries (index aside) keeps that warning and drops only pure renumbering; attributes only the read-back has are ignored because OneNote may fill in defaults for a definition a model wrote by hand (inferred, not measured).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- The three live acceptance checks, run by the main session with onenote-dev on this branch's build.
