---
id: 49
type: bug
title: "An unchanged attachment or recording asks for its file path"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# An unchanged attachment or recording asks for its file path

## Description

A box holding an attachment (`one:InsertedFile`, attributes `pathCache`, `pathSource`, `preferredName`) or a recording (`one:MediaFile`, same attributes), sent back by `update_page_content` exactly as `get_page_content` read it, is refused with `WriteNotGranted` ("names 1 file path(s) the user hasn't confirmed") on a client that shows no dialogs (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code, one run). On a client that shows them, the user would be asked about a file that is already on the page. The tool's description says a path already on that same element counts as already there.

Suspect (inferred, not checked): `pathSource` isn't treated as already present. Also seen: `restore_from_journal` drops the attachment's `pathSource`.

## Acceptance Criteria

Expected: an attachment or recording resent exactly as read raises no dialog and no `WriteNotGranted`; a new, changed or moved file path still does.

Verify: unit tests on captured XML of a page with an attachment and a recording: an unchanged resend gives no new path (`pathSource` and `pathCache` both); a changed `pathSource`, a file moved to another OE, and a new `InsertedFile` each still count as new. Live: on the hand-made attachment and recording pages in `MCP Test Throwaway Content`, resend each box unchanged with no dialog and no warning, and edit a typed line beside each.

## Boundaries

- The file-path gate's rules for new paths (canonical form, network and device refusals, the dialog) are unchanged.
- The `pathCache` exemption for values this server returned (AD-7) stays as it is.
- Whether restore dropping `pathSource` is by design is checked, not changed, unless the plan finds it wrong.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/PageWriteScan.cs`: `FilePaths`, `NewFilePaths` (with `Key`, `Holder` and `Owner`: a file element without an `objectID` belongs to the OE holding it)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.AuthorizeAsync`, `Validate` and `Unconfirmed`
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description: "isn't already on that same element")
- `src/OneNoteMcp.Xml/RestoredPage.cs`: `Build` removes `pathSource` from every `InsertedFile` and `MediaFile` (read: its doc comment says so), so the restore part may be by design
- AD-7 `PageWrite` validation, "File paths are user-gated" and "`pathCache` values the server returned aren't new", in the spine
- Backlog 35 (restore and media OneNote dropped) and backlog 40 (the journal keeps copies of attachments and recordings)

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the `WriteNotGranted` on an unchanged resend, for both kinds. Inferred: the `pathSource` suspicion. Read, from the code: `RestoredPage.Build` removes `pathSource` on purpose; whether that came from backlog 35 wasn't checked.
- OneMore (commit `ca4dab8`, 2026-12-02 review): before writing it drops top-level page parts whose hash hasn't changed (`Models/Page.cs` `OptimizeForSave`), so an untouched attachment is never resent; and it refuses to write while a recording is in progress (`HasActiveMedia`). Option for the plan: leave unchanged `InsertedFile`/`MediaFile` out of the write. Research note row 32.
- 2026-12-02 live check (measured): through the server, the attachment box on the "Images and files" page and the recording box on the "Recording" page (copies of the hand-made pages, section Run of `MCP Test Throwaway Content`), resent exactly as read, raised no dialog and no `WriteNotGranted`. The spike's rig wrote without `IssuedPathCaches`, so every resent `pathCache` looked new. Phill chose the small fix (Inbox, 2026-12-02): the rig keeps that memory, a unit test locks in the unchanged resend, and the finding is recorded here and in the spike findings doc. No server change. Not run live: editing a typed line beside each box (the unit test `TextBesideARecording_IsWrittenOnAFreshBasis_ThoughOneNoteRenamedItsTempCopy` covers it). Restore dropping `pathSource` checked (read, `RestoredPage.cs` doc comment; AD-8, 2.11 plan Q2 and Q4): by design, since a restored copy keeps only OneNote's own temp copy and restore never asks about a file path; unchanged. "Still counts as new" is covered by existing tests in `PageWriteSecurityTests.cs` (`NewFilePaths_OnlyAPathUnchangedOnTheSameExistingElement_IsExempt`, `AFileElementWithoutObjectId_BelongsToTheOeHoldingIt`, `APathCacheTheServerIssued_IsNotNew_OnlyOnTheSameOeThatStillHoldsTheFile`), on hand-written XML rather than captured pages.
