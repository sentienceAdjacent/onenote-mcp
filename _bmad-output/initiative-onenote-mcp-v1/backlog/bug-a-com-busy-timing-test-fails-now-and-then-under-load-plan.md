---
title: 'A COM busy-timing test fails now and then under load'
type: 'bugfix'
ticket: '73'
created: '2026-12-09'
status: 'built'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'auto'
lenses_ran: ['quick']
review_loop_iteration: 0
context: []
baseline_revision: 'd638670e1b9237ee7772d7ddac4f0cae57f5ee43'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `ComGatewayLifecycleTests.Busy_StopsBeforeTheDeadline_WithComBusy_AndNeverPoisons` failed twice on 2026-12-06 during full local unit runs on a loaded machine; it passes alone and in CI (GitHub issue #271, backlog 73).

**Approach:** Find the timing assumption and make the test deterministic (a fake clock or a wider, justified margin), as for #263. Verify: 50 runs in a row under a parallel full unit run, and the test still fails if the busy path doesn't stop before the deadline.

</frozen-after-approval>

## Note on the ticket

`bmad-build-auto` could not resolve the ticket (it lives only on GitHub Issues, not in the tree's `tickets.toml`), so this build follows the workflow by hand: this plan, TDD, a quick review, stop at `built`.

## Cause

Two layers, both timing.

1. **The test.** It asserted `stopwatch.Elapsed < 600 ms` around the whole call (activation plus every busy retry). The busy path is designed to stop at about 350 ms (backoffs of 50, 100 and 200 ms), but each backoff wake and each continuation runs on the thread pool. A loaded machine, or a starved pool in a full parallel unit run, wakes them late, so the wall clock passes 600 ms while the gateway did what it should. Reproduced with a throw-away probe (removed) that flooded the thread pool for 700 ms after the second busy reply: elapsed 698-926 ms, 5 of 5 over the bound.
2. **The product.** The deadline was checked only before each backoff wait, not after it. When the wait woke past the deadline, the next attempt was still sent, and `AwaitAsync` then timed out at once: the same probe, flooding during the wait, returned `Timeout` "did not return within 0.6 s; the connection to OneNote was reset" in 1 of 5 runs, breaking AD-3's "busy never poisons a worker".

Plain 50-run loops of the test alone under load, and 12 full unit runs four at a time, did not reproduce the original failure (2026-12-09), so which of the two failed on 2026-12-06 is inferred, not observed; the issue recorded no failure text.

## Implementation Notes

- `ComGateway.AttemptAsync` checks the deadline again after the backoff wait and stops with ComBusy when less than that backoff is left (the margin the check before the wait promised). No change on a machine that wakes on time.
- Test seam `ComGateway.BackoffDelay` (internal, defaults to `Task.Delay`).
- New test `Busy_ABackoffThatWakesPastTheDeadline_StopsWithComBusy_WithoutAnotherAttempt`: the backoff wakes 700 ms late; it must stop with ComBusy without another attempt and without poisoning. Red before the fix (2 calls), green after.
- The flaky test drops its wall-clock bound and keeps the outcome checks (ComBusy, not Timeout; no worker poisoned; same worker after). Mutation check: with the deadline stop removed it fails 5 of 5 with `Expected: ComBusy, Actual: Timeout`.

## Review Triage Log

Quick review, pass 1: high 0, medium 1, low 3.
- medium (deferred): an attempt can still go out with only one backoff left; the poison path is narrowed, not closed. Entry in deferred-work.md.
- low (deferred, same entry): deadlines use DateTime.UtcNow, not a monotonic clock (pre-existing).
- low (rejected): "no test covers the poison path": the fake rejects instantly; a blocking fake would test a real hang, which already poisons by design (the Hang tests).
- low (rejected): "restore a generous wall-clock bound": any wall-clock bound is the flake this ticket removes; the ComBusy check already fails when the busy path doesn't stop before the deadline (mutation check above).

## Results (2026-12-09)

- Both busy tests, 50 runs in a row while three full parallel unit runs loaded the machine: 50 of 50 passed; the three load runs: 6917 total, 0 failed each.
- Starvation probe after the fix: ComBusy 10 of 10, no Timeout.
- `dotnet build OneNoteMcp.slnx -warnaserror`: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests`: 6913 passed, 4 skipped, 0 failed.
- Seen in passing, not this ticket: `JournalGuardTests.ALongCommand_IsDecidedQuickly` (both cases) failed in 3 of 12 full unit runs run four at a time.

## Verification

**Commands:**
- the two `Busy_` deadline tests in `ComGatewayLifecycleTests` 50 times in a row during a parallel full unit run -- expected: 50 passes
- `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests` -- expected: clean build, all pass
