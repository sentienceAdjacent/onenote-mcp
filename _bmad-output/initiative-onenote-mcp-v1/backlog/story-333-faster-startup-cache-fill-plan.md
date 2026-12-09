---
title: 'Make the startup cache fill faster'
type: 'feature'
ticket: '333'
created: '2026-12-09'
status: 'built'
baseline_revision: 'c9fe666c2115c44dec9715c728b1be348bb77ce2'
route: 'full'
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

**Problem:** On 0.14.0-rc.4 (2026-12-09) the startup fill (#317) took about 70 s for ~1,180 pages, so a search in the first minute still read most pages itself (44 s) (GitHub #333).

**Approach:** List pages from `GetHierarchy` of the root at pages scope instead of a root `FindPages`; read several pages per STA turn (up to 5, stopping early once about 200 ms is spent), still letting a waiting tool call go first between turns; read the most recently modified pages first; log the fill's start and finish times on its line.

## Boundaries & Constraints

**Always:** the #317 rules stay: memory only; protected sections (granted or not), recycle-bin pages, pages without a usable time and pages already cached are never read; `search.cacheMaxMB` respected and never evicts (stops at the first page that won't fit); `search{}` re-read before each turn; text read during a turn in which a tool call started isn't cached; a deleted page is skipped, any other error ends the fill; no fill in the permission form's process or when OneNote isn't running with a window.

**Never:** no change to search results or the tool contract; no retry loops; no page IDs or text in the log line.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Order | pages with different `lastModifiedTime` | read newest first | — |
| Batch | 12 readable pages | 3 gateway turns: 5, 5, 2 | — |
| Budget | a turn's reads pass the budget | the turn returns what it read; the rest go in the next turn | — |
| Tool call | a call starts while a turn runs | no further turn until it ends; that turn's text not cached | — |
| Deleted page in a turn | ObjectNotFound for one page | that page skipped, the turn's other pages kept | — |
| Other error in a turn | ComBusy, Timeout | fill ends | outcome `Failed`, code logged |
| Log | fill ends | line carries `started=` and `finished=` UTC times | — |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/IOneNoteGateway.cs` -- add `GetPageContentsAsync(ids, pageInfo, budget, ct)` with a default body (one `GetPageContentAsync` per page) so the many test gateways keep compiling.
- `src/OneNoteMcp.Com/ComGateway.Reads.cs` -- the real batch: one `RunAsync` (one STA work item, one deadline) looping `GetPageContent`; ObjectNotFound recorded per page, any other exception thrown out (busy/reconnect handling unchanged, the whole turn retried).
- `src/OneNoteMcp.Core/UseCases/PageTextCacheFill.cs` -- listing, order, turns, start/finish times in the result.
- `src/OneNoteMcp.Server/Search/PageTextCacheFillService.cs` -- log line.
- `src/OneNoteMcp.Core/UseCases/FindPagesUseCase.cs` -- reference: title-only listing via `GetHierarchyAsync(start, Pages)` and `SearchResults.Pages`; unchanged.
- Tests: `tests/OneNoteMcp.Tests/PageTextCacheFillTests.cs` (FillGateway answers the Pages-scope hierarchy and records turns), `ComGatewayTests.cs` (`FakeApplication`).

## Tasks & Acceptance

**Execution:**
- [x] `IOneNoteGateway.cs` + `PageContentRead` record -- batch read port.
- [x] `ComGateway.Reads.cs` -- batch in one STA turn.
- [x] `PageTextCacheFill.cs` -- hierarchy listing, newest first, turns of `BatchSize` 5 / `BatchBudget` 200 ms, settings re-read before and after each turn, `StartedAt`/`FinishedAt`.
- [x] `PageTextCacheFillService.cs` -- `started=`/`finished=` on the line.
- [ ] Tests (TDD): order, batch sizes, waiting call goes first, log times, ComGateway batch (one thread, budget, not-found per page, other error).
- [ ] Docs: spine AD-12 "Fill at startup" bullet, memlog line, README if it describes the fill.

**Acceptance Criteria:**
- Given a fill, when it lists pages, then it calls `GetHierarchy("", Pages)` and no `FindPages`.
- Given a fill that finished, when `find_pages` runs, then it makes no page reads (keys match).

## Implementation Notes

- Implemented directly in the delegated build session (no further subagent), as #317 was; checkpoint 1 ran unattended (not hitl, stop at built).
- New port method `IOneNoteGateway.GetPageContentsAsync(ids, pageInfo, budget, ct)` with a default body (one call per page) and record `PageContentRead`; `ComGateway` runs the batch as one `RunAsync` work item, keeping ObjectNotFound (0x80042014) per page. `FakeGatewayTests` method count 32 → 33.
- Turns carry each page's queue position, so a turn cut short by its budget puts the rest first in the next turn; a turn that returns nothing moves on one page (no endless loop).
- Settings re-read before and after each turn; a turn during which a tool call started is dropped whole.
- Log line: `started=`/`finished=` (UTC, ms) after `ms=`; times come from the fill's `TimeProvider.GetUtcNow`.
- Docs: README (limits bullet, settings section), spine AD-12 "Fill at startup" bullet, memlog entry.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens): 4 findings. high 0, medium 1, low 2, false 0, maybe-false 1.

| # | Finding | Verdict | Route | Evidence / action |
|---|---------|---------|-------|-------------------|
| 1 | `ComGateway.GetPageContentsAsync` kept only 0x80042014 per page; the six other HRESULTs `HResultMap` maps to ObjectNotFound (page/section gone) ended the fill | medium | patch | Real: #317 went through `HResultMap`. Now `HResultMap.ToErrorCode(hr) == ObjectNotFound`; test is a theory over 0x80042014, 0x80042005, 0x80042004. |
| 2 | A turn shares one call deadline, so a slow page after up to 200 ms of reads could time out where it alone would not | low | reject | Real but the margin is at most the 200 ms budget against `timeouts.callSeconds`; a page that close to the deadline is unlikely, and the fix (per-read deadlines inside one work item) adds complexity. |
| 3 | "No reads after a finished fill" is proven only against a fake whose hierarchy and search XML are the same | maybe-false | defer | Hierarchy vs FindPages page times unmeasured; already in Design Notes, spine and memlog. Settled by the issue's live check. |
| 4 | The interface's default `GetPageContentsAsync` body has no test | low | patch | Added `DefaultBatch_OneReadPerPage_KeepsADeletedPage_StopsAtTheBudget` through `VaultGateway`, which uses the default. |

## Design Notes

Unverified premise: a page's `lastModifiedTime` in `GetHierarchy` equals the one root `FindPages` gives (both are hierarchy XML; not measured). If they differ, the cache misses and the search reads as before: no wrong result, only lost speed. The issue's live check (search 30 s after start under 5 s) settles it. A turn of 5 makes a tool call wait for up to one turn (about 200 ms plus one read) instead of one read.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live (main session): quit and reopen the desktop app; a search 30 s later takes under 5 s.
