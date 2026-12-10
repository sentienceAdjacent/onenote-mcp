---
title: 'Soft delete L4 skips, not fails, on a locked vault'
type: 'bugfix'
ticket: '342'
created: '2026-12-09'
status: 'built'
baseline_revision: 'd638670e1b9237ee7772d7ddac4f0cae57f5ee43'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: false
deferred: []
---

<intent-contract>

## Intent

**Problem:** `SoftDeleteIntegrationTests.L4_PageInAnUnlockedProtectedSection_WhereItLands` throws `OneNoteException` 0x8004201B from `CreateNewPage` when the hand-made vault is locked, where its siblings skip with a "PHILL: unlock …" message (#342).

**Approach:** After finding the vault, read its own hierarchy node and skip with an unlock message when `locked` is true, before any page is made.

</intent-contract>

## Implementation Notes

Oneshot: one guard in the test, using the class's existing `SelfOrNullAsync`. The same `locked is "true" or "1"` check the sibling classes use. Not unit-testable (live OneNote only); compiled, not run. A vault that auto-locks between the check and `CreateNewPage` can still throw; the README's auto-lock note (#341) covers that.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: clean.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass.

**Manual checks (live, for Phill):**
- With the vault locked, L4 is reported Skipped with the unlock message.

## Review Triage Log

### 2026-12-09 — Review pass
- verdicts: 3 findings — high 0, medium 0, low 1, false 1, maybe-false 1
- findings:
  - `[maybe-false]` `[patch]` A self-scope read of a locked section might fail, and `SelfOrNullAsync` would then return null and not skip — unknown whether Self scope works on a locked section; patched anyway by reading `locked` from the pages-scope tree `HandMadeAsync` already uses (new `HandMadeLockedAsync`), as the sibling classes do.
  - `[low]` `[reject]` Plan text names #341's README note, which is in a different commit — fix would only edit the plan; both commits are on one branch.
  - `[false]` `[reject]` Plan has no `context:` list — the field is optional and the reviewer worked from the code.

## Auto Run Result

- **Change:** `tests/OneNoteMcp.Integration/SoftDeleteIntegrationTests.cs`: L4 skips with "PHILL: in <notebook>, unlock the password-protected section …" when the hand-made vault reads `locked`, before `CreateNewPage`.
- **Review:** quick lens; 1 patched, 2 rejected.
- **Follow-up review recommended:** false.
- **Verification:** build clean with `-warnaserror`; `dotnet test tests/OneNoteMcp.Tests` 6912 passed, 4 skipped, 0 failed. Integration project compiled, not run.
- **Residual risk:** the skip is checked live only by Phill (vault locked → L4 Skipped). A vault that auto-locks between the check and `CreateNewPage` still throws.
