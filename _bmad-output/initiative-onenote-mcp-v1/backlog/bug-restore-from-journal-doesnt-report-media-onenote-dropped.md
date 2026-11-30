---
id: 35
type: bug
title: "restore_from_journal doesn't report a recording OneNote accepted but dropped"
parent: none
covers: [R5]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# restore_from_journal doesn't report a recording OneNote accepted but dropped

## Description

`restore_from_journal` doesn't check what OneNote kept. `CallAsync` of `RestoreFromJournalUseCase`'s nested `Restore` class (`src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs:324-371` at `6f65674`, before the fix) sends the content in one `UpdatePageContent` and builds `binaryMissing` from what it left out of the XML and, when OneNote refused the files, from the retry without them. It never re-reads the new page after a write that succeeds. So if OneNote accepts the XML but drops a recording (`one:MediaFile`) or other media in it, the restore answers `ok` with no `binaryMissing` for it.

Read from the code by backlog 34's reviews (2026-11-28), not observed. It predates backlog 34, and applies to attachments and images too.

Restoring a recording is untested live: `RestoreAttachmentProbe` (2026-11-13) covered a `one:InsertedFile` only.

Who waits: anyone who restores a page that holds a recording.

## Acceptance Criteria

Expected: a restore whose new page holds fewer recordings (or other media it sent) than were sent says so in `binaryMissing`, by kind, with counts only.

Verify: a unit test in which the new page reads back without a sent `one:MediaFile` gives `binaryMissing` with `1 media`, and the same for an attachment and an image; one in which everything is kept gives no warning; nothing is counted twice with what restore dropped or OneNote refused; a re-read that fails doesn't fail the restore; AD-8 says what was built; a sitting restores a page with a recording and records whether OneNote keeps it, and whether it plays.

## Boundaries

- Restore never retries its write because of what the re-read shows (AD-3, AD-8); the one empty-page retry stays as it is.
- Messages carry counts by kind, never IDs or content (AD-8, AD-21).
- No change to which files restore sends (`RestoreAttachments`).

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/bug-a-recordings-outline-changes-its-hash-on-every-read-plan.md` — backlog 34, whose reviews found it
- `_bmad-output/initiative-onenote-mcp-v1/backlog/bug-a-recordings-outline-changes-its-hash-on-every-read.md` — backlog 34's ticket
- AD-8 (restore, Binaries) in the spine; `src/OneNoteMcp.Xml/RestoredPage.cs`

## Notes

- 2026-11-30 01:52 UTC: the first live restore (build `3bee75e`) left the attachment and both recordings out before sending, so the `Verify:` sitting's questions stay open (spine Deferred; backlog 36).
- 2026-11-30, about 02:07 UTC, live recheck (build `ef5d559`): a restore kept a recording, with no false warning. On 2026-11-30 at 02:11 UTC Phill opened the restored page (the hierarchy showed it as the page being viewed) and its recording played for the 4 seconds he had recorded; it was of silence, so only that it plays for the right length is known, not its sound (one sample). The original page's recording was not played. (Spine Deferred.)
- Filed 2026-11-28; Phill chose to file it (Inbox, 2026-11-28, relayed by the main session).
- Whether the re-read reports under `binaryMissing` or a read-back warning of its own, and what it does in a protected section, is for the build to propose.
