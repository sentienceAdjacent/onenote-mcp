---
id: 45
type: bug
title: "Editing a block with tags fails without the tag definitions"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# Editing a block with tags fails without the tag definitions

## Description

`update_page_content` refuses, with `InvalidXml` (0x80042001), an Outline sent back exactly as `get_page_content` read it when an OE in it carries a `one:Tag` and the write doesn't also send that tag's `one:TagDef` (2026-12-01, measured, local throwaway notebook, the formatting demo page): the unchanged Outline was refused; with the six tagged OEs removed it went through; a new Outline holding one tagged OE was refused without its `TagDef` and accepted with it. The tool's description tells the model to send every OE of an Outline it changes, and says nothing about `TagDef`s, and the error's `userAction` only says to fix the XML. So any edit of a block holding a to-do, Important or other tag fails, and nothing names the cause.

## Acceptance Criteria

Expected: an edit of an Outline whose OEs carry tags succeeds when the model sends the Outline as read, without having to send `TagDef`s itself; or, if the plan decides the model must send them, the description and the error say so plainly.

Verify: unit tests on captured XML of a tagged page cover what the server adds or checks; live: on a page with each common tag (To Do open and done, Important, Question, Remember for later, Definition), an unchanged resend of the Outline, an edit of one tagged OE, and a new tagged OE each succeed, and the page reads back with the same tags.

## Boundaries

- The page's existing `TagDef`s are never changed by this; backlog 36's finding (a `TagDef` sent at a used index changes nothing) holds.
- Protected sections without a read grant keep AD-17's rules.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`; `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description)
- AD-7 `PageWrite` in the spine; OneMore's notes on tags and page XML (prior art)

## Notes

- Filed 2026-12-01 from the formatting demo page; Phill decided it is a bug and must be fixed before release (Inbox, 2026-12-01).
- Whether the same holds for `QuickStyleDef`s wasn't seen: an Outline resent without its styles went through in the same session.
- Only two captured fixture pages hold a tag, and no integration test writes to a tagged block.
