---
title: 'Fill the search cache in the background when the server starts'
type: 'feature'
ticket: '317'
created: '2026-12-08'
status: 'built'
baseline_revision: '6172ca3f7c30579cb718a38470df29f32355c935'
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

**Problem:** The first `find_pages` after a server start reads every candidate page's text (about 47–49 s for 1,175 pages, measured 2026-12-08). The desktop app starts fresh server processes often, so users hit this regularly (GitHub #317).

**Approach:** After startup, fill `PageTextCache` in the background, one page read per STA turn, pausing whenever a tool call is running. A search that arrives before the fill ends uses what is cached and reads the rest, as today. Memory only; a setting turns it off; one log line when it ends (pages, ms).

## Boundaries & Constraints

**Always:** pages in protected sections are never read or cached by the fill (AD-12, AD-21: skipped whether granted or not); the fill never pushes the cache past `search.cacheMaxMB` and never evicts anything (it stops when the next page would not fit); `cacheMaxMB: 0` means no fill; keys are the `lastModifiedTime` that `FindPages` with unindexed pages gives, the same XML `find_pages` reads; any OneNote error other than a deleted page ends the fill quietly (logged); the fill never starts OneNote (it runs only when an `ONENOTE.EXE` with a window is running).

**Never:** nothing on disk; no fill in a process whose connection is the permission form's (`ConnectionRole.Answerer`); no fill when the client never initializes; no change to search results or the tool contract; no retry loops.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Fill | 3 pages, cache empty | each page read once; later search makes no reads | — |
| Tool call during fill | a tool call enters while a page read runs | the fill issues no further read until the call ends | — |
| Protected section | a page in an encrypted section, granted or not | never read, never cached | — |
| Cap | pages larger in total than cacheMaxMB | fill stops at the first page that would not fit; no eviction | outcome `full` |
| Off | `search.fillCacheAtStart: false`, or cacheMaxMB 0 | no gateway call | outcome `off` |
| Already cached / recycle bin / no time | — | skipped, not read | — |
| Page gone | read gives ObjectNotFound | skipped, fill goes on | — |
| Other error | ComBusy, Timeout, … | fill ends | outcome `failed`, error code logged |
| Bad setting | `fillCacheAtStart: "yes"` | file SettingsInvalid, defaults used | per AD-10 |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/UseCases/PageTextCache.cs` -- the LRU; add a non-promoting `Contains(id, time)`.
- `src/OneNoteMcp.Core/UseCases/FindPagesUseCase.cs` -- reference for page selection, protected rules, `TextOf`; unchanged.
- `src/OneNoteMcp.Core/UseCases/SearchResults.cs` -- `Pages(xml, method)` parses the search XML.
- `src/OneNoteMcp.Core/Access/ReadAccess.cs` -- `CheckSearchScopeAsync("")` gives `BroadAccess.IsProtected`, never prompts.
- `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs`, `SettingsStore.cs` -- `SearchSettings`, `ReadSearch`.
- `src/OneNoteMcp.Server/ToolRunner.cs` -- every tool call passes `RunAsync`; mark it active there.
- `src/OneNoteMcp.Server/ServerSetup.cs`, `Program.cs` -- singletons; hosted services added only by `Program` (like `AddUpdateCheck`).
- `src/OneNoteMcp.Server/Grants/GrantPrompts.cs` -- `RoleOf(McpServer)`; null `ClientInfo` = not initialized.
- `src/OneNoteMcp.Com/IProcessProbe.cs` -- `IsOneNoteRunning`, `HasOneNoteWindow`.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/UseCases/ToolActivity.cs` (new) -- counts tool calls in flight; `Enter()` returns a disposable; `WaitIdleAsync(ct)`.
- [x] `src/OneNoteMcp.Core/UseCases/PageTextCacheFill.cs` (new) -- the fill and its result record.
- [x] `PageTextCache.cs` -- `Contains`.
- [x] `SettingsSnapshot.cs`, `SettingsStore.cs` -- `search.fillCacheAtStart` (bool, default true).
- [x] `ToolRunner.cs`, `ServerSetup.cs` -- `ToolActivity` singleton held across `run`; `PageTextCacheFill` singleton; `AddPageTextCacheFill()`.
- [x] `src/OneNoteMcp.Server/Search/PageTextCacheFillService.cs` (new), `Program.cs` -- the hosted service: wait for initialize (up to 60 s), skip the form's connection, skip when OneNote isn't running with a window, run the fill, log one line.
- [x] Tests: `PageTextCacheFillTests` (matrix rows), `SettingsStoreTests` (setting), service decision tests.
- [x] Docs: README settings and limits; spine AD-10 shape/range and AD-12 bullet; site features-and-limits sentence.

