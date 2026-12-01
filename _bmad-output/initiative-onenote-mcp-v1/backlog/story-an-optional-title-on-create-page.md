---
id: 43
type: story
title: "An optional title on create_page"
parent: none
covers: [R4]
after: [37]
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# An optional title on create_page

## Description

Since backlog 37, a page write in a password-protected section with no read grant can't set a title, not even on a page the caller just created. Phill decided (Inbox, 2026-12-01, 37 Q2) to file a story for an optional `title` on `create_page`, set in the same call, so that a new page there can have one. The server then knows the page is its own, with no record of earlier creates and no look at a page that may be the user's.

Phill's step: be present for the live check on throwaway pages.

## Acceptance Criteria

- `create_page` with `title` makes the page and sets its title in the same call, in a plain section and in a protected one with the write grant alone.
- Without `title`, `create_page` behaves as today.
- A title that couldn't be set leaves the page in place and says so; the call never makes a second page.

Verify: unit tests on the FakeGateway show both cases, a title that fails after the create, and `title` with `parentPageId`; no message or log carries the title; a live check in a throwaway plain and a throwaway protected section shows the title in OneNote; AD-7, AD-14 (the contract and its snapshot), AD-17 and AD-21, the guide (recipe 7) and the README say what was built.

## Boundaries

- Writes only to the page the same call created. Backlog 37's refusal of a title in `update_page_content` stays.
- Returns nothing from inside a protected page, and needs no read grant for the title.
- The title is plain text.

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/bug-a-title-without-an-id-overwrites-a-protected-pages-title-plan.md`: the answer to Q2
- `src/OneNoteMcp.Core/UseCases/CreatePageUseCase.cs`; `RestoreFromJournalUseCase.cs`, which titles the page it creates
- AD-7 `Create`, AD-14, AD-17 and AD-21 in the spine

## Notes

- Filed 2026-12-01 from backlog 37.
- Open: `title` with `blankPageNoTitle` (refuse, or add a title line), and with `default`, whose template may hold a title of its own.
- Open: how markup characters are escaped, a length limit, line breaks, and an empty title (none, or refuse).
- Open: the user typing a title between the create and the write. The page's date, read between them under the write grant, goes to OneNote as in restore; what it catches for a page on screen isn't measured here.
- Open: the warning for a title not set, its wording, and the order with a subpage's placement (`subpageNotPlaced`).
- Open: whether `create_page` stays in the `Create` class with no journal entry.
