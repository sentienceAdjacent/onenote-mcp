---
title: 'Bring the integration tests up to date after the v0.12.0-rc.1 run'
type: 'chore'
ticket: '64'
created: '2026-12-04'
status: 'done'
route: 'oneshot'
route_source: 'pinned'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: 'dac8e0282c2063b47e29b18540250bf3952b817f'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The v0.12.0-rc.1 integration run (2026-12-04) failed tests that are out of date with the product, not product regressions: P7 expects a protected-section page delete to work without a read grant (backlog 38, AD-21 now refuse it), P4 and L10 read a section's date before it settles, the merge check waits a fixed 2 s and hides why it failed, and the MCP hierarchy read expects the Vault to be the only locked section.

**Approach:** Test code only in `tests/OneNoteMcp.Integration`: P7 expects `ReadNotGranted` and then succeeds once a read grant is saved in the temporary settings; P4, L10 and the merge check take their basis from a shared settled-date helper (the one P8 uses, moved to its own file); the merge check prints the result code before asserting the COM call count; the hierarchy read drops the "only the Vault is locked" assertion and keeps one `sectionLocked` warning per locked section. The cross-notebook `0x8004201F` flake is not addressed.

</frozen-after-approval>

## Implementation Notes

Oneshot: five small, independent test edits named by the ticket; no product code. Live rerun happens in the next sitting.

- New `tests/OneNoteMcp.Integration/SettledDate.cs`: P8's settle loop moved out unchanged (4 s still, 10 s give-up) so PermanentDelete, SoftDelete and MergeSections share it.
- P4 and L10 take their section basis from it; P4/L10/P8/merge do not add a StaleWrite retry (P8 keeps its own).
- Merge: the 2 s sleep is replaced by the settled source date; the result code is printed and named in the call-count assert.
- P7 renamed (`..._APageNeedsAReadGrant_ThenGoesWithADateOnlyBasis_...`): date-only is ReadNotGranted and deletes nothing, then a CLI-style read grant (1 h) in the temp settings lets it through.
- Hierarchy read: the "only the Vault is locked" assert is dropped; one sectionLocked warning per locked section remains.
- Not committed: the run's rules forbid commits.

## Review Triage Log

Quick lens, 1 finding.
- maybe-false (low if true): P7 uses the page's content date read straight after CreateNewPage, two calls later, without settling. Backlog 56 saw late moves on sections only; before backlog 38 the same unsettled page basis passed live. Settled by the next live run of P7. Rejected (low; not changed).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
- `dotnet test tests/OneNoteMcp.Integration` (no env var) -- expected: live tests skip, offline tests pass

**Live rerun (2026-12-04, about 21:08 UTC, Phill present, main at 7d47b75):** P7, P4, L10, both merges and HierarchyReadTools passed (7 of 7, with one move test the filter also matched). P7's page basis read straight after the page was created held, which settles the review finding above. In the same sitting: the move test's APageOut check passed; quick filing passed on its second try (the first failed because the picker was answered before the test's 20 s wait ended); P5 under File > Options and L9 passed. P5-dialog: the export succeeded under the Options dialog, unlike spike 5.1. L9: `ModalDialogOpen` 0x80042030.
