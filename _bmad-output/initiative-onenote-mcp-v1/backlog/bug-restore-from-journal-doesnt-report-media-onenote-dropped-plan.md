---
title: "restore_from_journal doesn't report a recording OneNote accepted but dropped"
type: 'bugfix'
ticket: '35'
created: '2026-11-29'
status: 'built'
baseline_revision: '6f65674cbd7a10f8858233f028fc8826b7f0c2b6'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: false
context: []
warnings: []
deferred: []
---

<intent-contract>

## Intent

**Problem:** `restore_from_journal` never re-reads the page it made, so an image, attachment or recording that OneNote accepts and then drops is reported as `ok` with no `binaryMissing`.

**Approach:** After a content write that succeeds, in the pipeline's step between 7 and 8 and under the lock, re-read the new page (piBasic) and compare its counts of `one:Image`, `one:InsertedFile` and `one:MediaFile` with those in the XML finally sent. A shortfall is added to `binaryMissing`, counts by kind only. Never a second write; a re-read that fails is `readBackFailed`, and the restore stands. No change to which files restore sends.

</intent-contract>

## Implementation Notes

- Oneshot: estimated at about 100 lines of product code in two files; it came to about 150 with comments, in a pattern the codebase already has.
- Red first (2026-11-29, with only the constructor's delay parameter added): 14 of the 72 `RestoreFromJournalToolTests` cases failed (56 existing, 16 new): all of the new ones but two that hold either way (nothing sent isn't re-read; refused files aren't counted again when the image is kept). With the build, 72 of 72 passed (74 after the review's two added cases, 75 after the last fixes, Plan Change Log), after correcting one new test's own expectation (unreadable XML is `InvalidXml`, not `Internal`).
- Choices, put to Phill and kept as built (Phill, 2026-11-29):
  1. **`binaryMissing`, with a sentence of its own**, not a new warning code: the ticket's acceptance names it, and a caller needs one count per kind. Case against: `binaryMissing` so far meant what is known not to have been sent; a re-read is an observation that can be early, and one code mixes certain with probable. The sentence and the advice separate them.
  2. **Protected section: checked and counted as elsewhere.** Case against: a caller with only the write grant learns a count about a page it can't read, whose binaries it didn't send itself (unlike `imageLost`). `binaryMissing` already tells it counts of that page.
  3. **One more read 2 s later on a shortfall**, against a false warning. Case against: 2 s is not measured, it holds the write lock, and a slower page still gives a false warning (the advice says to look first).
  4. **Ink isn't checked.** Case against: dropped ink is still silent.
  5. **A failed re-read is `readBackFailed`**, as after a page write. Case against: a caller that treats it as a failure might restore again; its userAction says not to.
- Cost: one GetPageContent (piBasic) under the lock when something was sent, two plus 2 s on a shortfall. A read that times out abandons an STA thread, as any read does (AD-3).
- A client cancel or the deadline during the first re-read gives `ok` with `readBackFailed` (the page is written), as after a page write. During the 2 s wait or the second re-read it gives `ok` with the first re-read's counts in `binaryMissing`, saying the second didn't complete. During the content write it is an error with `outcomeUnknown`, as before.
- Also fixed, as asked with the build (nits the Fable review left on backlog 34): this ticket's wording of where `CallAsync` is, and the `delete_page_content` description ("doesn't hold" instead of "can lack" a recording's audio). `RestoreAttachmentProbe`'s text and output name the new case (compiled, not run).

## Plan Change Log

