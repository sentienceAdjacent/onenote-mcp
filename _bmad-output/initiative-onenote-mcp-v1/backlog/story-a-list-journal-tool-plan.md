---
title: 'A list_journal tool'
type: 'feature'
ticket: '27'
created: '2026-11-29'
status: 'built'
baseline_revision: '93d8fead9b9e4d8020b38d9f24bf36d01a8659b6'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: true
context: ['{project-root}/CLAUDE.md']
warnings: ['oversized']
deferred: []
---

<intent-contract>

## Intent

**Problem:** A caller that lost a write's `meta.journalEntryId` can't find the entry `restore_from_journal` needs: no tool lists the journal.

**Approach:** A read-only, server-side `list_journal` tool lists journal entries newest first from their plain metadata, filtered by ID and time, without page content (Phill, Inbox, 2026-11-29).

## Boundaries & Constraints

**Always:**
- Each entry: `{entryId, operation, operationClass, snapshotKind, objectId, recycleBinId?, notebookName, parentNamePath, takenAtUtc, binaryComplete, title?, titleHidden?}`. Nothing else: no content, file path or name, `missingBinary`, `notebookPath`, `sectionKey`, `parentId`, `restoredFrom` (it can name a withheld entry) or `backupFile`.
- Filters, all optional: `objectId` (ordinal; equals the entry's `objectId`, `recycleBinId` or `parentId`), `startTime` and `endTime` (UTC ISO 8601, both inclusive), `limit` (default 50, 1 to 200). The time is the file name's, for order, filter and `takenAtUtc`.
- A protected entry (it has a `sectionKey`) is listed, without its title, only when a read grant for that exact `SectionKey` (stored, or this process's live `once` window) is held at the call's start. Otherwise it is left out and only counted. Never a dialog, never a decrypt.
- A plain entry's title is shown only when its section is found live and unprotected now (AD-21's test), otherwise hidden: `titleHidden: "protectedSection"` or `"notChecked"`. A protected entry listed under a grant has `"protectedSection"`.
- No write lock, no change to any file, class `Read`, text block within `results.inlineMaxChars` (AD-20).
- Logs: the runner's call line only (no arguments, names or counts).

- Work only in the worktree holding this plan (branch `story/backlog-27-list-journal`), which is `{project-root}`; don't commit or push; never a bare git stash.

**Never:** pruning, restoring or changing an entry; a COM call when no listed plain entry needs its title checked; bumping the version (0.11.0-rc.1 is unreleased and already took the minor bump; latest tag v0.10.0-rc.1); touching the real journal or settings in tests; OneNote access; ONENOTE_MCP_INTEGRATION; running the server exe.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Happy path | page, hierarchy and onenoteBackup entries; no arguments | newest first, documented fields only | No error expected |
| ID filter | matches objectId, recycleBinId or parentId | only those entries | unknown ID: empty list, ok |
| Time window | start and end at an entry's exact ms | entry included; outside files never opened | unparsable, or start after end: `InvalidArgument` |
| Limit | 0, 201 | - | `InvalidArgument` |
| More entries | matches beyond the limit | limit entries, warning `moreEntries` telling to call again with `endTime` = the last entry's `takenAtUtc` (it repeats that entry) | No error expected |
| Over the size cap | 200 entries over `inlineMaxChars` | oldest dropped until the text block fits, at least one kept, `moreEntries`; title cut to 1,000 characters | No error expected |
| Protected, no grant | sectionKey entry | left out, `meta.withheldEntries` +1, one `readNotGranted` warning (count only) | No error expected |
| Protected, grant held | stored or once window | listed, no title; blob never opened | expired grant: left out |
| Count and `objectId` | same time range, any `objectId` | the count is taken before the ID filter, over the entries looked at, so it never depends on whether a protected entry has that ID | No error expected |
| Plain, section protected now | by marker or by path; found by ID, or by name path | listed, `protectedSection` | No error expected |
| Title not checkable | OneNote not running, read fails, notebook not open, section not found | listed, `notChecked`; failed read: warning `titlesNotChecked` naming the error code only | Cancelled propagates |
| Empty, missing folder | no files | empty list, no COM call | unlistable: `JournalFailed`, no path |
| Vanished file | deleted between listing and open | skipped silently | No error expected |
| Damaged, newer schema, GUID not the file name's, in use | such a file | skipped; warning `journalEntriesSkipped` with counts (unreadable, newer) | No error expected |
| Huge XML | 100 MB `xml` | reading stops at `xml`, never decompressing past the buffer | No error expected |
| Deadline | scan over 20 s | what was found, warning `journalScanStopped` with the UTC second, rounded up, to pass as `endTime` | No error expected |
| Invalid or newer settings.json | stored grants absent, default folder | `settingsInvalid` warning says both | No error expected |

</intent-contract>

## Code Map

- `src/OneNoteMcp.Core/Journal/JournalEntry.cs` -- members serialize in declaration order: everything listed precedes `xml`; `sectionKey` precedes `protected` (a base64 blob, possibly tens of MB), which precedes `recycleBinId`, `title`, `takenAtUtc`, `binaryComplete`. Don't reorder. A protected entry has no `xml` or `title` on disk.
- `Journal/JournalStore.cs` -- `ReadMetadata` deserializes everything, XML included: don't use it here. Open files with its `FileShare.Read | FileShare.Delete`.
- `Journal/JournalFiles.cs` -- `IsEntry`, `TryParseTimestamp`; `Journal/SoftDeleteEntries.cs` `Load` -- the folder-listing error pattern. `Journal/JournalPruner.cs` runs concurrently.
- `Access/ReadAccess.cs` -- `Stored`, `windows.IsOpen`, `Protection()`, `ProtectionAsync`, `WithheldUserAction`; `Access/Protection.cs` `UnderRoot`; `Access/GrantKeys.cs`.
- `src/OneNoteMcp.Xml/EncryptedSections.cs` (`IsProtected` internal, includes the notebook's path), `NotebookSections.cs`, `HierarchyElements.cs` -- what the new Xml reader reuses.
- `UseCases/ListGrantsUseCase.cs`, `Server/Tools/ListGrantsTool.cs`, `FindMetaTool.cs` -- models. `LargeResults/ITextBlockMeasure.cs` (`TextBlock(ToolSuccess)`); `ToolCallContext.Results.InlineMaxChars` (fall back to the settings' value when null). `ServerSetup.cs` -- registration.
- `Results/ToolMeta.cs`, `Results/ToolWarnings.cs` -- additive. `meta.withheldCount` means sections: don't reuse it.
- Tests: `ProtectedSectionKit.cs` (VaultGateway, kit with Clock, Grant, Settings, Runner), `SoftDeleteEntriesTests.cs`, `JournalTests.cs`, `TempDirectory.cs`, `TestSettings.cs`. Constants to update: `ToolContractTests` tool list, `CoverageTableTests.ToolsWithoutCom` (its meaning becomes "name no IApplication member of their own"; `list_grants` already calls GetHierarchy), `McpSdkBindingTests` counts (35 tools become 36; those with properties 33 become 34, 81 properties become 85), `PluginPackagingTests` (skill and README must name the tool). `Contract/tool-contract.json`: regenerate from the failing test's replacement, contractVersion stays 0.11.

## Tasks & Acceptance

These tasks describe the first build. What they, the intent contract's matrix and the Design Notes say of counts, `WithheldEntries`, skipped-file warnings, the COM call and its timing, and a plain entry protected now is superseded by the Plan Change Log.

**Execution:**
- [x] `src/OneNoteMcp.Core/Journal/JournalEntryHeader.cs` -- streaming reader over the gzip JSON: a small hand-written top-level tokenizer that captures wanted members (raw value capped at 64 KB, else unreadable), skips others without buffering (strings with escapes, nested values, scalars), stops at top-level `xml`, checks a 1 GiB decompressed cap and the token per buffer. A callback on `sectionKey` lets it stop before the blob when no grant is held (only after `schemaVersion` was read and isn't newer). `protected` with no `sectionKey`, an empty required member (`entryId`, `objectId`, `operation`), truncation or bad JSON is unreadable. -- stream past the XML
- [x] `src/OneNoteMcp.Core/Journal/JournalFiles.cs` -- parse the GUID from an entry's name.
- [x] `src/OneNoteMcp.Core/Journal/JournalListing.cs` -- lists names, filters by name time, orders newest first (name descending breaks ties), reads headers, stops once `limit + 1` entries matched or at the deadline (`TimeProvider`, 20 s, always at least one file; checked between files). Counts withheld and skipped entries up to each listed one, so a cut list reports only those newer than its last entry.
- [x] `src/OneNoteMcp.Core/Access/ReadAccess.cs` -- one method returning a predicate of the section keys a read grant is held for at the call's start (one settings read; empty key never).
- [x] `src/OneNoteMcp.Xml/OpenHierarchyNodes.cs` -- per notebook of a root `sections` read: path, every Section and SectionGroup ID (recycle bin included) with protected flag, live sections' name paths.
- [x] `src/OneNoteMcp.Core/Journal/TitleCheck.cs` -- see Design Notes.
- [x] `src/OneNoteMcp.Core/UseCases/ListJournalUseCase.cs`, `Results/ToolMeta.cs` (`JournalEntries`, `WithheldEntries`, record `JournalListingEntry`), `Results/ToolWarnings.cs`, `src/OneNoteMcp.Server/Tools/ListJournalTool.cs`, `ServerSetup.cs` -- the tool; the scan runs off the caller's thread. `meta.journalEntries` and `meta.withheldEntries` (0 included) are always on its success.
- [x] `tests/OneNoteMcp.Tests/ListJournalToolTests.cs`, `JournalEntryHeaderTests.cs` -- every matrix row; a test pins the member order the reader relies on; a fuzz-like test compares the header with `ReadMetadata` over varied entries; no result or log holds planted secrets (title, XML, path, sectionKey); files' bytes and times unchanged. Plus the constants above and the contract snapshot.
- [x] Spine (AD-7 `Read` row, AD-8, AD-9 meta, AD-10, AD-13, AD-14, AD-20, AD-21 Per tool), `.memlog.md`, `plugin/skills/guide/SKILL.md` and `references/page-writes.md` (and `hierarchy-writes.md` where fitting), `README.md` -- say what was built, its limits, and the open points below; the skill says to use it when an entry ID is lost, with the missing ID's page or section ID or a time range, and that only `snapshotKind: page` can be restored. Don't write that Phill approved the spine text: it awaits its Fable review and his approval.

**Acceptance Criteria:**
- Given a lost entry ID, when `list_journal` is called through the server with the page's ID, then its entry comes back with the ID `restore_from_journal` accepts, and no content.
- Given the contract, when the unit tests run, then the snapshot, coverage table and skill/README checks pass with `list_journal`.

## Implementation Notes

- The implementing subagent wrote the source, the header tests and the constants; the 10-minute script limit of this harness ended it before its report. The session finished the rest (`ListJournalToolTests`, the contract snapshot, the spine, skill and README) and read all of its code.
- The regenerated contract snapshot showed `recycleBinId` as required though it is omitted when null, which a validating client would refuse: made optional, with a test that checks every required member on an entry without the optional ones.
- `JournalTargets.SamePath` made internal, shared with `TitleCheck`. `VaultGateway` gained `HierarchyError`.
- The title read uses `ReadAccess.Protection()`, not `ProtectionAsync`: the export-root guard's extra read would only add a warning. Case against: a listing then never carries `exportRootHoldsNotebooks`, unlike the other reads.
- A wanted member over 64 KB makes an entry unreadable. A file damaged after `xml` starts is listed.
- No version bump: `git ls-remote --tags origin` (2026-11-29) shows v0.10.0-rc.1 as the latest, and main is 0.11.0-rc.1 (backlog 23).
- Verified 2026-11-29: build 0 warnings, 0 errors; unit tests "Passed! - Failed: 0, Passed: 4521, Skipped: 3, Total: 4524".

## Plan Change Log

- 2026-11-29, Phill's answers (Inbox) and the Fable and code reviews, relayed by the main session. They replace what the intent contract and Design Notes say of the count, the plain entry protected now and the COM call:
  1. Left-out entries: one yes or no (`readNotGranted`), over the whole journal, before the ID filter; nothing with a time range or when the 20 s ran out. `meta.withheldEntries` removed. The skipped files' counts became the same kind of yes or no, since such a file may be a protected entry's. `journalScanStopped` gives only a visible entry's time. Case against: a call with no range now opens every file (up to 20 s), where it stopped early.
  2. A plain entry whose section is protected now needs the grant for the current `SectionKey`. The COM read comes first, on every call. Known cost: what can't be checked is listed, so a closed notebook's left-out plain entries appear (Deferred).
  3. Accepted: a page moved into a protected section keeps its old titles. 4. Name-path titles stay strict.
  5. Reader and listing hardened (256 members, 5 s a file, 20 s in all including the folder read, links never opened, required members before `xml`); `title` or `titleHidden` always; sections outside any notebook count.
  - Mutation check: 24 single-line mutants of these rules, each failing at least one test of the two list_journal test classes; two survived at first (the budget inside a file, the ID filter before rule 2's check) and got tests.
- 2026-11-29, Phill's final answers (Inbox), relayed by the main session; they supersede point 1 above:
  1. No left-out signal at all, and no whole-journal pass: a call stops once it has its entries. The skipped-files warning is dropped too, since a damaged or newer file may be a protected entry's. Case against: a damaged journal is silent here. Left: what reading time shows (Deferred, open).
  2. A hierarchy or backup entry whose node's ID is gone: a protected section at its place and name makes it protected. A section group doesn't apply: it is never protected, and found by its ID its name is shown whatever it holds.
  3. Accepted: an uncheckable plain entry (notebook closed, section renamed) is listed untitled. `restoredFrom` and `parentId` stay left out.
  - Mutation check: 8 single-line mutants (5 of the place-and-name match, 3 of the cut and resume rules) each fail at least one test. Verified: build 0 warnings, 0 errors; "Passed! - Failed: 0, Passed: 4572, Skipped: 3, Total: 4575".

## Review Triage Log

### 2026-11-29 — Review pass
- verdicts: 7 findings — high 0, medium 4, low 3, false 0, maybe-false 0
- findings:
  - `[medium]` `[patch]` the title check looked only in the entry's own notebook — confirmed: a section moved to another open notebook and protected there, with a new one at its old name, would show the title. Any open notebook's protected section with the ID now hides it, and any protected section in any open notebook stops the name match; three cases added. Design Notes amended.
  - `[low]` `[patch]` `journalScanStopped` can repeat itself when 20 s go on one second's entries — possible, not expected in use; the advice now says to tell the user when it stops at the same time again.
  - `[low]` `[patch]` after a size cut `moreEntries` advised a larger limit — it now names `results.inlineMaxChars`; a test with one entry over the threshold added.
  - `[medium]` `[patch]` AD-20 wasn't amended although the task was ticked — bullet added; memlog corrected.
  - `[medium]` `[patch]` `hierarchy-writes.md` still said no tool lists entries — corrected.
  - `[medium]` `[patch]` the skill's `readNotGranted` row didn't cover `list_journal` — added.
  - `[low]` `[patch]` uncovered rows (one entry over the threshold, surrogate pair, log, file in use through the tool, unreadable hierarchy XML) — tests added; all passed at once, so no product bug there.

## Design Notes

Of the first build; superseded where the Plan Change Log differs.

**Title check.** One root `sections` read, only when a listed plain entry has a title. The entry's notebook must be open (`NotebookKey`, `GrantKeys.Comparer`), else `notChecked`.
- Page entry: its section is `parentId` in that notebook, recycle bin included: protected hides it, else shown. Not found by ID (a reopen or protecting changes the ID, AD-21): a live section at `parentNamePath` (ignoring case), if any such is protected, is `protectedSection`; exactly one, unprotected, shows the title only when no open notebook holds a protected section (review: was "that notebook"), because a protected and renamed or moved section could be the entry's own with a new one at its old name; anything else `notChecked`.
- Hierarchy or backup entry: `objectId` in that notebook. A section group or the notebook itself shows its name; a section by its flag; not found is `notChecked`.
- ID found both protected and not: protected.

**Cost.** Unfiltered: opens about `limit` plus the withheld and skipped files. ID filter: one open and one buffer per file in range, up to the whole journal; the name listing itself is one directory read. Worst case is bounded by the 20 s deadline plus one file, plus one COM call (AD-3 timeout).

**The count.** Phill's answer is followed: one count. A count after the ID filter would tell a caller without the grant whether an ID it holds, or a protected section (its ID is visible), has entries; so it is taken before that filter. A narrow time window still shows how many protected entries, of all sections together, fall in it.

**Open for Phill** at the first build (all answered or left as built 2026-11-29, see Plan Change Log):
1. The count in a time window: a better rule may be no count (a fixed note instead) when `startTime` or `endTime` is given.
2. A plain entry whose section is protected now: listed without its title, read as "from a password-protected section" in AD-8's sense (protected at the snapshot). The alternative is to treat it as protected and need the grant.
3. The title stays hidden in a protected section even when the read grant is held.
4. `restoredFrom` and `parentId` left out.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Auto Run Result

Status: built

The lines below are of the first build, except where they say otherwise; the Plan Change Log has what replaced them.

- **Change:** the read-only `list_journal` tool (contract 0.11, 36 tools), its streaming header reader, title check, tests, spine, skill and README.
- **Files:** `Core/Journal/{JournalEntryHeader,JournalListing,TitleCheck}.cs` (new: reading, listing, titles), `Core/UseCases/ListJournalUseCase.cs` (new), `Xml/OpenHierarchyNodes.cs` (new), `Server/Tools/ListJournalTool.cs` (new), `ReadAccess`, `JournalFiles`, `JournalTargets`, `ToolMeta`, `ToolWarnings`, `ServerSetup` (additions); tests and contract snapshot; spine, memlog, guide, page-writes, hierarchy-writes, README.
- **Review:** 7 findings, all patched (4 medium, 3 low); none deferred or rejected.
- **Follow-up review:** by the rule (two or more medium patches) it would be recommended; three of the four were missing sentences in documents, and the fourth, the title check, is small and tested. Set true because the rule says so: the unverified risk is the title check across notebooks.
- **Verification (first build, 2026-11-29):** build 0 warnings, 0 errors; `dotnet test tests/OneNoteMcp.Tests`: "Passed! - Failed: 0, Passed: 4528, Skipped: 3, Total: 4531" (the three skips are in `ProtectedByPathToolTests`, which this change doesn't touch).
- **Live check (2026-11-30 UTC, build `3477bce` over stdio by script, run by the main session; Phill did the unlock, grant and revoke; later commits are docs only):** about 03:50, 200 of the real journal's entries newest first in 0.36 s (159 titles, 41 `notChecked`; 238 entries, 2 MB at 03:35), the page and section ID filters, a range with `moreEntries` and its `endTime`, `InvalidArgument` for limit 0. 03:52:53.492, a write in an unlocked protected test section made an entry: without a read grant it was in none of the whole list, by section ID and by page ID; 03:57, with an `hours` grant (CLI), listed first, `protectedSection`, with the section's older entries; after the revoke, gone from all three. One sample each. A soft delete of a page in a protected section was `NotSupported`, as before. Not tried live: a plain entry of a since-protected section, the rename and close residuals, a large journal, a dead share, a grant expiring.
- **Done since:** the Fable recheck of the spine text (no findings at 3477bce) and Phill's approval of it (Inbox, 2026-11-30 UTC).
- **Residual risks:** a section moved to a notebook that isn't open and protected there, with a new section at its old name, still shows the old title (needs no protected section in any open notebook). Scan speed on a 2 GB journal is unmeasured; the 20 s stop bounds it, except where one file-system call hangs (a dead network share).
