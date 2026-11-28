---
title: 'The "OneNote is closing" check ignores crashed instances'
type: 'chore'
ticket: '29'
created: '2026-11-28'
status: built
route: 'oneshot'
route_source: 'auto'
review: 'none'
review_source: 'task'
lenses_ran: []
review_loop_iteration: 0
baseline_revision: 'a7570c9155ca5df2e4c0c8656246b786c2875bba'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Backlog 29 asks which process COM binds to while a crashed instance's window is present, and only then whether to filter crashed (WER) instances out of the check.

**Approach:** The ticket's own branch "if not, the spine records why" was taken: Phill chose on 2026-11-28 to record the crash part as not measurable, so no filter is added. This plan records that; the AD-3 wording that says why is proposed in spike 24's findings doc. No code, and no spine edit yet.

</frozen-after-approval>

2026-11-28: Phill's decisions (Inbox) widened this after the Intent was written: the branch also edits the spine (AD-3 and its Deferred row).

## Implementation Notes

- A crash with a WER window was not produced (it can't be, safely). No unit tests and no code change.
- Failing open stays, as the ticket's boundary says.
- The spine half of the branch is done: Phill accepted on 2026-11-28 that the crash part is not measurable today, and AD-3 and the Deferred row say why no filter is added. Applied after backlog 31 merged.
- Spine Deferred rows closed: none. "The no-window check with two `ONENOTE.EXE` processes" has its crash part recorded as not measurable; the closing-instance part stays open.
- Out of this branch and still open: an old OneNote still closing beside a new one with a window.

## Review Triage Log

No review lens ran on this plan. A Fable review agent reviewed the findings docs, where the wording is; its items are fixed there.
