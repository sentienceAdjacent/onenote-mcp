---
title: "A recording's Outline changes its hash on every read"
type: 'bugfix'
ticket: '34'
created: '2026-11-28'
status: done
baseline_revision: '90dfec967da5603ab502e1b5b30c436bd8a0cffe'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: true
context: []
warnings: []
deferred: []
---

<intent-contract>

## Intent

**Problem:** OneNote gives a `one:MediaFile` a new `pathCache` on every read, and `ElementHash` excludes `pathCache` only on a `one:InsertedFile`. So a recording's OE, its Outline and the page change hash with no edit, and a write to that Outline on a fresh basis is refused `StaleWrite` (measured, backlog 24, D184).

**Approach:** Exclude `pathCache` on `one:MediaFile` in `ElementHash.IsExcluded`, which the AD-7 read-back also uses. `pathSource`, `preferredName` and everything else still count. Test-first on a page shaped like the measured one. A page-level `one:MediaFile` keeps having no element hash: whether it gets one is Phill's open question, so that stays in `PageBasis.PageLevelObjects` alone. Then update AD-17, the Deferred row, the memlog (a build line, not a decision) and any text that goes stale. No change to the file-path dialog; a write is never retried.

</intent-contract>

## Implementation Notes

- Oneshot: one condition in `ElementHash`, plus tests and docs.
- Red first (2026-11-28): 5 of the 10 new test cases failed (`ThreeReadsThatDifferOnlyInPathCache_GiveTheSameHashes`, `OnlyTheAttributeOnAFileElement_IsExcluded`, `TheReadBack_SkipsAMediaFilesPathCache_AndStillReportsItsOtherAttributes`, and both cases of `TextBesideARecording_IsWrittenOnAFreshBasis_ThoughOneNoteRenamedItsTempCopy`, refused as changed since the basis was read); all 10 pass with the fix.
- Every user of the exclusion, traced: `ElementHash.Compute` (so `PageBasis.From`, the bases of reads, parts and expands, `PageWrite.CheckBasis`, and the `pageHash` check of a soft or permanent page delete) and `PageWriteCheck.CompareAttributes` (the AD-7 read-back). `RestoredPage`, `RestoreAttachments`, `IssuedPathCaches` and `PageWriteScan` name `pathCache` themselves, as a file path; they already treat a MediaFile as an InsertedFile and don't change. The journal compares no attributes.
- A page-level `one:MediaFile` had no element hash in the first commit (`08b0f7d`); see the Plan Change Log for Phill's answer, built after it.
- Docs: spine AD-17 and the Deferred row, a memlog event line, and the guide (`SKILL.md`, `page-writes.md`): a recording is sent back as read, like an attachment, after asking the user, and the page re-read, because keeping it is untested. The README and the tool descriptions have nothing that goes stale. (First commit; changed by the scope added later, Plan Change Log.)
- Read from code, refused or asked on a fresh basis still (unchanged, AD-7): a `pathCache` this server process didn't return (a restart, another process, more than 4,096 since) counts as a new path, so it raises the dialog, or is `WriteNotGranted` on a client without dialogs; so is a path whose MediaFile has no `objectID` and isn't in an OE with one. Leaving out both paths raises no dialog.
- Residual, not probed: what OneNote does with a recording sent back, with or without its paths. The read-back counts images only, so a lost recording isn't reported. (First commit; settled by the live check and `mediaLost`, Plan Change Log.)

## Plan Change Log

