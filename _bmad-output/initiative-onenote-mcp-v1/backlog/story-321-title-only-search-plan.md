---
title: 'Title-only search in find_pages'
type: 'feature'
ticket: '321'
created: '2026-12-09'
status: 'built'
baseline_revision: '469f0c6d2f31759a517298c9fc6d652507343bb3'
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

**Problem:** "Find my Trip plan page" runs a full-text `find_pages`, which reads the text of every page whose title lacks a term; on a cold cache that is tens of seconds over a large notebook set (GitHub #321).

**Approach:** Add `titleOnly: true` (default false) to `find_pages`. It lists pages from the hierarchy (`GetHierarchy` of the start node at pages scope) and keeps the pages whose `name` holds every query term, ignoring case; it reads no page text and doesn't touch the page-text cache. Everything else stays as today: the start rule, recycle-bin removal, protected sections withheld (AD-21), pruning to the matches and their parents (#310), `meta.filtered` with `noMatch` for the rest, `possiblyIncomplete: true`. The guide uses it first when the user names a page, then falls back to a full search when it finds nothing.

</frozen-after-approval>

## Implementation Notes

Oneshot: about 60 lines of code plus tests and a few doc lines. Implemented directly in the delegated build session; not hitl, CI only.

- `FindPagesUseCase`: new `ExecuteAsync(..., titleOnly, ct)` overload (the old one passes false). Title only lists with `GetHierarchy(start, Pages)`, so a captured hierarchy fixture drives the tests; a page whose name lacks a term is `noMatch` with no read; no `SearchCache` meta/log line, and no cache trim, lookup, add or drop.
- `FindPagesTool`: `titleOnly` argument (default false); description kept under the 600-char cap (#320) by shortening the XML sentence while keeping the wording `LiveRunWordingTests` pins.
- Contract snapshot (`tool-contract.json`) and `McpSdkBindingTests` (107 properties; the argument list in the unknown-name error) updated.
- Guide: the find_pages row and step 2 of "Find a page by title" in `plugin/skills/guide/SKILL.md`; `guide-plugin` regenerated with `scripts/pack-guide.ps1 -Plugin` (its plugin.json change was line endings only and was reverted).
- README find_pages row; spine AD-12 "Title only (#321)" bullet.
- Tests: SearchToolTests (captured notebook-Pages fixture: case-insensitive, bin page with the same title removed, no search or reads; body text never matches; fromRoot and the start rule; cache untouched), ProtectedSectionToolTests (withheld without a grant, matched with one, no reads).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Review Triage Log

Pass 1 (quick lens): 5 findings. high 0, medium 0, low 5, false 0.

| # | Finding | Verdict | Route | Evidence / action |
|---|---------|---------|-------|-------------------|
| 1 | Title only still trims the cache and drops protected entries, unlogged | low | patch | Real: `Trim` and `Remove` ran before the `titleOnly` check. Now skipped under title only; a later full search does both. |
| 2 | Guide's tool table row still says full-text only | low | patch | Real; row now names `titleOnly`. |
| 3 | Description's first sentence states the text rule without saying title only overrides it | low | patch | "matches titles only instead". |
| 4 | Cache test started empty, so it couldn't catch #1 | low | patch | Now seeds the cache with a full search first and checks count and reads after two title-only calls. |
| 5 | FromRoot test didn't show no COM call on the start-rule error | low | patch | Error call first, then `Assert.Empty(HierarchyCalls)`. |