- 2026-11-29, after the Fable review and the first live restore (Phill, Inbox, relayed by the main session): the five choices stay; AD-18's list, AD-21's and AD-8's wording, this plan's cancel sentence and test counts, the ticket's line range and the guide's advice corrected; the `binaryMissing` message says when the second re-read didn't complete, and a test shows the wait gets the call's token and stops. Red first: 5 of 75 failed (four for the message; the fifth, the wait's, for its message too). The wait's test also fails with `CancellationToken.None` passed instead. 75 pass. Merged `origin/main`. Backlog 34's live-check record corrected, the live restore recorded, backlog 36 filed.
- 2026-11-30 UTC, live recheck (build `ef5d559` over stdio by script, one page, one recording): a restore (about 02:07 UTC, 481 ms) kept the recording, same bytes and `MediaIndex` count; `binaryMissing` named only the .wav (1 media), left out before sending (OneNote's cache folder, backlog 36). No false warning, so the re-read ran and found the recording complete; the 2 s recheck didn't run. Not seen live: a shortfall. The edit before it, to the Outline holding the recording, returned a `readBackDiffers` for `quickStyleIndex` on the "Audio recording started" line, whose index OneNote changed from 1 to 0 (one read; cosmetic). On 2026-11-30 at 02:11 UTC Phill opened the restored page (the hierarchy showed it as the page being viewed) and its recording played for the 4 seconds he had recorded; it was of silence, so only that it plays for the right length is known, not its sound (one sample). The original page's recording was not played. Spine Deferred rows closed: the live exclusion check in "`one:MediaFile@pathCache` in the hash"; narrowed: "Whether OneNote keeps a recording that `restore_from_journal` sends, and whether it plays".

## Review Triage Log

### 2026-11-29 — Review pass
- verdicts: 7 findings — high 0, medium 1, low 5, false 1, maybe-false 0
- findings:
  - `[false]` `[reject]` the live sitting in `Verify:` hasn't happened — by design: the build stops at built and the Deferred row keeps it open.
  - `[medium]` `[patch]` a second re-read that throws anything but a OneNote error or a cancel lost the first read's counts — confirmed in `AfterCallAsync` (the pipeline's catch-all rebuilds from the first warnings). It now keeps them whatever stops the second read; two cases added, the unmapped exception one failing before.
  - `[low]` `[patch]` `RestoreAttachmentProbe`'s description and output couldn't tell "took and dropped" from "never sent" — both name it now.
  - `[low]` `[patch]` the `delete_page_content` wording wasn't disclosed — it was asked for with the build; Implementation Notes say so.
  - `[low]` `[patch]` the tool description and README read as if every restore re-reads — now conditional.
  - `[low]` `[patch]` the tool description omitted ink — added.
  - `[low]` `[patch]` the memlog's `updated` wasn't bumped — bumped.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Auto Run Result

- **Summary:** after a restore's content write, the new page is re-read and the images, attachments and media files it lacks of those sent are added to `binaryMissing`, counts by kind. Nothing is written because of it; a failed re-read is `readBackFailed`.
- **Files:** `RestoreFromJournalUseCase.cs` (the re-read, the warning); `RestoredPage.cs` (counts); `ToolWarnings.cs`, `RestoreFromJournalTool.cs`, `DeletePageContentTool.cs` (text); `RestoreFromJournalToolTests.cs`; `RestoreAttachmentProbe.cs` (text and output, not run); spine, memlog, ticket 35's wording, the guide, the README.
- **Review:** quick lens, 7 findings: patched 1 medium and 5 low, rejected 1 (the sitting hasn't happened, by design), deferred 0. `followup_review_recommended` is false by the workflow's count. A Fable review followed (Plan Change Log).
- **Verification:** `dotnet build OneNoteMcp.slnx -warnaserror`: 0 warnings, 0 errors. `dotnet test tests/OneNoteMcp.Tests`: Failed 0, Passed 4409, Skipped 3, Total 4412 (2026-11-29, final tree).
- **Remaining:** none of the ticket's `Verify:`. A recording was kept live and played for its length (2026-11-30, Plan Change Log; silence, one sample); its sound isn't checked, and a shortfall on the re-read hasn't been seen live.
- **Residual risk:** whether a page reads back complete right after the write was seen twice, once for an attachment and once for a recording; a slow page could still give a false warning after 2 s.
