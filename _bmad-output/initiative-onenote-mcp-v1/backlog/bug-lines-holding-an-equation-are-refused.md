---
id: 48
type: bug
title: "Lines holding an equation are refused"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# Lines holding an equation are refused

## Description

OneNote stores an equation inside the `one:T` as an HTML conditional comment: `<!--[if mathML]><math xmlns="http://www.w3.org/1998/Math/MathML" …>…</math><![endif]-->`. The HTML check refuses comments, so a line holding an equation can't be changed or copied, and a page holding one can't be restored from the journal: each is `InvalidArgument` (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code, one run). Resending the line unchanged passes.

## Acceptance Criteria

Expected: a line holding an equation can be changed (its other text) and copied, and a page holding one restores from the journal with the equation intact, while comments that aren't OneNote's MathML form stay refused.

Verify: unit tests on captured XML: the MathML conditional comment exactly as OneNote writes it passes, in an unchanged, changed and new `one:T` and in a restored page; a plain comment, a different conditional comment, or MathML carrying a URL or resource-loading markup is still refused. Live: on the hand-made math page in `MCP Test Throwaway Content`, change a line holding an equation, add a copy, and restore the page; the equation shows in OneNote after each.

## Boundaries

- Only OneNote's own MathML form is allowed; the plan sets how narrowly it is matched.
- Links are backlog 47; ink and Ink to Math aren't part of this bug.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/HtmlStopgap.cs`: `IsRefused` and the comment handling (`CommentEnd`)
- `src/OneNoteMcp.Xml/PageWriteScan.cs`: `HtmlProblems`
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.HtmlRefusal`
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs`: `Gate`
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description says a comment is refused)
- AD-7 `PageWrite` validation, "HTML" ("no `<!`… at every stage of entity decoding"), in the spine, and its Deferred row on double entity decoding

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the three refusals and the unchanged resend passing. Inferred: the refusal comes from the comment rule, since the stored form is a comment and nothing else in such a line is outside the allowlist.
- OneMore (commit `ca4dab8`, 2026-12-02 review): treats equations as opaque (`Helpers/Extensions/XElementExtensions.cs:457` `IsMathML`, `PageEditor.cs` leaves them untouched). Its "OneNote Defects" page records that a live selection spanning an equation makes `UpdatePageContent` corrupt the equation's CDATA. Lesson: pass an unchanged equation through untouched. Research note row 34.
