---
title: "A recording's Outline changes its hash on every read"
type: 'bugfix'
ticket: '34'
created: '2026-11-28'
status: 'built'
baseline_revision: '90dfec967da5603ab502e1b5b30c436bd8a0cffe'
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

**Problem:** OneNote gives a `one:MediaFile` a new `pathCache` on every read, and `ElementHash` excludes `pathCache` only on a `one:InsertedFile`. So a recording's OE, its Outline and the page change hash with no edit, and a write to that Outline on a fresh basis is refused `StaleWrite` (measured, backlog 24, D184).

**Approach:** Exclude `pathCache` on `one:MediaFile` in `ElementHash.IsExcluded`, which the AD-7 read-back also uses. `pathSource`, `preferredName` and everything else still count. Test-first on a page shaped like the measured one. A page-level `one:MediaFile` keeps having no element hash: whether it gets one is Phill's open question, so that stays in `PageBasis.PageLevelObjects` alone. Then update AD-17, the Deferred row, the memlog (a build line, not a decision) and any text that goes stale. No change to the file-path dialog; a write is never retried.

</intent-contract>

## Implementation Notes

- Oneshot: one condition in `ElementHash`, plus tests and docs.
- Red first (2026-11-28): 5 of the 10 new test cases failed (`ThreeReadsThatDifferOnlyInPathCache_GiveTheSameHashes`, `OnlyTheAttributeOnAFileElement_IsExcluded`, `TheReadBack_SkipsAMediaFilesPathCache_AndStillReportsItsOtherAttributes`, and both cases of `TextBesideARecording_IsWrittenOnAFreshBasis_ThoughOneNoteRenamedItsTempCopy`, refused as changed since the basis was read); all 10 pass with the fix.
- Every user of the exclusion, traced: `ElementHash.Compute` (so `PageBasis.From`, the bases of reads, parts and expands, `PageWrite.CheckBasis`, and the `pageHash` check of a soft or permanent page delete) and `PageWriteCheck.CompareAttributes` (the AD-7 read-back). `RestoredPage`, `RestoreAttachments`, `IssuedPathCaches` and `PageWriteScan` name `pathCache` themselves, as a file path; they already treat a MediaFile as an InsertedFile and don't change. The journal compares no attributes.
- A page-level `one:MediaFile` still has no element hash; `PageBasis.PageLevelObjects` is the one place to change.
- Docs: spine AD-17 and the Deferred row, a memlog event line, and the guide (`SKILL.md`, `page-writes.md`): a recording is sent back as read, like an attachment, after asking the user, and the page re-read, because keeping it is untested. The README and the tool descriptions have nothing that goes stale.
- Read from code, refused or asked on a fresh basis still (unchanged, AD-7): a `pathCache` this server process didn't return (a restart, another process, more than 4,096 since) counts as a new path, so it raises the dialog, or is `WriteNotGranted` on a client without dialogs; so is a path whose MediaFile has no `objectID` and isn't in an OE with one. Leaving out both paths raises no dialog.
- Residual, not probed: what OneNote does with a recording sent back, with or without its paths. The read-back counts images only, so a lost recording isn't reported.

## Plan Change Log

## Review Triage Log

### 2026-11-28 — Review pass
- verdicts: 4 findings — high 0, medium 1, low 2, false 1, maybe-false 0
- findings:
  - `[medium]` `[patch]` the guide promised a resent recording is kept, which is unprobed, and the read-back wouldn't report a loss — confirmed (`PageWriteCheck.CompareOutline` counts images only). Both lines now say it's untested, to ask first and to re-read the page.
  - `[low]` `[patch]` `deferred-work.md`'s page-level MediaFile entry was stale — given a partly-resolved line; the open question stays.
  - `[low]` `[reject]` recipe 4's line 86 omits recordings — the recipe adds images and attachments, its line is still true, and the rule for recordings is in the same file's Page XML section; repeating it isn't worth it.
  - `[false]` `[reject]` no dated memlog line with Phill's answer — expected: the coordinator holds that question and the dispatch says not to record one. The ticket's Verify line isn't fully met until it is.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Auto Run Result

- **Summary:** `pathCache` on a `one:MediaFile` is left out of `ElementHash` and the AD-7 read-back, so a write to a recording's Outline on a fresh basis is no longer refused as stale.
- **Files:** `ElementHash.cs` (the rule); `PageBasis.cs` (comment only); `MediaFileHashTests.cs` (new), `UpdatePageContentToolTests.cs`, `PageLevelObjectHashTests.cs` and `XmlModelTests.cs` (comments in the last two); spine, memlog, `deferred-work.md`, the guide.
- **Review:** quick lens, 4 findings: 1 medium and 1 low patched, 2 rejected (reasons above), none deferred. Follow-up review: false.
- **Verification:** `dotnet build OneNoteMcp.slnx -warnaserror`: 0 warnings, 0 errors. `dotnet test tests/OneNoteMcp.Tests`: Failed 0, Passed 4377, Skipped 3, Total 4380.
- **Open:** Phill's answer on a page-level MediaFile (its dated memlog line is part of the ticket's Verify); no live check; no Fable review of the spine edit was run here.
- **Residual risk:** what OneNote does with a recording whose Outline is resent is not probed, and the fix lets that write through.
