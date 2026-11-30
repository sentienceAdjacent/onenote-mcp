---
id: 36
type: spike
title: "May restore also send OneNote's own cache-folder copies?"
parent: none
covers: [R5]
after: [35]
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# May restore also send OneNote's own cache-folder copies?

## Description

`restore_from_journal` sends an attachment or recording only when its `pathCache` is a `{GUID}.bin` file directly in the user's temp folder (`RestoreAttachments.Keeps`; AD-8 Binaries, 2.11 plan Q2, Phill, 2026-11-12). On 2026-11-30 (01:52 UTC, build `3bee75e`), OneNote reported copies named like `000007SM.bin` in OneNote's cache folder instead, and a restore left out 1 attachment and 2 media. The files were seen on disk at 01:53 UTC, about 30 s after the restore (the main session's check), not at the restore itself. The question: may restore also send those copies, and under which rule? Not decided here.

The safety question, to be answered point by point:

- **Which folder exactly.** How OneNote's cache path is found on a machine (fixed by version, a setting, the registry), and that a setting, a policy or a OneNote version can move it. A wrong guess either restores nothing or widens what may be read. Whether a read of the folder's location can itself be steered by someone else.
- **Which file names.** Eight characters and `.bin`, not a GUID; which characters, whether the pattern is stable, and whether other OneNote data in that folder matches it (the folder may hold OneNote's cache of every notebook, protected sections included: inferred, not checked).
- **Links and reparse points.** The file and the folder both go through `FilePathGate.Canonical`, as now: no network or device path, no link out of the folder; a cache folder that is itself a link or is redirected.
- **Whose file it is.** Whether a cache file can be proven to belong to this page. A short name may be reused for another page's file after the entry was saved (inferred, not measured), so a restore could attach another page's content, or the wrong bytes; a password-protected section's content too (AD-21; inferred, not checked). A GUID name makes that unlikely; an eight-character one doesn't.
- **A forged path.** An entry's `pathCache` can be pointed at another file by whoever can edit the journal. The present rule limits that to OneNote's temporary copies; the cache folder would widen it.
- **What it changes.** AD-8's Q2 rule (Phill, 2026-11-12), including "it only ever sends OneNote's own temp copies"; also whether the README's and guide's account of the temporary copies needs the second form. They describe only `{GUID}.bin` in the temp folder today.

Also unknown: what decides which form OneNote reports (seen: `{GUID}.bin` before a OneNote restart on 2026-11-28, the cache folder on 2026-11-30 at 01:52 UTC, and at about 02:06 UTC both at once on one page: a fresh recording's in the temp folder, a dropped .wav's in the cache folder), how long a cache copy lives, and whether OneNote accepts one as `pathCache`.

Who waits: anyone who restores a page whose attachment or recording OneNote reports from its cache folder.

## Acceptance Criteria

Verify: a findings doc beside this ticket answers each point above, with what was measured and what was inferred, states the strongest case against allowing it, and recommends yes or no with the exact rule; Phill's decision is a dated memlog line, and AD-8 Binaries and the Deferred row say it. If yes, a story is filed for the build.

## Boundaries

- No product code change, and no change to `RestoreAttachments` here.
- Read-only on OneNote's cache folder; any live step is on a throwaway page in the test notebook, with Phill's agreement.
- No user path, file content or notebook name in the findings.

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/bug-restore-from-journal-doesnt-report-media-onenote-dropped.md` — backlog 35, whose live restore found it
- AD-8 (restore, Binaries), AD-7 (file paths), AD-21 in the spine, and the Deferred rows on a restored recording and on `one:MediaFile@pathCache`
- `src/OneNoteMcp.Core/Journal/RestoreAttachments.cs`, `src/OneNoteMcp.Core/Writes/FilePathGate.cs`

## Notes

- Filed 2026-11-29 (local) at Phill's request (Inbox, relayed by the main session).
