---
title: 'A timer test of left-over write records fails now and then in CI'
type: 'bugfix'
ticket: '70'
created: '2026-12-06'
status: 'built'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: []
baseline_revision: '022a49279e353d105f5babc3a2e32740ba9b00ac'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `AnOwnRecordThatCantBeDeleted_IsRetriedOnATimer_WithoutAnotherWrite_AndStopsBlocking` failed once in CI at `Assert.False(File.Exists(path))` (PendingWritesTests.cs:414), right after `processB.BlockedFor()` had returned null.

**Approach:** Name the cause, fix the product if it clears the blocking state before the delete, otherwise fix the test; prove it with 200 runs of the test in a row.

</frozen-after-approval>

## Cause

Not a product race. Another process sees a record as blocking only while its file is there and reads as fresh; `PendingWrites.Remove` (src/OneNoteMcp.Core/Writes/PendingWrites.cs, `Remove`/`Forget`) only forgets a record after `TryDelete` succeeded, and nothing else clears a blocking state.

The test's own clock does it. `TwoClocks` (PendingWritesTests.cs:16-19) fixes UTC at 2026-11-28 12:00, but a record made by `Begin()` gets its last-write time from the real file system. When the record can't be read for a moment (a scanner or the indexer holding it), `Remaining(path)` falls back to the file's last-write time (PendingWrites.cs, the `LastWriteUtc` branch): measured against the fake clock that time is days in the future, so by design it doesn't block (the rule `ACorruptRecordWithAFutureLastWrite_DoesntBlock_AndIsDeleted` tests), and its delete fails under the same handle. `BlockedFor()` is then null while the file is still there, and line 414 fails. With the real clock in production the same unreadable record counts from a last-write of about now and blocks, as it should.

Verified 2026-12-06 with a throw-away test (since removed): with a record held open `FileShare.None`, `processB.BlockedFor()` returned null and `File.Exists` was true. Inferred, not observed: which outside process held the file on the CI runner. A second path the CI log can't rule out: a delete that succeeded while another handle had the file open with delete sharing leaves it delete-pending, still listed, unreadable and possibly undatable, so it also doesn't block and still exists for a moment. Both are an outside handle on the file, both are transient, and the test change covers both; neither is a product race.

## Implementation Notes

Oneshot: a two-line test change. The test waits until the file is gone (only the timed retry can do that), then checks that it no longer blocks, which is deterministic once the file is gone.

## Review Triage Log

Quick review, pass 1: high 0, medium 0, low 1, false 2, maybe-false 1.
- maybe-false (deferred): lines 147, 160 and 409 can hit the same outside-handle case. Would be medium flakiness; settled only by a CI failure there. Entry in deferred-work.md.
- low (patched): plan and test comment stated the fake-clock path as the only cause; a delete-pending file is a second possible path. Both now named.
- false: "CI half of the 200-run criterion not covered": CI runs belong to the PR, which this build doesn't open (no outward action); the local half is recorded below.
- false: "no results recorded": recorded below once the runs finished.

## Results (2026-12-06)

- 200 runs in a row of the test, local, `--no-build`: pass=200 fail=0.
- `dotnet build OneNoteMcp.slnx -warnaserror`: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests`: 5975 passed, 4 skipped, 0 failed.

## Verification

**Commands:**
- `dotnet test tests/OneNoteMcp.Tests --filter FullyQualifiedName~AnOwnRecordThatCantBeDeleted_IsRetriedOnATimer` 200 times in a row -- expected: 200 passes
- `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests` -- expected: clean build, all pass
