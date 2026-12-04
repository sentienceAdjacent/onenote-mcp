---
title: 'The journal keeps copies of attachments and recordings'
type: 'feature'
ticket: '40'
created: '2026-12-03'
status: 'built'
baseline_revision: '9d8ca483869e25c94a15718b904fc87f7164213b'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/backlog/spike-may-restore-send-onenotes-own-cache-folder-copies-findings.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** A page entry holds images and ink but not attachments and recordings, so `restore_from_journal` brings a file back only while OneNote's own `{GUID}.bin` is still directly in %TEMP%. After a OneNote restart the copies were in OneNote's cache folder and were left out (backlog 36, 2026-11-30 and 2026-12-01).

**Approach:** When a page entry is saved for a delete, the snapshot copies the bytes of the page's attachments and recordings into the journal, beside the entry, DPAPI-encrypted for a protected page. Restore writes each kept copy to a new server-made `{GUID}.bin` in %TEMP%, sends it as `pathCache` alone, and deletes it afterwards (Phill, Inbox, 2026-12-01, decisions 1 to 4).

## Boundaries & Constraints

**Always:**
- Limits: 50 MB per file, 200 MB per entry, 500 MB for all copies together. A file over any limit is left out and counted; the write still goes through; copies never push out other entries.
- A copy is read only from a `pathCache` the snapshot's own piBinaryData read named, after `FilePathGate.Canonical` (local, not a link, a regular file) and in a known form; opened once without write sharing and copied from that handle.
- A protected page's copies are DPAPI (CurrentUser) encrypted, entropy bound to the entry and the file's index, as the entry is (AD-8).
- Copies are pruned with their entry and removed by `uninstall --purge`.
- An entry without copies (older entries, and entries of writes that don't copy) is restored exactly as today.
- Paths and file names never go into messages or logs (AD-13).

**Never:**
- Restore never sends a path in OneNote's cache folder, never `pathSource`, and never reads anything a page's author named.
- No copying for `update_page_content` (unless Q1 says otherwise), hierarchy entries or backups.
- No new setting for the limits (AD-10: none decided).
- No OneNote access, no change to the 2026-11-12 temp rule for old entries.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Delete keeps files | Page with a .txt attachment and a recording, soft or permanent delete | Entry lists both in `keptFiles`, `binaryComplete` true (if no image missing); restore sends both from server-made temp copies | No error |
| Non-copying write | `update_page_content` on the same page | No copies; entry as today | No error |
| File over 50 MB | 50 MB + 1 byte attachment; another of exactly 50 MB | Over-limit file left out, counted in `missingBinary`; exactly-50 MB file kept | Write goes through |
| Entry over 200 MB | Five 45 MB files | First four kept (180 MB), fifth left out and counted | Write goes through |
| Total over 500 MB | Copies folder at 490 MB, new 20 MB file | Left out and counted; no entry or copy pruned for it | Write goes through |
| Unknown form / unreadable | `pathCache` not in a known form, locked, gone, or a link | Left out and counted | Write goes through (Q5) |
| Protected page | Same page in a protected section, permanent delete | Copies DPAPI-encrypted; restore decrypts into its own section | Decrypt failure: that file `binaryMissing`, restore continues |
| Old entry | Entry written before this change | Restored by today's temp rule | As today |
| Copy gone at restore | Entry's copy file pruned or deleted | That file falls back per Q7, else `binaryMissing` | Restore continues |

## Decisions

- Decided: Q1 (b). Copies are made by `delete_hierarchy_object` and `permanently_delete_hierarchy_object` on a page, and by `delete_page_content` when the Outline it deletes holds an attachment or recording (then the whole page's files are copied). `update_page_content` never copies. (Phill, Inbox, 2026-12-03)
- Decided: Q2 (a). A section's permanent delete copies files for its per-page entries too; the 200 MB and 500 MB limits still hold. (Phill, Inbox, 2026-12-03)
- Decided: Q3 (a). Separate budgets: copies don't count toward `journal.maxSizeMB`, only toward their own 500 MB, so they never push out an entry. (Phill, Inbox, 2026-12-03)
- Decided: Q4 (b). Under the write lock, the copies folder is summed once per copying snapshot, and a file is left out when copying it would leave less than 1 GB free on the journal's drive. (Phill, Inbox, 2026-12-03)
- Decided: Q5 (a). A copy that fails for any other reason (locked, unreadable, vanished, unknown form, DPAPI error) is left out and counted; the write goes through. (Phill, Inbox, 2026-12-03)
- Decided: Q6 (b). Forms read at save: `{GUID}.bin` directly in %TEMP%, the DNT form `%TEMP%\OneNote\16.0\Exported\{GUID}\DNT\{GUID}.bin`, and `[0-9A-V]{8}.bin` directly in the default cache folder `%LOCALAPPDATA%\Microsoft\OneNote\16.0\cache` (known-folder API, no registry; refused if that folder is a link). (Phill, Inbox, 2026-12-03)
- Decided: Q7 (a). On restore of an entry with copies, a file that has no copy falls back to today's temp rule. (Phill, Inbox, 2026-12-03)
- Decided: Q8 (b). New warning `filesNotKept` on the deleting call's result, with counts by kind and reason (over a limit, total full, couldn't be read). (Phill, Inbox, 2026-12-03)

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Journal/PageSnapshot.cs` -- step 6 for pages; add copying when the request asks for it (new `PageSnapshotRequest` flag), after the piBinaryData read, before `store.Write`.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs:201` `SnapshotAsync` -- passes the flag; `DeletePageContentWrite` (:1073) sets it per Q1.
- `src/OneNoteMcp.Core/UseCases/SoftDeleteUseCase.cs:176` `SoftDeletePage` -- sets the flag.
- `src/OneNoteMcp.Core/UseCases/PermanentDeleteUseCase.cs:429,446` -- page and per-page section entries; set the flag (Q2).
- `src/OneNoteMcp.Core/Journal/JournalStore.cs` -- `WriteTo` writes copies first, then the entry; DPAPI pattern (`Entropy`, `Protect`) to reuse; on entry failure remove the copies.
- `src/OneNoteMcp.Core/Journal/JournalEntry.cs` -- add optional `keptFiles` (schemaVersion stays 1; members ignored by older readers). Write it after `xml`/`backupFile`, so `list_journal`'s stop-at-`xml` reader and its member-order test are unaffected (AD-10).
- `src/OneNoteMcp.Core/Journal/JournalFiles.cs` -- the `files` folder and copy names (`{entry name without .json.gz}.{index}.bin`), pattern, entry-of-copy; mirror the `backups` helpers.
- `src/OneNoteMcp.Core/Journal/JournalPruner.cs` -- remove copies with their entry (age and size), orphans past retention; copies not in the 2 GB sum (Q3).
- `src/OneNoteMcp.Core/Journal/RestoreAttachments.cs` -- keep `Keeps` for old entries; add the save-time form check (Q6) here, beside it.
- `src/OneNoteMcp.Xml/ImageCount.cs` `MissingBinaries` -- today lists every InsertedFile/MediaFile; the snapshot removes the ones copied.
- `src/OneNoteMcp.Xml/RestoredPage.cs` `Build` -- `keepPathCache` becomes a per-element choice: a kept copy's new temp path replaces `pathCache`, else Q7.
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs` -- materialise copies to new `{GUID}.bin` in %TEMP% (CreateNew), verify length and SHA-256 (plain) or decrypt (protected), delete them in a `finally` after the re-read.
- `src/OneNoteMcp.Server/Cli/UninstallCommand.cs:419-491` -- purge copy-named files and the `files` folder, as `backups`.
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- `filesNotKept` if Q8 (b).
- Tests: `tests/OneNoteMcp.Tests/PageSnapshotTests.cs`, `JournalTests.cs`, `RestoreFromJournalToolTests.cs`, `RestoredPageTests.cs`, `ProtectedSectionKit.cs` (FakeGateway; real temp files for `pathCache`).
- Docs: `README.md:50,103,104,166`, `plugin/skills/guide/SKILL.md`, `plugin/skills/guide/references/page-writes.md`.
- Don't change: `list_journal` output, the path dialog (`PageWriteScan`), `HierarchySnapshot`, `SectionBackup`.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/Journal/JournalFiles.cs` -- copies folder, names, patterns -- one place for names (pruner, purge).
- [x] `src/OneNoteMcp.Core/Journal/AttachmentCopies.cs` (new) -- form check (Q6), limits, total and disk check (Q3, Q4), copy from one handle with SHA-256, DPAPI for protected, read back at restore -- keeps `PageSnapshot` thin.
- [x] `JournalEntry.cs`, `JournalStore.cs`, `PageSnapshot.cs` -- `keptFiles` member; copies written before the entry, removed on failure; `missingBinary` keeps only what wasn't copied, with a reason.
- [x] `PageWrite.cs`, `SoftDeleteUseCase.cs`, `PermanentDeleteUseCase.cs` -- set the copy flag per Q1, Q2; warning per Q8.
- [x] `RestoredPage.cs`, `RestoreFromJournalUseCase.cs` -- send kept copies, fallback per Q7, delete temp copies afterwards.
- [x] `JournalPruner.cs`, `UninstallCommand.cs` -- prune and purge copies.
- [x] Tests -- every I/O row, limits at their edges (50 MB, 50 MB + 1, 200 MB, 500 MB, by a test seam for sizes so no test writes 500 MB), an old entry restored as today, prune and purge.
- [x] Spine AD-7, AD-8, AD-10, AD-19, AD-21; `.memlog.md` entry; README and guide (with the DNT third form) -- the ticket's Verify.

**Acceptance Criteria:**
- Given a delete of a page with an attachment and a recording, when restored with `restore_from_journal`, then the new page holds both files with the original bytes and no `binaryMissing`.
- Given an entry saved before this change, when restored, then it behaves exactly as today.
- Given a pruned entry, when the pruner runs, then its copies are gone too, and no entry is removed to make room for copies.
- Given `uninstall --purge`, then copy files and their folder are removed.

## Implementation Notes

- 2026-12-03: built with unit tests; the live sitting (Manual checks) hasn't run.
- `JournalStore.WriteTo(folder, entry, copies)` removes the copies when the entry can't be written; `PageSnapshot` makes the copies (via `AttachmentCopies.Copy`) into the folder it then writes the entry to, read once.
- `MissingBinary` gained an optional `Reason`; `JournalWritten` an init-only `FilesNotKept`; `JournalPruneResult` an init-only `RemovedCopies`.
- `RestoredPage.Build` has a per-element overload (index, pathCache) → pathCache or null; the old predicate overload delegates to it.
- Restore makes its temporary copies at the start of step 7 (before any section or page is created). After the code-review round it deletes them once the write returns and again after the re-read; after a failed restore only once an abandoned write settles; a protected copy it can't delete gives `fileCopyMayRemain`. Deleting before the re-read is unshown live (Deferred).
- Also changed beyond the code map: `JournalGuard` (a broad journal folder's `files` copy names are guarded too), `PageWriteCheck.HoldsFiles` (Q1 b's test), the tool descriptions of `delete_hierarchy_object`, `permanently_delete_hierarchy_object`, `delete_page_content` and `restore_from_journal`.
- Done in the code-review round: a hard-link check through the open handle. Not done: a test of the cache folder reached through a junction (needs a junction in a test).
- Review patches (2026-12-03): an unexpected copy failure is `JournalFailed` (IDs and exception type only); tests for a section's permanent delete keeping its pages' files and for `update_page_content` keeping none.

## Plan Change Log

## Review Triage Log

Quick lens, 2026-12-03 (iteration 0).

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | `FileHandleInspector.cs` untracked while `AttachmentCopies.cs` is intent-to-add; a commit of the index alone wouldn't build | false | reject | No commit is made in this build; the file is in the working tree and the build passes. Marked intent-to-add so all new files are consistent for the commit step. |
| 2 | Restore deletes its temporary copies right after `UpdatePageContent` returns, before the re-read; Code Map said after the re-read | maybe-false (medium if true) | defer | A deliberate change from the main session's code-review round (memlog, spine Deferred row); it also deletes again after the re-read. Whether OneNote has taken the file when the call returns is unshown; the live sitting settles it. |
| 3 | A protected restore that fails can leave a decrypted temporary copy in %TEMP% with no `fileCopyMayRemain` (errors carry no warnings; deferred delete after an abandoned write) | medium | defer | Real: `DeleteAfterFailure` ignores undeleted copies. Fix needs a new way to report on an error result (public surface), so not a trivial patch; left for Phill. |
| 4 | An unexpected exception from `AttachmentCopies.Copy` escapes `PageSnapshot.TakeAsync` raw instead of `JournalFailed` | medium | patch | `Copies.Copy` is called outside the try that maps to `JournalFailed`. |
| 5 | No test of a section's permanent delete keeping its pages' files (Q2) | medium | patch | Every new test deletes a page ID. |
| 6 | "Non-copying write" row not tested through `update_page_content` | low | patch | Only a hand-built `PageSnapshotRequest` covers it; direct test addition. |
| 7 | Implementation Notes stale (hard-link check done; delete order) | low | reject (plan edit) | Notes corrected as bookkeeping, not as a review patch. |
| 8 | Free-space and total checks use the plain length for protected (DPAPI) copies | low | reject | DPAPI adds a few hundred bytes per file; the total is re-summed from disk at the next snapshot, so it doesn't accumulate. |

## Design Notes

- **Storage:** `{journal}\files\{entry name without .json.gz}.{index}.bin`, beside the entry as `backups` is (findings). Index = the element's order among the page's InsertedFile/MediaFile elements; `keptFiles: [{index, objectId, kind, bytes, sha256?}]`. `sha256` is left out on a protected entry (a plain hash would show that a known file was there); DPAPI authenticates its copy instead.
- **Order under the lock:** copy files, then write the entry; a failed entry write deletes its copies; a crash leaves orphans the pruner removes past retention.
- **Memory:** a protected copy is one DPAPI call on the whole file (up to 50 MB in memory, about twice that at peak); plain copies stream.
- **Time under the write lock (AD-18):** up to 200 MB of local disk copying per entry; inside the call's deadline.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: no warnings.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass, new tests included.

**Manual checks (live sitting with Phill, hitl):**
- Throwaway plain page with a .txt and a 4 s recording: permanent delete, restore, files open and hashes match; again after a OneNote restart. Same on a throwaway protected page (permanent delete only: needs the stored permanent-delete grant and the section's read grant). Check the copies folder holds encrypted bytes for the protected entry.

**Live check record (2026-12-04, Phill present; build from this branch run as the onenote-dev server; the test notebook):**
- L1 (13:44 UTC), a plain section: a page with 1 attachment and 1 recording, both `pathCache` `{GUID}.bin` directly in `%TEMP%`. `delete_hierarchy_object`: no `filesNotKept`; `list_journal` showed `binaryComplete: true`. `restore_from_journal`: ok, no warnings; the new page holds both (an `InsertedFile` and a `MediaFile`, each with a new temp `{GUID}.bin` `pathCache`). Phill opened the attachment and played the recording: both worked.
- L2 (15:16 UTC), after Phill closed and reopened OneNote: the restored page's files had `pathCache` in the default cache folder (8-character `[0-9A-V]{8}.bin` names). Delete: `binaryComplete: true`, no warning, so a cache-folder file opened without write sharing was copied and OneNote wasn't disturbed. Restore: ok, no warnings, both files back (OneNote again named the same cache files).
- L3 (15:20 UTC), an unlocked protected test section: a page with 1 attachment and 1 recording, `pathCache` in `%TEMP%\OneNote\16.0\Exported\{GUID}\DNT` (the DNT form, a second sample). Soft delete refused there (`NotSupported`, as designed). `permanently_delete_hierarchy_object`: `binaryComplete: true`; `list_journal` showed it with `titleHidden`. `restore_from_journal`: ok, no warnings (so no `fileCopyMayRemain`: the decrypted temporary copies were deleted); the new page holds both, in the DNT form.
- Not done of the checks above: the restored files' hashes weren't compared (L1 was checked by opening and playing them), and the copies folder's bytes for the protected entry weren't inspected (encryption is unit-tested). Not seen live: a `filesNotKept` warning, decision B's failed-restore note.

Spine Deferred rows closed: "What backlog 40 leaves open" (a restore after a OneNote restart, a restore into a protected section, and opening a cache-folder file without write sharing settled; other machines and builds stay open), and "Whether OneNote keeps a recording that `restore_from_journal` sends" (a restore from server-made copies kept the recording and it played; its sound stays open).
