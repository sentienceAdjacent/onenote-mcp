---
title: 'Edits lose or refuse formatting without the page''s style and tag definitions'
type: 'bugfix'
ticket: '45'
created: '2026-12-02'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '0eed48d23f3c6b2e6ae97c1023c6e44f00266ae9'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `update_page_content` sends the caller's lines with their `quickStyleIndex` and `one:Tag@index` references but not the page's `one:QuickStyleDef`/`one:TagDef` they point at. OneNote then refuses a tagged line (`InvalidXml`) or, inferred from spike 46's t07 and matrix rows, silently resets a styled line to Normal. Editing any styled or tagged box is unsafe.

**Approach:** In `PageWrite` step 4, after validation and the `z` cut, the server inserts into the sent XML every `QuickStyleDef` and `TagDef` the sent content references and the sent XML lacks, copied from the step-3 piBasic read, by text span so every other byte stays. A reference the page doesn't define and the caller didn't send is refused before COM.

## Boundaries & Constraints

**Always:** definitions the caller sends are kept byte for byte; added ones are the read's elements unchanged, placed in schema order (TagDefs, then QuickStyleDefs, before any other root child); the read-back compares against the XML actually sent; refusals under `!NamesIds` give counts, never names (AD-21).

**Never:** change the page's existing definitions; renumber or remap indexes (44 is separate); touch `create_page`, `delete_page_content` or restore (restore already sends the read's definitions, `RestoredPage.Build`); retry a write.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Styled box resent | Outline OEs with `quickStyleIndex` 1–9, no defs; page defines 0–10 | Defs 1–9 inserted; write sent | none |
| Tagged line edited | OE with `Tag index="2"`, no TagDef; page defines 0–4 | TagDef 2 inserted | none |
| Caller sends a def | Def at index 3 sent, OE uses 3 and 5 | Sent def 3 kept as sent, 5 added | none |
| Undefined index | OE uses `quickStyleIndex="12"`; neither page nor XML defines 12 | Refused before COM | `InvalidArgument`, userAction names the missing definition kind and index |
| Nothing referenced | New Outline with no index attributes | XML unchanged | none |
| No read grant | Protected section without a read grant; sent content uses an index its XML doesn't define | Nothing added; refused before COM, as the guide says ("send the definitions your new content uses") | `InvalidArgument`, counts only |
| Title OE | `Title`'s OE uses `quickStyleIndex="0"` | PageTitle def added | none |

**Decisions (Phill, Inbox, 2026-12-02):** no read grant → refuse undefined references there, add nothing (Q1); keep the full plan despite ~2,070 tokens (Q3); live check before approval (Q2), result below.

