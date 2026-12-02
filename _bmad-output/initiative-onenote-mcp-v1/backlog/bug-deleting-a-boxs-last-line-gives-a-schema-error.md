---
id: 51
type: bug
title: "Deleting a box's last line gives a schema error"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
---

# Deleting a box's last line gives a schema error

## Description

Sending an Outline with its only OE named in `removeObjectIds` is refused by the server's schema check: "doesn't match the OneNote 2013 schema at line 1, position N (one:OEChildren)" (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code, one run). The cause is right (an Outline can't be empty), but the message doesn't say what to do: the whole box should be deleted with `delete_page_content`.

## Acceptance Criteria

Expected: removing every OE of a sent Outline is refused before the schema check with `InvalidArgument` and a `userAction` saying to delete the whole box with `delete_page_content` (its Outline `objectID`).

Verify: unit tests: an Outline whose only OE (or every OE) is in `removeObjectIds` gives that refusal; removing some OEs still passes. Live: on a one-line box in `MCP Test Throwaway Content`, the refusal names `delete_page_content`, and following it deletes the box.

## Boundaries

- No automatic switch to `delete_page_content`; the model is told, the user's change stays explicit.
- Other schema errors keep today's message.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `Validate` (runs `SchemaValidation.Problems`, then the `removeObjectIds` checks)
- `src/OneNoteMcp.Xml/SchemaValidation.cs`: `Problems`
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.Refusal` (the schema message) and `DeletePageContentWrite`
- `plugin/skills/guide/references/page-writes.md`, recipe 3 (Remove content)
- AD-7 `PageWrite` validation and AD-16 (schema gate) in the spine

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the schema refusal, once.
