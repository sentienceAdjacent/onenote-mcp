---
title: 'An unchanged attachment or recording asks for its file path'
type: 'bugfix'
ticket: '49'
created: '2026-12-02'
status: 'built'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '337e5fb5bc2419457eb5f635aac44871e0d3a4c6'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Spike 46 saw `WriteNotGranted` ("names 1 file path(s)") when an attachment or recording box was resent unchanged. A live check through the server (2026-12-02, Run › "Images and files" and "Recording", main at 48) raised no dialog and no refusal for either. The spike's rig wrote without the server's memory of the `pathCache` names its reads return (`IssuedPathCaches`), and read pages straight from OneNote, so every resent temp-copy name looked new.

**Approach:** (Phill, Inbox 2026-12-02: "Small fix".) Give the spike rig the server's memory, filled on each of its reads as `get_page_content` fills it; add a unit test that an attachment and a recording resent exactly as read ask nothing; record the finding in the ticket and the spike findings doc. No server code changes.

</frozen-after-approval>

## Implementation Notes

Oneshot: two test files and two docs, under 100 lines. The rig calls `IssuedPathCaches.Remember` on its direct reads, which is what `GetPageContentUseCase` does on a read (`GetPageContentUseCase.cs:62`); routing the rig's reads through the use case would change its read shape for no gain.

Files: `ContentSurvivalProbes.cs` (rig memory), `UpdatePageContentToolTests.cs` (one theory), the ticket's Notes, the spike findings doc's probe notes. Mutation check: the test fails when the write runs without the memory.

## Review Triage Log

Quick lens, one pass: 0 high, 1 medium, 3 low, 2 false.
- medium, patched: the first test duplicated the attachment test at ~line 1022 and tested no "without memory" side. Now a recording-only theory with both sides; the attachment's twins are named in its comment.
- low, patched: the findings doc claimed a no-memory test for both kinds. Now it names the two tests.
- low, patched: the ticket note didn't name the notebook, didn't record the restore check or the typed-line edit not run live. All three are now in the note.
- low, rejected: the Verify asked for captured XML, but the tests use hand-written XML. The live check measured the real pages, and Phill narrowed the scope to the small fix.
- false: "still counts as new" untested. Existing tests in `PageWriteSecurityTests.cs` cover it, and the ticket note now names them.
- false: rig change bug. The reviewer found none.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass, including `ARecordingResentExactlyAsRead_AsksNothing_OnlyWithTheReadsMemory`