**Acceptance Criteria:**
- Given a running fill, when a tool call starts, then the fill makes at most the one read already sent before the call's own gateway calls run.
- Given a fill that finished, when `find_pages` runs over the same pages, then it makes no page reads.

## Implementation Notes

- Implemented directly in the delegated build session (no further subagent); checkpoint 1 ran unattended, as the team lead's task asked (not hitl, stop at built).
- Wait for the client: `FormConnection.Decided`, which `GrantPrompts.RoleOf` sets at the client's first tools/list or tool call, not at initialize itself. Clients list tools right after initialize, so this is the earliest point the role is known without reaching for the SDK's `McpServer` from DI. No role within 60 s: `noClient`, no fill.
- Listing query is the fixed term `a` (`PageTextCacheFill.ListingQuery`): with unindexed pages OneNote returns every page whatever the query (spike 2.2). An empty query was avoided because it was never measured.
- `PageTextCache.Contains` (non-promoting check) and `TryAddWithinCap` (add only if it fits, never evicts, one lock); `ToolActivity.Started` counts tool calls started, so text read while a call started is not cached.
- `search{}` is re-read before each page read (`SettingsStore.Read` re-reads settings.json: about one small file read per page).
- `PageTextCacheFillService.RunOnceAsync`/`SkipReasonAsync` are public: the Server assembly has no InternalsVisibleTo for the tests.
- Docs: README (limits bullet and settings section), site features-and-limits, spine AD-10 shape/range and AD-12 "Fill at startup" bullet, memlog entry. The guide copies say nothing about the cache's internals, so they are unchanged. find_pages' description is unchanged.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens): 7 findings plus 1 test note. high 0, medium 1, low 4, false 0, rejected 2.

| # | Finding | Verdict | Route | Evidence / action |
|---|---------|---------|-------|-------------------|
| 1 | Size check then `Set` under two locks: a concurrent `find_pages` can make the fill evict | low | patch | Real: the post-read code runs while a call may run. Added `PageTextCache.TryAddWithinCap` (check and add under one lock, never trims). |
| 2 | Cap read once; a cap lowered or set to 0 mid-fill is ignored | low | patch | Real until the next search trims. `search{}` re-read before each page read; test `CacheTurnedOffDuringTheFill_StopsBeforeTheNextRead`. |
| 3 | A write during the fill's in-flight read: the fill caches pre-write text after the write dropped the entry; time may not advance (spike 1) | medium | patch | Real. `ToolActivity.Started` compared around the read; text discarded when a call started. The yield test now asserts "a" isn't cached. |
| 4 | Fill yields only to its own process's tool calls | low | patch | True by design (one process can't see another's calls; another process's call waits at most one COM call per call). Spine, README and `ToolActivity` doc now say "this process". |
| 5 | Preamble (protection check, listing) is more than one call | false | reject | Accepted in Design Notes; spine bullet now says those two count as one each. |
| 6 | Waits for tools/list or a call, not initialize | low | patch | Real wording gap. Recorded in Implementation Notes; spine and README say "listed or called tools" / "once Claude has connected". |
| 7 | Plan checkboxes and notes not updated | low | reject | Done at step 5 by design (this edit). |
| T | Protected test asserted `TryGet` at a time that never matches | low | patch | Now `Contains` at the vault page's real time, plus the open page cached. |

## Design Notes

The listing uses `FindPages("", "<fixed term>", includeUnindexed: true)`: spike 2.2 found it returns every page unfiltered, and its `lastModifiedTime` is the one `find_pages` keys on, so no hierarchy/search time mismatch can make the fill useless. The single listing call and the protection check run like one gateway call each, so a tool call arriving then waits for them; after that, it waits at most one page read.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live (main session): start the desktop app, wait about a minute, the first search takes under 2 s.
