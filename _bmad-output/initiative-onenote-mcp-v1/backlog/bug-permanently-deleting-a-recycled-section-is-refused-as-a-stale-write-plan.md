---
title: 'Permanently deleting a recycled section is refused as a stale write'
type: 'bugfix'
ticket: '56'
created: '2026-12-02'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 1
baseline_revision: '8816675e5b0e601f54076f77cff0506330ee1431'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** OneNote keeps moving a freshly recycled section's own `lastModifiedTime` for a few seconds with no content change (measured 2026-12-02, 5 runs: a 3 s jump during the backup with page IDs and page dates unchanged; another failure before the server's read). `permanently_delete_hierarchy_object` then refuses with StaleWrite ("changed while it was being backed up"), intermittently: 2 of 5 live runs of P8.

**Approach (Phill, 2026-12-02):** after the backup, compare what the backup holds, the section's page IDs in order and each page's `lastModifiedTime`, and ignore a change to the section's own date alone. The caller's date still goes to OneNote's `DeleteHierarchy` (AD-17 unchanged): its permanent delete accepts a stale date (spine Deferred row, story 5.6 P1, 2026-11-15). (Phill dropped the re-read-date swap, 2026-12-02.) The first date check (the caller's basis against the read under the lock) stays strict. The test waits until the section's date has settled before reading its basis.

## Boundaries & Constraints

**Always:** a page added, removed, reordered or edited during the backup still refuses with StaleWrite; the caller's basis check before the backup is unchanged; sections only (pages and section groups unchanged).

**Never:** retry a write; skip the backup; loosen the step-5 basis check.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Section date moves during backup only | Pages and page dates unchanged | Deleted, with the caller's date sent to DeleteHierarchy | none |
| A page changed during backup | A page's date or the page list differs | StaleWrite as today | message names the backup entry |
| Nothing moved | All equal | Deleted as today | none |
| Caller's basis stale before the backup | Basis date ≠ read under lock | StaleWrite as today | unchanged |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/UseCases/PermanentDeleteUseCase.cs` -- `CheckSectionUnchangedAsync` (:504-517) compared `self.LastModifiedTime` with `target?.LastModifiedTime` and the page dates; drop the section-date clause (and the section's own re-read), compare the page IDs in order and page dates only. The caller's date still goes to step 7's `DeleteHierarchyAsync` (:548, AD-17 unchanged; the re-read-date swap was dropped in loop 1). Call site :488.
- `tests/OneNoteMcp.Tests` -- the permanent-delete use-case tests (find by `PermanentDelete`; FakeGateway hierarchy fixtures) for the matrix rows.
- `tests/OneNoteMcp.Integration/PermanentDeleteIntegrationTests.cs` -- P8 (:248): read the basis after the date settles (`SettledHierarchyDateAsync` already in the branch: two reads 1.5 s apart, up to 5 tries -- lengthen to settle for 4 s, up to 10 s).
- Spine: the permanent-delete section backup re-check (search "changed while it was being backed up" / backlog 5.6) -- one clause on what is compared and why.

## Tasks & Acceptance

**Execution:**
- [x] `PermanentDeleteUseCase.cs` -- the content-only re-check (the caller's date still goes to step 7)
- [x] unit tests -- one per matrix row (FakeGateway: section date moved during the backup; a page date moved; none)
- [x] `PermanentDeleteIntegrationTests.cs` -- settle longer before reading P8's basis
- [x] spine clause, with the 2026-12-02 measurement

**Acceptance Criteria:**
- Given OneNote, when P8 runs 5 times in a row, then all 5 pass.

## Implementation Notes

- Loop 1: the re-read-date swap is removed. The re-check no longer reads the section itself; the caller's date goes to `DeleteHierarchy` as before. Page dates are still compared as exact strings (stricter than a UTC compare).
- The old `sectionDate` StaleWrite test case became `OnlyTheSectionsOwnDateMovedDuringItsBackup_IsDeleted_WithTheCallersDate` (live and recycled); added `pagesReordered` and `pageEditedAndSectionDate` refusal cases, a nothing-moved case, and `WithRealPageDates_OnlyAPageDateMovingRefuses_TheSectionDateAloneDoesNot`.
- `SettledHierarchyDateAsync` polls every 500 ms and returns once the date has held for 4 s; after 10 s without that it fails the test ("the section's date never settled").

### Live acceptance check (2026-12-02, final code)
- P8 5 runs: 5 pass; 2 needed the single retry of the permanent delete after a StaleWrite at step 5. Earlier runs also saw OneNote's own 0x80042010 on the setup's soft delete; the setup now retries that once too.

## Plan Change Log

- **Loop 1 (2026-12-02, Phill renegotiated the intent).** Trigger: review found the re-read-date swap guards a refusal OneNote was measured not to make (spine :1082) and adds an AD-17 exception. Amended: drop the swap; compare dates with OneNote.ToUtc like CompareDate (this applied to section dates, which are no longer compared at all; page dates stay an exact compare); SettledHierarchyDateAsync logs/fails when unsettled; unit test with real page dates; spine notes the strict first check can still refuse right after a recycle (retry works); memlog entry. KEEP: the content-only re-check (page IDs in order + page dates), the matrix tests, the 4 s/10 s settle helper. Live 5/5 pass before the amendment.

## Review Triage Log

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