**Live check (measured 2026-12-02, onenote-dev, throwaway notebook, section "Probe 45", two new pages each holding a copy of the Originals text page's styled box, 10 lines in 10 named styles):** resent as read **without** `QuickStyleDef`s → write ok, 9 `readBackDiffers`, all 10 lines became `p`, the page's definitions shrank to `0=p`. Resent **with** the page's `QuickStyleDef`s → write ok, no warnings, all 10 styles kept. The cause is confirmed. (Adding the box first renumbered its new definitions in first-use order with 7 warnings: that is 44.)

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `UpdatePageContentWrite.Validate()` (:547) runs `PageWriteCheck.Validate` (:549), then `sentXml = SentPositions.WithoutZ(xml)` (:575); `SentXml` (:477) goes to `UpdatePageContentAsync` (:682) and the read-back (:690). `BasicXml` (:95, read at :143) exists with or without a read grant; `NamesIds` (:118). Refusal pattern `Invalid(msg, userAction)` (:340). `ReadFirstUserAction` (:436-440) text mentions sending defs.
- `src/OneNoteMcp.Xml/SentPositions.cs` -- text-span edit pattern via `XmlPositions`; copy it for the insert.
- `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- XName statics (:104-109; no `TagDef`/`Tag` yet); `StyleIsItsQuickStyle` (:504-540) reads defs by `@index`.
- `src/OneNoteMcp.Xml/Schema/OneNoteApplication_2013.xsd:122-130` -- Page child order: TagDef*, QuickStyleDef*, then the rest.
- `src/OneNoteMcp.Xml/PageWriteScan.cs:35-38` -- no-grant allow-list already admits both defs.
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs:32,35` -- description (the `z` sentence is the model).
- `plugin/skills/guide/SKILL.md:145-155`, `plugin/skills/guide/references/page-writes.md:103` -- definitions and the Headings name list (no `blockquote`, no OneNote display names).
- Spine AD-4 (:139, :249) -- "the `z` cut is the one change the server makes to a caller's XML"; needs amending. AD-7 steps (:210-221).
- Tests: `tests/OneNoteMcp.Tests/PageWriteCheckTests.cs`, `UpdatePageContentToolTests.cs` (`gateway.UpdateCalls`), `FakeGateway.ReadFixture("synthetic/update-page-Basic.xml")` (defs 0,1; no TagDef).

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/SentDefinitions.cs` -- new: given sent XML and read XML, find every `quickStyleIndex` (any element) and `Tag@index` reference, return the sent text with missing defs inserted (text span, schema order) or the list of undefined references -- keeps bytes and the AD-4 rule intact
- [x] `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- call it after `WithoutZ`; refuse undefined references (`InvalidArgument`, counts under `!NamesIds`); update `ReadFirstUserAction` text -- wiring and message
- [x] `tests/OneNoteMcp.Tests/SentDefinitionsTests.cs` + a tagged/styled synthetic fixture -- the I/O matrix, byte preservation, schema order, sent defs untouched
- [x] `tests/OneNoteMcp.Tests/UpdatePageContentToolTests.cs` -- end to end: `UpdateCalls` XML carries the added defs; undefined index refused with no COM call; no-grant case refused with counts only
- [x] `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs`, `plugin/skills/guide/SKILL.md`, `plugin/skills/guide/references/page-writes.md` -- say the server adds the page's definitions; map OneNote's names (Title, Heading 1–6, Citation, Quote, Code, Normal) to `PageTitle`, `h1`–`h6`, `cite`, `blockquote`, `code`, `p`
- [x] Spine AD-4 (:139, :249) and AD-7 step 4 -- amend the "one change" wording to name the definitions insert; Fable review (low) before Phill's sign-off
- [x] `_bmad-output/initiative-onenote-mcp-v1/epic-read-only-release/research-onemore-lessons.md` -- row 31 "Affects": note it is applied

**Acceptance Criteria:**
- Given spike 46's text page (fresh copy of Originals), when its styled box is resent unchanged and with one line made bold, then all 10 named styles survive and no `quickStyleIndex` `readBackDiffers` is raised.
- Given the Tags page, when the tagged box is resent, one tagged line edited, and a new tagged line added, then each write succeeds with tags intact; also tags nested in lists and table cells, a custom tag, two tags on one line.
- Given the packed plugin, when spike 46's Claude tasks t02, t03, t07, t08, t11, t13 rerun, then each passes.

## Implementation Notes

- 2026-12-02 build: `SentDefinitions.Complete(sent, read?)` returns the text with definitions added, or the undefined references (then nothing is added). Added definitions go just before the root's next element (TagDefs before the first non-TagDef child, QuickStyleDefs before the first child that is neither), so the caller's whitespace stays put; indexes compare as numbers (`"07"` = `7`); a read definition is re-prefixed only when the sent root uses another prefix for the 2013 namespace. `PageWrite` passes the read only when `NamesIds`; the refusal with a grant names up to 20 missing definitions in `userAction`, without one it gives a count and the constant `UndefinedWithoutReadGrantUserAction`.
- Two existing tests (`FreshEdit_…`, `OeRemoved_ByName_IsOk`) asserted the exact sent text; they now expect the basic page's `QuickStyleDef` 1 inserted.
- Spine AD-4 and AD-7 amended in the worktree; its Fable review (low) and Phill's sign-off are still to do, so that task stays open. No memlog entry was added.

### Live acceptance checks (2026-12-02, onenote-dev on commit 9b36c47, "Run 45" = fresh copy of Originals, sent without definitions as a model would)
- Text and Styles, styled box resent unchanged: ok, all 10 styles kept, other boxes unchanged; 4 readBackDiffers on this first write (44's renumbering).
- Same box, first line made bold: ok, no warnings, styles kept, bold present (true).
- Tags page tagged box resent: ok, no warnings, all 22 tags kept. One tagged line's text edited: ok, tags kept. New tagged line added: ok, the new To Do tag present, the rest unchanged.
- Lists page, two tagged boxes (numbered and bulleted to-do) resent: ok, tags and styles kept; 3 readBackDiffers each on the first write (44), none on a second resend.
- Tables page, tagged table box resent: ok, tags kept; readBackDiffers are OEs re-created under new IDs (52), 2 on a second resend.
- Spike 46's Claude tasks on the packed plugin from this branch (default model, 2026-12-02, summary claude-tasks-20261202-160727.jsonl): all six changes landed as asked and every other style and tag stayed: t02 new To Do added; t03 to-do ticked; t07 Citation line bold; t08 Quote line highlighted; t11 Code line now Heading 2 (a style change, which also works now); t13 Important tag added. Each run then hit its $1 budget while re-checking, after its write; about $6.2 in total.

## Plan Change Log

## Review Triage Log

### Pass 1 (quick lens, 2026-12-02): 1 low, 4 false/rejected

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | page-writes.md: new "Styles and note tags" bullet runs into the next bullet | low | patch | grep shows `…the Outlines).- \`one:T\` holds HTML` on one line; fixed by re-engaging the implementer |
| 2 | Sending only referenced definitions may strip styles from unsent Outlines | false | reject | Live check 2026-12-02 (onenote-dev, "Probe 45", page C): two boxes (h1–h6; PageTitle, cite, blockquote, code); resent box 1 with only its 6 definitions → write ok, no warnings, box 2 kept all 4 styles, the page kept all 10 definitions |
| 3 | `XmlReads.Readable` label blames GetPageContent for a caller-XML parse error | low | reject | Unreachable today: `PageWriteCheck.Validate` and `SentPositions.WithoutZ` parse the same text first; a relabel would add branching for a path no caller meets |
| 4 | Spine amendment's Fable review and sign-off pending | false | reject | Not a defect: a plan task still open; run before step 5's sign-off |
| 5 | No-grant advice: a sent definition at a used index gets a new index, so lines may point at the wrong style | false | reject | Measured 2026-12-01 (44's description) and today (page A/B adds): OneNote renumbers in first-use order and each OE keeps the style it was sent with, matched by name; lines don't point at the wrong style. The warning noise is 44 |

## Design Notes

Insert, don't rebuild: parse to find references and the insertion offset, then splice the read's definition text into the original string (as `SentPositions.WithoutZ` does for `z`), so the caller's bytes, journal snapshot and read-back stay faithful. OneMore sends every definition on every write (research note row 31); we add only the referenced ones, which keeps the write minimal and leaves unrelated definitions alone.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live checks in the acceptance criteria, run by the main session on the throwaway notebook after Phill reconnects `/mcp`.
