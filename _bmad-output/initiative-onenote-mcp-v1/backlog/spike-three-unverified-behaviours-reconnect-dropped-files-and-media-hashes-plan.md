---
title: 'Three unverified behaviours: a forced reconnect, dropped files and media hashes'
type: 'chore'
ticket: '24'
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

**Problem:** Backlog 24 asks three questions that need a live OneNote: whether a reconnect ever starts a hidden `-Embedding` OneNote (D82), whether a file dropped on a page has an `objectID` (D183), and whether a `one:MediaFile`'s `pathCache` moves its hash (D184).

**Approach:** A findings doc beside the ticket from the 2026-11-28 sitting, status draft, with one observed result per question, the Deferred rows and memlog lines it proposes, and a draft of the follow-up ticket it recommends. No code, spine, memlog or ticket edits.

</frozen-after-approval>

## Implementation Notes

- The deliverable is `spike-three-unverified-behaviours-reconnect-dropped-files-and-media-hashes-findings.md`. The sitting also covered backlog 29; its wording is there.
- The facts came from the sitting record; nothing was measured while writing.
- Not met yet, by design: the ticket's dated memlog line per answer. The proposed lines are in the doc and go in after backlog 31's branch merges.
- The follow-up bug (`MediaFile pathCache`) is filed as backlog 34 (Phill, 2026-11-28).

## Review Triage Log

The Fable review of the findings docs, run by the main session, raised five items over the two docs; Phill chose to fix all five (2026-11-28), and they are fixed.
