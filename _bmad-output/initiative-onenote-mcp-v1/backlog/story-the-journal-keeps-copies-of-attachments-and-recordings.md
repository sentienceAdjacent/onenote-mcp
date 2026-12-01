---
id: 40
type: story
title: "The journal keeps copies of attachments and recordings"
parent: none
covers: [R5]
after: [36]
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# The journal keeps copies of attachments and recordings

## Description

A journal entry holds a page's images and ink but not its attachments and recordings, and restore finds those only while OneNote's own copy is in the temp folder. After a OneNote restart, two files were reported from OneNote's cache folder instead, which restore doesn't send (backlog 36, 2026-12-01, one run; three files on 2026-11-30). Phill decided (Inbox, 2026-12-01): the journal keeps a copy of attachments and recordings when it saves an entry, for deletes and whole-page replacement only, on plain pages and on pages in protected sections, so they can be restored.

Phill's step: be present for the live check on throwaway pages, plain and protected, and open the restored files.

## Acceptance Criteria

- An entry saved for a delete or a whole-page replacement keeps the page's attachments and recordings; other writes keep none.
- A protected page's copies are DPAPI-encrypted, as its entry is.
- At most 50 MB per file and 200 MB per entry. A file over a limit is left out and counted, and the write still goes through.
- Copies hold at most 500 MB together. Over it, new files are left out and counted, and copies never push out other entries.
- `restore_from_journal` brings the kept files back, and counts what it couldn't.

Verify: unit tests on the FakeGateway show each criterion, the limits at their edges and an older entry still restored as today; a live check deletes a throwaway page with an attachment and a recording, restores it, and the files open with the right hashes, after a OneNote restart too, and the same on a throwaway protected page; AD-7, AD-8, AD-10 and AD-21 in the spine, and the README and guide, say what was built, the third form of `pathCache` (backlog 36) included.

## Boundaries

- Restore never sends a path in OneNote's cache folder (Phill, 2026-12-01).
- Never sends `pathSource` from an entry, and nothing a page's author named is read.
- The copies stay on this PC and are removed by `uninstall --purge`, as the journal is.

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-may-restore-send-onenotes-own-cache-folder-copies-findings.md`: the findings, "Copy at save, in more detail", and Phill's decisions 1 to 4 (2026-12-01)
- AD-7 (file paths), AD-8 (Attachment copies, Binaries), AD-10, AD-18 and AD-21 in the spine
- `src/OneNoteMcp.Core/Journal/PageSnapshot.cs`, `JournalStore.cs`, `JournalPruner.cs`, `RestoreAttachments.cs`; `src/OneNoteMcp.Xml/RestoredPage.cs`; the `uninstall` CLI

## Notes

- Filed 2026-12-01 from backlog 36. The recommended limits were 10 and 25 MB; Phill chose 50 and 200.
- Open: how the 500 MB cap is enforced at save (a running total read under the write lock, a free-disk check). `JournalPruner` runs only at startup and daily.
- Open: how copies count against `journal.maxSizeMB`, whose pruning would push out entries if they counted as entries do now.
- Open: which operations are "deletes and whole-page replacement". `update_page_content` changes Outlines and has no whole-page form; `delete_page_content` removes one Outline; `delete_hierarchy_object` on a page keeps it in the recycle bin.
- Open: a copy that fails for another reason (the findings suggested left out and counted; a section's permanent delete is refused when its backup fails, AD-7).
- The live check's protected page can only be deleted permanently (a soft delete is `NotSupported` there), which needs the stored permanent-delete grant, and the section's read grant once backlog 38 is built: plan the sitting for it.
- Open: where a copy is stored (a file beside the entry, as a backup is, was the findings' idea), what links it to its element, and pruning it with its entry.
- Open: which forms of `pathCache` a copy is read from. A read may return a path a writer sent (backlog 36, 2a). The cache folder's place can't be read from OneNote or a known registry value here.
- Open: how a copy is sent at restore. A server-made `{GUID}.bin` in the temp folder was accepted and kept (one run each, attachment and media file); not yet by a restore, nor into a protected section.
- Open: the time the copying adds under the machine-wide write lock (AD-18), and the memory a 50 MB DPAPI blob takes.
- Not filed: a recovery exception the user starts, sending a cache-folder path (Phill's idea, 2026-12-01).
