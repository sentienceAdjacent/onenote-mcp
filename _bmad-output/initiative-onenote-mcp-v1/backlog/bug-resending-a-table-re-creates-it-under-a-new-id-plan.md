---
title: 'Resending a table re-creates it under a new ID'
type: 'bugfix'
ticket: '52'
created: '2026-12-03'
status: 'built'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: 'cd9597d2bf7dc07010e2bfa9a84fd05cd4338cdc'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Every `update_page_content` that sends an Outline holding a table makes OneNote give the OE that holds the `one:Table` a new `objectID`, even when nothing changed (spike 46). The write warns `readBackDiffers` with "OneNote deleted it and re-created it", and the `userAction` says to re-read and see what OneNote kept. That reads like a failed write, and a model that held the old ID is lost.

**Approach:** (Phill, Inbox 2026-12-03: "Clear warning text only"; plan approved.) When the re-created OE holds a `one:Table`, the `readBackDiffers` message says this is expected, that the content was kept, and its `userAction` says to use the new objectID from now on (also in `meta.basis`), with no re-read. The tool description and the guide say the same. No new result fields or codes.

</frozen-after-approval>

## Investigation (measured 2026-12-03)

- On the throwaway page "Backlog 50 check" in Run, through the dev server (main with 50): a 2x2 table was added, then its Outline was resent exactly as read. The write was ok, with one `readBackDiffers`: only the OE holding the table came back under a new ID. The `one:Table`, both `one:Row`s, all four `one:Cell`s, the four OEs in the cells, the Outline and the line above the table all kept their IDs.
- The warning already names the new ID ("came back as {new}"), and `meta.basis.elementHashes` comes from the re-read, so it holds the new ID. What's missing is that the result doesn't say this is expected, and the advice sends the model to re-read.
- Code: the read-back walks sent and returned OEs by position (`PageWriteCheck.Walk`, `src/OneNoteMcp.Xml/PageWriteCheck.cs:479`), and `ObjectIdChanged` carries `NewObjectId`. The text is in `UpdatePageContentWrite.ReadBackWarnings` (`src/OneNoteMcp.Core/Writes/PageWrite.cs:837`), and the count-only form (no read grant) in `CountsOnly`.

## Implementation Notes

Oneshot: about 50 lines for the first choice.

- `PageWrite.cs` `ReadBackWarnings`: for an `ObjectIdChanged` whose sent OE holds a `one:Table` as a direct child, use the expected-change text and its own `userAction` (a new constant). Every other `ObjectIdChanged` keeps today's text. Finding the OE: the diff names the sent ID; look it up in `SentXml`, or add a flag to `ReadBackDiff` in `PageWriteCheck` (preferred: the walker has the element).
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs`: the description's `readBackDiffers` line gains "an OE holding a table always comes back under a new objectID: expected, use the new one".
- `plugin/skills/guide/SKILL.md` (Tables) and `references/page-writes.md` (Page XML for a write): the same, in one sentence each.
- Spine: one line in AD-7's `PageWrite` read-back, with the measurement. It gets a Fable review (model fable, effort low).
- Tests: `PageWriteCheckTests` (the flag) and `UpdatePageContentToolTests` (an Outline with a table OE resent and re-created: the expected-change text and `userAction`; a plain OE re-created keeps today's text; count-only wording).

## Built

- `PageWriteCheck`: `ReadBackDiff.HoldsTable`, set by the walker when the sent OE has a `one:Table` child.
- `PageWrite.cs`: the `ObjectIdChanged` warning for a table OE says it's expected and uses `TableOeUserAction`; Other OEs keep today's text.
- Tool description, guide (Tables) and `page-writes.md`, and the spine's read-back list (AD-7) say the same.
- Tests: `PageWriteCheckTests` (the flag) and an `UpdatePageContentToolTests` theory (table OE: expected text and `TableOeUserAction`; plain OE: today's text). A flag test for a table gone on the read-back side.

## Review Triage Log

Quick lens, one pass: 0 high, 1 medium, 5 low, 0 false. All patched.
- medium: `HoldsTable` looked at the sent OE only; it now needs the table on the read-back side too (new flag test).
- low: the count-only split was dead code (no objectID is sent without a read grant, `CheckWithoutReadGrant`); reverted, so no test needed.
- low: the message claimed the table's rows and cells kept their IDs, which the read-back doesn't check; removed.
- low: the guide's `readBackDiffers` row said to tell the user; now not for the expected table case.
- low: "always" in the docs; now "sent with its objectID".
- low: missing count-only test; moot after the revert.

Fable review (model fable, effort low) of the spine change: 4 findings already fixed above; of the rest Phill chose (Inbox 2026-12-03) F2–F7, not F1 (expected warnings share the 20-per-code cap). Fixed: measured vs not measured in the spine; "built and unit-tested; live check pending"; a Deferred row; a test on the captured `table-Basic.xml`; the old ID's `UnknownObjectId` in the guide; the spine aside moved into its own sub-bullet with "no new result field or warning code".

## Live Check

Live check (2026-12-03, dev server on 52's branch, Run › Tables, first table box): resent unchanged, ok with one `readBackDiffers` saying the table's OE came back under a new ID as expected, and the no-re-read advice; then one cell changed ("(52 check)" added) using that new ID and the write's `meta.basis`, with no re-read: ok, the text landed, and the OE got another new ID with the same expected text.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Live (main session, dev server on this branch):** on the hand-made tables page in `MCP Test Throwaway Content`, resend a table's box unchanged, then change one cell using the new ID from the result: both writes are ok, the warning reads as expected, and the second needs no re-read.
