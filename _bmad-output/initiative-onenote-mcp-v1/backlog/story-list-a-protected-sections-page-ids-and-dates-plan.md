---
title: "List a protected section's page IDs and dates without a read grant"
type: 'feature'
ticket: '38'
created: '2026-12-03'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: 'e7d2c61e507a194d2069e4dca7dc3cdf357048c0'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md', '{project-root}/_bmad-output/initiative-onenote-mcp-v1/backlog/spike-a-protected-page-s-date-without-a-read-grant-findings.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Without a read grant nothing lists a protected section's pages, so a caller with only the write grant can't find a page to write to. Listing IDs makes a blind permanent delete possible, which today needs only the notebook's write and permanent-delete grants.

**Approach:** Per Phill's decisions (2026-12-01, spike findings decisions 1 and 3): list, for an unlocked protected section without a read grant, each page's ID and date and nothing else; and make a permanent delete of a page in a protected section need the section's read grant, held at the call's start, never prompted for.

## Boundaries & Constraints

**Always:** no title, text, level or other attribute of a page in the list; a locked section lists nothing; both halves ship together; the read-grant check of a permanent delete in step 1 and again under the lock, never a dialog; a date-only basis without a read grant stays accepted; large results through AD-20.

**Never:** changing the read grants that reorder, a move's `position`, `set_page_level` and `create_page` with `parentPageId` need; `get_windows`; a protected page's ID in any other result that hides it today.

## I/O & Edge-Case Matrix

| Scenario | State | Expected |
|---|---|---|
| Unlocked protected section, no read grant | 3 pages | 3 entries: ID and date only |
| With a read grant | | the list works the same (or the caller reads the hierarchy as today) |
| Locked section | | empty list, `SectionLocked`-style note, no IDs |
| Not protected | | refused `InvalidArgument`, userAction: use get_hierarchy |
| Permanent delete, protected page, no read grant | permanent-delete grant stored | refused, `ReadNotGranted`, no dialog |
| Permanent delete, protected page, read grant | | as today |
| Read grant given during the call | | doesn't count (held at the call's start) |

## Decisions (Phill, Inbox, 2026-12-03)

- Q1: a new tool `list_protected_pages(sectionId)`, called explicitly; it returns each page's ID and date only (AD-14: a contract addition).
- Q2: the date is the hierarchy's `lastModifiedTime` (no page read); the description says a write basis built from it may meet a spurious `StaleWrite` (AD-17).
- Q3: sorted by ID, not OneNote's order.
- Q4: no page levels.
- Q5: sections protected by path are included, same rules as encrypted ones.
- Q6: the permanent delete checks the read grant held at the call's start, in step 1 before the permanent-delete grant short-cut and again under the lock, never asking; its userAction says to get the read grant (get_page_content on the page asks for it).

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/UseCases/GetHierarchyUseCase.cs` :42-65 -- the three hiding paths; `ReadAccess.CheckBroad` (`Access/ReadAccess.cs` :288-324) puts ungranted sections in `withheld`; `SearchResultFilter.RemovePagesInSections` (`Xml/SearchResultFilter.cs` :61-67) cuts pages whole.
- `ReadAccess.HoldsReadGrant` :233-242 / `HoldsReadGrantGivenBy` :252-256 -- "held at the call's start" (grant at or before `callStart`, or an open `once` window).
- `src/OneNoteMcp.Core/UseCases/PermanentDeleteUseCase.cs` -- `AuthorizeAsync` :219-306: read grant computed :257, but a stored permanent-delete grant returns at :277-280 without it (the gap); `ProtectedNoConfirmationUserAction` :145-149 and `PermanentDeleteNotGranted` :284-289 become unreachable for such a page; `ReadAsync` :345-348 re-checks under the lock; `RecheckGrants` :525-539.
- `src/OneNoteMcp.Core/UseCases/SoftDeleteUseCase.cs` :46-47 -- `ProtectedPageUserAction` must mention the read grant.
- Page attributes in hierarchy XML: `ID`, `name`, `dateTime`, `lastModifiedTime`, `pageLevel`, `isCurrentlyViewed`, `isCollapsed`, … (fixture `tests/OneNoteMcp.Tests/Fixtures/mcp-test/search/findpages-fixture.xml`; XSD :44).
- `src/OneNoteMcp.Core/LargeResults/ResultDelivery.cs` :25-60 -- AD-20 spill; header lists can be moved out (`DeliveryOutcome.MovedLists`).
- Tool docs: `PermanentlyDeleteHierarchyObjectTool.cs` :33; README; `plugin/skills/guide/SKILL.md`.
- Spine: AD-4, AD-6, AD-7, AD-9, AD-14, AD-17, AD-21 (Page dates, Deletes) -- the sentences that say what was built (Fable review, Phill's approval).
- Tests: `ProtectedSectionToolTests.cs` (:359, :383), `ProtectedByPathTests.cs`, `ProtectedSectionKit.cs` helper, `PermanentDelete*` tests.

## Tasks & Acceptance

**Execution:**
- [x] The list, in the form chosen in Q1, with Q2's date, Q3's order.
- [x] `PermanentDeleteUseCase.cs` -- read grant required for a page in a protected section, before the permanent-delete grant short-cut, and under the lock.
- [x] `SoftDeleteUseCase.cs` userAction; permanent delete's tool description.
- [x] Tool contract snapshot (AD-14) if Q1 adds a tool or field; README, `SKILL.md`.
- [x] Spine sentences (Fable review, Phill's approval). Text written and memlog entry added; Fable review and Phill's approval not yet done.
- [x] Tests -- every matrix row; that no title, text or other attribute appears; protected-by-path per Q5.

**Acceptance Criteria:**
- Given the matrix, when the unit tests run, then each row behaves as listed.
- Given a throwaway protected section, with Phill watching, when the list runs without a read grant, then only IDs and dates come back, and a permanent delete there is refused without the read grant.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass


## Review Triage Log

### Pass 1 (quick lens, 2026-12-03): medium 1, spine 2, false 1, low-rejected 1

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | page-writes.md recipe 5 still says protected pages aren't listed | medium | patch | :105, the guide SKILL.md sends agents there. |
| 2 | Spine AD-21 Writes says "nothing returns the page's date" then adds the list's date | low | spine | Sent to Phill with Fable's findings. |
| 3 | Spine rewritten as built before review | false | reject | The Fable review ran on it (2026-12-03); Phill approves before commit. |
| 4 | Live check not run | false | reject | The hitl step after review. |
| 5 | Ticket 40's file says "once backlog 38 is built" | low | reject | A build never writes another ticket's file; 40's plan will read the current spine. |

## Live check (Phill, 2026-12-03)

Dev build of this branch; throwaway notebook; no read grant held for the sections used; no permanent-delete grant stored.
- Locked protected section: `pageDates` empty, `sectionLocked` warning.
- Section that isn't protected: refused `InvalidArgument`, userAction points to get_hierarchy.
- Unlocked protected section (Phill unlocked it in OneNote): 4 entries, each only `pageId` and `lastModifiedTime`, sorted by ID; no warnings.
- Permanent delete of one of those pages: refused `ReadNotGranted`, "Nothing was deleted", no dialog; the list still had 4 pages afterwards.