- 2026-11-28, after the first review: Phill answered the open question (Inbox, relayed by the main session): a page-level `one:MediaFile` with an `objectID` gets an element hash, `pathCache` excluded. This replaces the Approach's "keeps having no element hash". Built in `PageBasis.PageLevelObjects`, which also makes a sent one a hash target and gives it a hash in part and expand bases. Red first: 7 of 22 test cases failed, then all 22 passed. AD-17, AD-20, three Deferred rows, the memlog, `deferred-work.md` and the guide follow. Known limit, in AD-17: one page, one loose .wav, three reads.
- 2026-11-28, scope widened by Phill (Inbox, relayed by the main session): (1) a read-back warning `mediaLost`, sent against read back per Outline, like `imageLost`; (2) a page snapshot lists every `one:MediaFile` in `missingBinary` as `media`, so `binaryComplete` is false; (3) Fable's five text items; (4) the review's test items, with `MediaReference`, `MediaIndex` and `MediaPlaylist` in the test page; (5) the live check's observation. Choices: the code's name follows `imageLost`; no version bump, because the contract snapshot holds no warning codes, AD-9 leaves each to the AD that raises it, and 0.11 isn't tagged; the journal's `schemaVersion` stays 1; restore's counts stay taken from the XML, so nothing is counted twice; `mediaLost`'s userAction doesn't promise the journal has the audio. With the two behaviours switched off, 4 of the 124 filtered tests failed; with them on, 124 passed.
- 2026-11-28, last fixes (Phill, Inbox, relayed by the main session): `mediaLost`'s advice starts with re-reading the page; the `update_page_content` and `delete_page_content` descriptions say what isn't reported and what the entry can lack (the contract snapshot strips descriptions, so it is unchanged); backlog 35 filed; merge without listening to the recordings. Not chosen: tests for a recording in a nested OE or a table cell.
- 2026-11-29, correction: the 00:07 (and 01:27) UTC live checks of 2026-11-29 don't show the exclusion working live; the form of `pathCache` wasn't recorded, and the build from before the fix gave an identical `pageHash` too on 2026-11-30 at 01:53 UTC, with `pathCache` in OneNote's cache folder. The live exclusion check is open (spine AD-17, Deferred; memlog). This overrides the **Open** and **Residual risk** lines below.
- 2026-11-30 UTC, live recheck (build `ef5d559`, one page, one recording): the exclusion is shown live in the changing form. The build from before the fix gave a different `pageHash` on two reads (02:06:41 and 02:06:47), the recording's `pathCache` being a new temp file each time; with `ef5d559`, again a new one each time, `pageHash` and every element hash were identical. This closes the check the line above left open. An edit to the Outline holding the recording went through, bytes unchanged, with one `readBackDiffers` for `quickStyleIndex` on the "Audio recording started" line, whose index OneNote changed from 1 to 0 (one read; cosmetic). The audio on this original page was not played; a restored copy's was (backlog 35's plan). Spine Deferred rows closed: the live exclusion check in "`one:MediaFile@pathCache` in the hash".

## Review Triage Log

### 2026-11-28 — Review pass
- verdicts: 4 findings — high 0, medium 1, low 2, false 1, maybe-false 0
- findings:
  - `[medium]` `[patch]` the guide promised a resent recording is kept, which is unprobed, and the read-back wouldn't report a loss — confirmed (`PageWriteCheck.CompareOutline` counts images only). Both lines now say it's untested, to ask first and to re-read the page.
  - `[low]` `[patch]` `deferred-work.md`'s page-level MediaFile entry was stale — given a partly-resolved line, completed after Phill's answer.
  - `[low]` `[reject]` recipe 4's line 86 omits recordings — the recipe adds images and attachments, its line is still true, and the rule for recordings is in the same file's Page XML section; repeating it isn't worth it.
  - `[false]` `[reject]` no dated memlog line with Phill's answer — expected at that point; added after the answer came (Plan Change Log).

### 2026-11-28 — Follow-up review pass (page-level hash, mediaLost, journal media)
- verdicts: 13 findings — high 0, medium 3, low 9, false 0, maybe-false 1
- findings:
  - `[medium]` `[patch]` `mediaLost`'s userAction offered a restore for a recording this write added — reworded for both cases, here and in SKILL.md; asserted in a test.
  - `[medium]` `[patch]` the README and guide claimed more than `mediaLost` covers — now "a sent Outline that comes back with fewer"; AD-7 names the missing-Outline and unpaired cases.
  - `[maybe-false]` `[patch]` AD-8's "counted once" assumes piBinaryData keeps every MediaFile — AD-8 now says so, and that none was seen left out; attachments have the same gap.
  - `[medium]` `[patch]` a restored recording was stated as fact — README, guide and AD-8 now say it isn't tested.
  - `[low]` `[patch]` SKILL.md's restore row omitted media files — added.
  - `[low]` `[patch]` SKILL.md's temp-copy sentence named attachments only — extended.
  - `[low]` `[patch]` stale Implementation Notes — marked.
  - `[low]` `[reject]` the first pass's medium row describes wording since replaced — it is a log of that pass; the Change Log has the replacement.
  - `[low]` `[patch]` the Auto Run Result covered the first commits only — updated.
  - `[low]` `[reject]` the frozen Intent contradicts the build — it can't be edited; the Change Log overrides it.
  - `[low]` `[patch]` the Deferred row read as if the live check covered `mediaLost` — labelled unit tests only.
  - `[low]` `[reject]` "one page, one recording" beside "page-level MediaFile included" — the main session's own words for its check; nothing here says more.
  - `[low]` `[patch]` test gaps — the userAction and a page-level loss are tested; an Outline losing both an image and a recording, and sums over several Outlines, are left as the same code shape as `imageLost`.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Auto Run Result

- **Scope added after this run:** see the Plan Change Log (page-level hash; `mediaLost`; journal `media`).

- **Summary:** `pathCache` on a `one:MediaFile` is left out of `ElementHash` and the AD-7 read-back, so a write to a recording's Outline on a fresh basis is no longer refused as stale. A page-level `one:MediaFile` with an `objectID` gets an element hash (Phill, 2026-11-28).
- **Files:** `ElementHash.cs` (the rule); `PageBasis.cs` (the page-level hash); `PageWriteCheck.cs` (comment); `MediaFileHashTests.cs` (new), `UpdatePageContentToolTests.cs`, `PageLevelObjectHashTests.cs` and `XmlModelTests.cs` (a comment in the last); spine, memlog, `deferred-work.md`, the guide.
- **Files since:** `ImageCount.cs`, `PageWriteCheck.cs`, `PageWrite.cs`, `ToolWarnings.cs`, `JournalEntry.cs`, the two tool descriptions, `RestoreFromJournalToolTests.cs`, the README.
- **Review:** quick lens, 4 findings, then a follow-up pass with 13 (both logged above). Three mediums were patched in it and nothing has reviewed those wording fixes, so `followup_review_recommended` is true: the risk is a claim in the guide, README or spine that the code doesn't support. First pass: 4 findings: 1 medium and 1 low patched, 2 rejected (reasons above), none deferred.
- **Verification:** `dotnet build OneNoteMcp.slnx -warnaserror`: 0 warnings, 0 errors. `dotnet test tests/OneNoteMcp.Tests`: Failed 0, Passed 4391, Skipped 3, Total 4394 (2026-11-28, final tree).
- **Open:** (first commits; the live check came later, Plan Change Log) no live check; no Fable review of the spine edit was run here. The quick review ran before the page-level addition, which it didn't cover.
- **Residual risk:** the live check was the same page and loose .wav again, two more reads with the exclusion in, and one recording, and whether the audio plays wasn't checked; `mediaLost` can't report a recording the caller left out.
