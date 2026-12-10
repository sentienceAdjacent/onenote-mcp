---
title: 'Pre-run checklist: what a run uses up, and the auto-lock timer'
type: 'chore'
ticket: '341'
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
deferred:
  - summary: >-
      The two Passwords option labels quoted in the README are recalled, not read from a live OneNote.
    evidence: |-
      No live OneNote in this build. A look at File > Options > Advanced > Passwords settles it.
    location: >-
      tests/OneNoteMcp.Integration/README.md, section 6
    severity: low (unverified)
---

<intent-contract>

## Intent

**Problem:** The integration pre-run checklist doesn't say that a full run soft-deletes three hand-made items (the MCP Test `Soft delete 5.5 Vault`, L10; `Soft delete 5.5 Locked group`, L7; the `Soft delete 5.5 L3` page, L3), or that OneNote's auto-lock timer re-locks the vaults mid-run. Found in the 2026-12-10 integration run (#341).

**Approach:** Add a "What a full run uses up" list to section 2, the auto-lock setting to section 6, and say that after each Ctrl+Alt+L pause the vaults must be unlocked before the next class starts.

</intent-contract>

## Implementation Notes

Oneshot: a three-place README edit. Checked in `SoftDeleteIntegrationTests.cs` that L10 deletes the vault in MCP Test only (`StartAsync(cloud: false)`), so the cloud vault stays. The option's exact label in OneNote is recalled, not checked against a live OneNote (assumption, for a live look).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: clean.

**Manual checks:**
- The README lists the three used-up items and the auto-lock setting.

## Review Triage Log

### 2026-12-09 — Review pass
- verdicts: 8 findings — high 0, medium 2, low 4, false 0, maybe-false 2
- findings:
  - `[medium]` `[patch]` "A missing item skips" is wrong for L10, which returns and prints a PHILL line — reworded: L3 and L7 skip, L10 passes and prints the line.
  - `[medium]` `[patch]` "Before the next class starts" gives no clear boundary; tests in the same class may skip — now: wait until the paused test finishes, unlock before the next class, and in-between tests may still skip.
  - `[low]` `[patch]` L10 can delete the MCP Test vault before L4's local row runs — added a sentence.
  - `[low]` `[patch]` L7 may not delete the group (refused or partial) — bullet now says whole, in part or not at all.
  - `[low]` `[patch]` Remade items need their setup; L7/L3 bullets lacked notebooks — added notebook, lock/unlock and L3's show-and-type step.
  - `[low]` `[patch]` Section 3 named only L4 for the vault — now names L10's protected half too.
  - `[maybe-false]` `[defer]` Option labels are recalled — needs a live look; added the navigate-away option too, same caveat.
  - `[maybe-false]` `[reject]` Plan says "2026-12-10 run" while created 2026-12-09 — the date is the issue's own wording; fix would only edit the plan.

## Auto Run Result

- **Change:** `tests/OneNoteMcp.Integration/README.md` gains "What a full run uses up" (the three items, their setup, how a missing one shows), the auto-lock and navigate-away settings in section 6, and clearer unlock timing after Ctrl+Alt+L pauses.
- **Review:** quick lens; 6 patched (2 medium, 4 low), 1 deferred (live label check), 1 rejected (date from the issue).
- **Follow-up review recommended:** false (no high, two mediums patched but both doc wording, re-read after patching).
- **Verification:** `dotnet build OneNoteMcp.slnx -warnaserror` clean; `dotnet test tests/OneNoteMcp.Tests` 6912 passed, 4 skipped, 0 failed.
- **Residual risk:** option labels unverified on a live OneNote.
