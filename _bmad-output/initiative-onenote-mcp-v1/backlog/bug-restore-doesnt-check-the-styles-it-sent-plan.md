---
title: "Restore checks the styles it sent"
type: 'bugfix'
ticket: '61'
created: '2026-12-03'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '9b517d5b2d13a3e3e4a14ff0fe1e2a5197a17a4b'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `restore_from_journal` re-reads the new page only to count binaries, so a style OneNote changed during the restore (for example `#538135` restored as `#7BB955` with 59's setting off, measured 2026-12-03) gives no warning.

**Approach:** Compare the restored page's OE styles with the XML restore last sent (the retry's when it ran), pairing Outlines and OEs by position because `Build` strips every `objectID`, using ticket 60's style comparison, and report differences as warnings.

## Boundaries & Constraints

**Always:** compare against the XML sent, never the journal entry; only an OE's `style` and `quickStyleIndex` (the Title's OE included); 60's comparison and the `StyleIsItsQuickStyle` exemption; an Outline whose OE count differs is reported once and its OEs not compared; a protected entry's messages carry counts only, never values; every restored page is re-read once (Phill, Inbox, 2026-12-03: one extra `GetPageContent` for a page with no image, attachment or media file; the binary re-read is that same read); the restore's result always stands.

**Never:** ink, images, files or other attributes (today's checks stay); span colours inside the text; failing the restore.

## I/O & Edge-Case Matrix

| Scenario | State | Expected |
|---|---|---|
| Colour changed | one OE sent `color:#538135`, read back `color:#7BB955` | one warning naming the property, both values and the line's position (Outline n, line m) |
| Identical | styles read back as sent (OneNote's added font defaults included) | no warning |
| Quick style | `style` equal to its QuickStyleDef dropped on read-back | no warning |
| OE count differs | an Outline came back with another OE count | one warning for that Outline; its OEs not compared |
| Outline count differs | fewer or more Outlines read back | one warning; Outlines paired up to the shorter count |
| Retry ran | first write refused files, retry without files | compared against the retry's XML |
| Protected entry | entry from a protected section | counts only, no values |
| Re-read failed | | `readBackFailed` as today; no style warning |

## Decisions (Phill, Inbox, 2026-12-03)

- Q1: reuse `readBackDiffers`; no new warning code.
- After the build: re-read every restored page once, text-only pages included, so the style check covers them (spine AD-8 change).

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- add a public `CompareRestored(sentXml, afterXml)`: pair Title OE and top-level Outlines by document order, reuse `Walk` (:492, already positional) and `CompareAttributes` (:530) restricted to `style`/`quickStyleIndex`; report by position (new `ReadBackDiff` fields `OutlineIndex`, `OeIndex`, null elsewhere) and an outline-count diff. `CompareReadBack` (:353) pairs by objectID and can't be reused.
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs` -- `AfterCallAsync` (:393-424) / `LostAsync` (:446-450): keep the after XML from the existing re-read (the recheck's when it ran) and call `CompareRestored(written.Xml, after)`; `Warnings` (:479-530) appends them; `IsProtected` (:140) selects counts only.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `ReadBackWarnings` (:841), `CountsOnly` (:904), `AttributeDiffersMessage` (:888): extract a static renderer taking `(pageId, namesIds, diffs)` both callers use; restore's diffs name position instead of an `objectID`.
- `src/OneNoteMcp.Server/Tools/RestoreFromJournalTool.cs`, `plugin/skills/guide/SKILL.md`, `references/page-writes.md` -- say restore may warn `readBackDiffers`.
- Spine AD-8 `restore_from_journal` -- one sentence on the style check (Fable review, Phill's approval).
- Tests: `tests/OneNoteMcp.Tests/RestoreFromJournalToolTests.cs` (`kept` function :70-90, `OneNoteDrops` :780, `EntryAsync` :1413 with protection), `PageWriteCheckTests.cs` for `CompareRestored`.

## Tasks & Acceptance

**Execution:**
- [x] `PageWriteCheck.cs` -- `CompareRestored` and the position fields.
- [x] `PageWrite.cs` -- shared static renderer; no change to `update_page_content`'s messages.
- [x] `RestoreFromJournalUseCase.cs` -- compare after the existing re-read; append warnings; counts only when protected.
- [x] Tool description, `SKILL.md`, `page-writes.md`, spine AD-8.
- [x] Tests -- every matrix row.

**Acceptance Criteria:**
- Given the matrix rows, when the unit tests run, then each behaves as listed.
- Given an unchanged `update_page_content` test suite, when it runs, then its messages are unchanged.

## Design Notes

Position pairing is safe because restore writes a new page no one else has seen; a concurrent edit between write and re-read is the only way positions shift, and that reads as an OE-count diff.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass


## Plan Change Log

- 2026-12-03 (Phill renegotiated the intent, Inbox): restore re-read only pages that sent an image, attachment or media file, so a text-only page got no style check. Now every restored page is re-read once; `NoBinarySent_IsNotReRead` became a read-once test; `readBackFailed`'s text names styles; spine AD-8's "A write that sent none of the three isn't re-read" changed. KEEP: `CompareRestored`, the shared renderer and every existing test.

## Review Triage Log

### Pass 1 (quick lens, 2026-12-03): medium 2, low 3

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | A CompareRestored exception drops binaryMissing and reports "couldn't be re-read" | medium | patch | AfterCallAsync l.405/422 call StyleWarnings unguarded; WritePipeline sends any exception to AfterCallFailed. Caught inside StyleWarnings. |
| 2 | CountsOnly counts a title OE-count diff as an Outline | low | patch | OeCountDiffers with InTitle has no OutlineIndex; CountsOnly labels all as Outlines. |
| 3 | readBackFailed userAction names images/recordings on a text-only page | low | patch | The message is conditional, the userAction isn't. |
| 4 | Restore's readBackDiffers carry update_page_content's userAction | medium | patch | Shared renderer uses ReadBackUserAction; restore's other warnings say not to restore again. |
| 5 | AD-8 doesn't say the title is compared only when one was sent | low | spine | Sent to Phill with Fable's spine findings. |
