---
id: 37
type: bug
title: "A title without an ID overwrites a protected page's title"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# A title without an ID overwrites a protected page's title

## Description

In a password-protected section, with the notebook's write grant and no read grant, `update_page_content` with a `one:Title` that carries no `objectID` replaced the title the user had typed. It answered `ok` with `noBasis` and `readBackWithheld` (backlog 28, L2, 2026-12-01: measured, and seen by Phill; one run, local). AD-17 says such a write can only add new content. The check looks for hashes, `removeObjectIds` and any `objectID`, and has no rule for a title.

Other page-level items that carry no ID pass the same check and haven't been tried: `one:Page` attributes such as `dateTime` and `pageLevel`, `PageSettings`, `Meta`, `TagDef`, `QuickStyleDef`, `MeetingInfo`, `MediaPlaylist` and `XPSFile`.

Phill's step: be present for the live check on a throwaway protected page.

## Acceptance Criteria

Expected: in a protected section with no read grant held at the call's start, a page write can't replace the page's title, and the other page-level items without an ID are checked, each with a recorded answer on whether it can change what is already on the page.

Verify: unit tests on the FakeGateway show an ID-less `one:Title` can't replace an existing title without a read grant (refused, or as the plan decides for a page just created), and unchanged behaviour with one; `restore_from_journal` still titles the page it creates; the live step repeats L2 and the title stays; the other items' answers are recorded in the plan, and AD-17 says what such a write can do.

## Boundaries

- Never reads a protected page's content without a grant, except as the write pipeline does now.
- No change outside protected sections, or with a read grant.
- `restore_from_journal`, which sends an ID-less title to the page it creates, keeps working, in protected sections too.

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-a-protected-page-s-date-without-a-read-grant-findings.md`: the findings, and Phill's decisions (2026-12-01): L2, and "Page-level items sent without an ID"
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`, `CheckWithoutReadGrant`; `src/OneNoteMcp.Xml/PageWriteCheck.cs` and `PageWriteScan.cs`
- AD-7 `PageWrite`, AD-17 and AD-21 in the spine

## Notes

- Filed 2026-12-01 from backlog 28; Phill decided it is a bug (Inbox, 2026-12-01).
- Answered (2026-12-01): the error code is `ReadNotGranted`, with the page write's reworded `userAction`.
- Answered (Phill, 2026-12-01): titling a page the caller has just created there is refused too; an optional `title` on `create_page` is backlog 43.
- Answered (Phill, 2026-12-01): the other items are refused whatever the measurement shows, except `QuickStyleDef` and `TagDef`, which stay allowed. The live check's step 2 still records what each does.
- Backlog 38 lists every page's ID, which would widen this to every page of the section (inferred), so Phill put 37 before 38 (2026-12-01).
