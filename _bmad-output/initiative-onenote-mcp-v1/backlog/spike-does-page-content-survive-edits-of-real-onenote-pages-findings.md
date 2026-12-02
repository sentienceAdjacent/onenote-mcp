---
title: 'Findings: does page content survive edits of real OneNote pages?'
type: 'spike-findings'
findings_for: '46'
status: 'final'
created: '2026-12-01'
machine: 'Matrix at commit a382840 (re-read the basis after a refused write); Claude tasks at 5c9d89a with the packed plugin onenote-0.11.0-rc.1-win-x64.zip; OneNote desktop build not recorded in either log.'
evidence: 'content-survival-20261202-030949.jsonl (the clean matrix run), its snapshot before-matrix-2.json, and claude-tasks-20261202-032503.jsonl with its folder of streams, all in the test probes folder outside the repo. The earlier content-survival-20261202-030520.jsonl is void (see How it ran). This doc names content kinds and codes only: no page text, notebook names other than the throwaway''s, author names, paths or account IDs.'
---

# Findings: does page content survive edits of real OneNote pages?

**Status: final.** Phill approved it on 2026-12-02. Every cell is filled from the clean run, the integration rerun's result is below, and the Fable final review's fixes are applied.

**Correction, 2026-12-02 (after Phill's approval).** While refining 44 and 55, the Claude-task snapshots and streams showed that task t07 ("make the line in the Citation style bold") reset every styled line of the text page's first box to Normal. Snapshots before t07 show the box's 10 lines in 10 named styles (`h1`–`h6`, `PageTitle`, `cite`, `blockquote`, `code`); after it, all 10 are `p` (measured, `content-snapshots` t07 before and after). Claude had sent each line with the `quickStyleIndex` it read but no `QuickStyleDef`s (measured, t07's stream). The matrix shows the same: after the unchanged resend of that box, the change probe found its first line already `p` (measured, the clean run's change row). So the 9 `readBackDiffers` there were true, not renumbering. This is 45, widened to style definitions. 44 is narrowed back to new styles, and 55 is withdrawn: t08 and t11 ran on the flattened page, and Claude was right that it had no Quote or Code line. Inferred, not yet tested live: OneNote resets a line to Normal when the write lacks its `QuickStyleDef`. The rows below are corrected in place, each marked "corrected".

Labels: **measured** is from the probe log or the Claude-task summary; **seen** is what Phill saw; **read** is from the code (file:line); **inferred** is reasoned from those. Causes come from the coordinator's diagnosis on `Run` (measured, 2026-12-01) unless marked inferred.

## How it ran

- **Pages:** Phill's hand-made pages in the local throwaway `MCP Test Throwaway Content`, section `Run` (a OneNote copy of `Originals`, which is never edited). 14 pages; four of them (colour and rule lines, the subpage parent, the subpage and the sub-subpage) have no Outline.
- **Matrix:** `ONENOTE_MCP_INTEGRATION=1 ONENOTE_MCP_SCENARIO=content-survival ONENOTE_MCP_CONTENT_NOTEBOOK="MCP Test Throwaway Content" dotnet test tests/OneNoteMcp.Integration --filter FullyQualifiedName~ContentSurvivalProbes`. One row per Outline and operation in `content-survival-20261202-030949.jsonl` (216 rows); this doc folds them into one row per checklist item. "Box N" is the Nth Outline on its page.
- **Void first run:** `content-survival-20261202-030520.jsonl` is void. The harness kept its old basis after a refused write, and a refused write can move the page date (50), so later steps were knock-on `StaleWrite`s. Fixed in commit a382840; Phill re-copied `Run`; the clean run's snapshot is `before-matrix-2`.
- **Between the two:** Phill replaced `Run` with a fresh OneNote copy of `Originals` before the Claude tasks.
- **Claude tasks:** `pwsh -File tests/OneNoteMcp.Integration/ClaudeTasks/run-claude-tasks.ps1 -Zip dist/onenote-0.11.0-rc.1-win-x64.zip -SettingsPath <scratch settings.json>`, default model only. Summary: `claude-tasks-20261202-032503.jsonl`. Haiku is deferred until after the fixes (Phill's decision).

Verdicts: `pass`; `fail` (with its code and bug); `wrong-warning` (ok, but a warning with no cause); `changed` (something else changed, or the asked-for change didn't land); `unstable-read` (two reads differ with no write); `skipped` (with why). A `changed` cell is also marked **expected** (the operation should change it), **benign** (a layout value OneNote sets itself) or **not diagnosed**. "(page)" marks the two page-level columns: one restore and one delete-Outline per page, repeated on each of its rows.

No cell was `unstable-read` or `wrong-warning`: every page's two reads matched (measured).

## Hypotheses to check first

From the plan's Design Notes (inferred from the code before the sitting).

| Hypothesis | Answer |
|---|---|
| An Outline with a local `onenote:` or `file:` link resends fine but refuses a text edit (the HTML check covers new or changed text only) | **Confirmed, and wider** (measured): all four local-link boxes resend (two `pass`, two `changed`: the auto box height and the link line inside, the latter not diagnosed); changing or copying the line is refused `InvalidArgument`; restoring the page is refused too. Bug 47. |
| Equations and ink may not survive restore (restore re-creates the page from XML) | **Equations: confirmed, as a refusal** (measured): restore of the math page is refused `InvalidArgument` (48; the cause, the equation comment, is inferred), so nothing is lost silently. **Ink: untested**: the ink is page-level, which the matrix skips, and the page's restore was refused anyway. |
| Merged cells flatten in xs2013 (AD-4 Deferred) | **Confirmed as far as the read goes** (measured): no table on the page reads with `rowSpan` or `colSpan`, so the merge isn't in the XML a write starts from. Whether a write unmerges the cells in OneNote wasn't looked at. |
| Unlocked column widths and recordings' `pathCache` move between reads | **Untested by this run**: every stable read was steady with no moving keys, but both are left out of the hashes by design (`src/OneNoteMcp.Xml/ElementHash.cs:104-119`, read), so the run can't see them move. |

## Matrix

### 1. Tags

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| To Do open | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| To Do ticked | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Important | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Question | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Remember for later | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Definition | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Highlight | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Contact | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Idea | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Critical | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Custom tag | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Two tags on one line | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |
| Tag on an indented line | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | skipped: resend failed | skipped: no restored copy | One box holds every tag (12 lines, 11 tag definitions); its four writes are refused. The refused resend and change moved the page date (`dateMovedOnFailure`, 50); in the whole run only these 2 of 39 refusals did. |

### 2. Lists

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Bullets three levels deep | pass | pass | pass | pass | pass | pass (page) | changed, not diagnosed (page) | Box 1. |
| Numbered 1-2-3 | pass | pass | pass | changed, expected | changed, expected | pass (page) | changed, not diagnosed (page) | Box 2. Add and delete renumber the neighbouring items (their `Number` text changes): expected; the verdict is too strict there. |
| Lettered a-b-c | pass | pass | pass | changed, expected | changed, expected | pass (page) | changed, not diagnosed (page) | Box 4. Add and delete renumber the neighbouring items (their `Number` text changes): expected; the verdict is too strict there. |
| Roman i-ii-iii | pass | pass | pass | changed, expected | changed, expected | pass (page) | changed, not diagnosed (page) | Box 5. Add and delete renumber the neighbouring items (their `Number` text changes): expected; the verdict is too strict there. |
| Numbering from 5 | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | pass (page) | changed, not diagnosed (page) | Box 6; it holds a to-do tag, so 45. |
| Numbered list with nested bullets | pass | pass | pass | changed, expected | changed, expected | pass (page) | changed, not diagnosed (page) | Box 3. Add and delete renumber the neighbouring items (their `Number` text changes): expected; the verdict is too strict there. |
| Bulleted to-do list | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | pass (page) | changed, not diagnosed (page) | Box 7; tags, so 45. |

### 3. Tables

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| 3x3 table | pass | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, benign (page) | changed, not diagnosed (page) | Box 1. Every write re-creates the table's line under a new ID; content kept. |
| Header row | pass | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, benign (page) | changed, not diagnosed (page) | Box 1 (all three tables have a header row). |
| Shaded cells | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml, schema (51) | changed, benign (page) | changed, not diagnosed (page) | Box 2 (one table holding shading, a locked width, bullet lists, to-dos and a nested table); the to-dos in its cells make 45. The delete is 51 because the failed add left the table as the box's only line. |
| Hidden borders | pass | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, readBackDiffers (52) | changed, benign (page) | changed, not diagnosed (page) | Box 3. |
| Cell holding a bullet list | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml, schema (51) | changed, benign (page) | changed, not diagnosed (page) | Box 2 (one table holding shading, a locked width, bullet lists, to-dos and a nested table); the to-dos in its cells make 45. The delete is 51 because the failed add left the table as the box's only line. |
| Cell holding a to-do | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml, schema (51) | changed, benign (page) | changed, not diagnosed (page) | Box 2 (one table holding shading, a locked width, bullet lists, to-dos and a nested table); the to-dos in its cells make 45. The delete is 51 because the failed add left the table as the box's only line. |
| Widened column | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml, schema (51) | changed, benign (page) | changed, not diagnosed (page) | Box 2 (one table holding shading, a locked width, bullet lists, to-dos and a nested table); the to-dos in its cells make 45. The delete is 51 because the failed add left the table as the box's only line. |
| Merged cells | no merge in the XML | — | — | — | — | — | — | No table read with `rowSpan` or `colSpan`, so the merge isn't in the 2013 XML at all (hypothesis 3); its box can't be told from the log. |
| Table inside a table cell | pass | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml (45) | fail InvalidXml, schema (51) | changed, benign (page) | changed, not diagnosed (page) | Box 2 (one table holding shading, a locked width, bullet lists, to-dos and a nested table); the to-dos in its cells make 45. The delete is 51 because the failed add left the table as the box's only line. |

### 4. Text and styles

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Heading 1 to 6 | pass | changed, readBackDiffers (45, corrected) | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 1. The unchanged resend gave 9 readBackDiffers and 27 changed elements across the page. Corrected 2026-12-02: the resend reset the box's styled lines to Normal (the change probe then found its first line `p`, measured), so the warnings were true (45); t07's stream shows the same 27 keys and warnings. |
| Title, Citation, Quote, Code styles | pass | changed, readBackDiffers (45, corrected) | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 1, as above. |
| Bold, italic, underline, strikethrough | pass | pass | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 2. |
| Subscript, superscript | pass | pass | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 2. |
| Other font, size, colour | pass | changed, readBackDiffers (53) | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 3. The resend's change is the coloured line (`color:#538135` read back `#7BB955`), 53; restore shows the same line. |
| Two highlight colours | pass | changed, readBackDiffers (53) | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 3. The resend's change is the coloured line (`color:#538135` read back `#7BB955`), 53; restore shows the same line. |
| Centred and right-aligned lines | pass | changed, readBackDiffers (53) | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 3. The resend's change is the coloured line (`color:#538135` read back `#7BB955`), 53; restore shows the same line. |
| Right-to-left line | skipped: Phill | — | — | — | — | — | — | Not made. |
| Mixed-direction line | pass | pass | pass | pass | pass | changed, 53 (page) | changed, not diagnosed (page) | Box 4, one plain line (inferred: the only item left; the features don't detect direction). |
| Emoji | skipped: Phill | — | — | — | — | — | — | Not made. |
| Chinese or Japanese characters | skipped: Phill | — | — | — | — | — | — | Not made. |

### 5. Links

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Web link (Ctrl+K) | pass | pass | changed, benign (inferred) | changed, benign (inferred) | pass | fail InvalidArgument (47) (page) | skipped: no restored copy | Box 1. Change and add moved the five boxes below it (the changed keys are those Outlines); inferred: their positions. |
| Email link | skipped: Phill | — | — | — | — | — | — | Not made. |
| [[Page name]] link | pass | pass | fail InvalidArgument (47) | fail InvalidArgument (47) | fail InvalidXml, schema (51) | fail InvalidArgument (47) (page) | skipped: no restored copy | Box 2, a local link (read in OneNote's relative form, `onenote:Section.one#…&base-path=…`, which the section Copy made). The delete is 51 because the failed add left one line. |
| Pasted link to section | pass | changed, partly not diagnosed | fail InvalidArgument (47) | fail InvalidArgument (47) | fail InvalidXml, schema (51) | fail InvalidArgument (47) (page) | skipped: no restored copy | Box 3, a local link (read in OneNote's relative form, `onenote:Section.one#…&base-path=…`, which the section Copy made). The delete is 51 because the failed add left one line. Resend: the box's auto `Size` height (benign) and the link line inside it changed too (not diagnosed). |
| Pasted link to paragraph | pass | changed, partly not diagnosed | fail InvalidArgument (47) | fail InvalidArgument (47) | fail InvalidXml, schema (51) | fail InvalidArgument (47) (page) | skipped: no restored copy | Box 4, a local link (read in OneNote's relative form, `onenote:Section.one#…&base-path=…`, which the section Copy made). The delete is 51 because the failed add left one line. Resend: the box's auto `Size` height (benign) and the link line inside it changed too (not diagnosed). |
| Link to a file on disk | pass | pass | fail InvalidArgument (47) | fail InvalidArgument (47) | fail InvalidXml, schema (51) | fail InvalidArgument (47) (page) | skipped: no restored copy | Box 5, a `file:///` link. |
| Auto-linked web address | pass | pass | pass | pass | pass | fail InvalidArgument (47) (page) | skipped: no restored copy | Box 6. |

### 6. Math and ink

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Equation | pass | pass | fail InvalidArgument (48) | fail InvalidArgument (48) | fail InvalidXml, schema (51) | fail InvalidArgument (48) (page) | skipped: no restored copy | Box 1. The equation is a `<!--[if mathML]>` comment in the `one:T`; inferred: that comment is what the HTML check refuses (its refusal text lists several possible reasons). The probe's `math` detection didn't match, so the box reads as plain text. Delete is 51 after the failed add. |
| Pen drawing beside text | skipped: page-level (ink) | pass (text) | pass (text) | pass (text) | pass (text) | fail InvalidArgument (48) (page) | skipped: no restored copy | The ink is page-level; box 2, its text line, passes (inferred mapping). |
| Handwriting in a text box | skipped: Phill | — | — | — | — | — | — | Not made. |
| Highlighter ink over text | skipped: page-level | — | — | — | — | fail InvalidArgument (48) (page) | skipped: no restored copy | A page-level `InkDrawing` (five on the page); the matrix runs per Outline. |
| Shape | skipped: page-level | — | — | — | — | fail InvalidArgument (48) (page) | skipped: no restored copy | A page-level `InkDrawing` (five on the page); the matrix runs per Outline. |
| Ink to Math | pass | pass | fail InvalidArgument (48) | fail InvalidArgument (48) | fail InvalidXml, schema (51) | fail InvalidArgument (48) (page) | skipped: no restored copy | Box 3. The equation is a `<!--[if mathML]>` comment in the `one:T`; inferred: that comment is what the HTML check refuses (its refusal text lists several possible reasons). The probe's `math` detection didn't match, so the box reads as plain text. Delete is 51 after the failed add. |

### 7. Images and files

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Picture in a text box | pass | pass | skipped: no text | changed, benign (inferred) | pass | changed, expected (page) | changed, not diagnosed (page) | Box 1. The add changed four page-level objects (two images, two attachments) and box 2; inferred: their positions. |
| Picture alone on the page | skipped: page-level or Phill | — | — | — | — | changed, expected (page) | changed, not diagnosed (page) | Three page-level `Image`s and two page-level `InsertedFile`s were skipped as page-level; Phill skipped some items here. The log can't tell which item is which. |
| Screen clipping | skipped: page-level or Phill | — | — | — | — | changed, expected (page) | changed, not diagnosed (page) | Three page-level `Image`s and two page-level `InsertedFile`s were skipped as page-level; Phill skipped some items here. The log can't tell which item is which. |
| Picture with alt text | skipped: page-level or Phill | — | — | — | — | changed, expected (page) | changed, not diagnosed (page) | Three page-level `Image`s and two page-level `InsertedFile`s were skipped as page-level; Phill skipped some items here. The log can't tell which item is which. |
| Resized picture | skipped: page-level or Phill | — | — | — | — | changed, expected (page) | changed, not diagnosed (page) | Three page-level `Image`s and two page-level `InsertedFile`s were skipped as page-level; Phill skipped some items here. The log can't tell which item is which. |
| Picture of printed text | pass | pass | skipped: no text | changed, benign (inferred) | pass | changed, expected (page) | changed, not diagnosed (page) | Box 1 (its image has OCR text; box 2's preview does too). |
| File attachment | pass | fail WriteNotGranted (49) | skipped: no text | fail WriteNotGranted (49) | fail InvalidXml (unexplained) | changed, expected (page) | changed, not diagnosed (page) | Box 2 (attachment with its preview images). Resend and add ask for the file path already on the page (49). The delete's OneNote `0x80042001` is unexplained. |
| File printout (PDF) | pass | fail WriteNotGranted (49) | skipped: no text | fail WriteNotGranted (49) | fail InvalidXml (unexplained) | changed, expected (page) | changed, not diagnosed (page) | Box 2 (attachment with its preview images). Resend and add ask for the file path already on the page (49). The delete's OneNote `0x80042001` is unexplained. |
| Embedded Excel spreadsheet | skipped: page-level or Phill | — | — | — | — | changed, expected (page) | changed, not diagnosed (page) | Three page-level `Image`s and two page-level `InsertedFile`s were skipped as page-level; Phill skipped some items here. The log can't tell which item is which. |

### 8. Recording

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Audio recording with a typed line | pass | fail WriteNotGranted (49) | skipped: no text | fail WriteNotGranted (49) | changed, readBackDiffers, not diagnosed | skipped: resend failed | skipped: no restored copy | The stable read showed no moving keys, but `pathCache` is left out of the hashes (`ElementHash.IsExcluded`). The delete warned on a timestamp line. |

### 9. Page setup

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Page from a template | pass | changed, readBackDiffers, not diagnosed | pass | changed, not diagnosed | changed, readBackDiffers, not diagnosed | changed, benign | pass | The page-level template image was skipped. Resend: 21 readBackDiffers on 22 elements. The added line lost `ChildOELayout`. Restore: the Outline's author attributes only. |
| Page colour and rule lines | pass | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | Only `PageSettings`; page hash stable. |
| Date, Time, Date & Time | pass | pass | pass | pass | pass | pass | pass |  |
| Subpage | pass | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | Page hash stable. |
| Sub-subpage | pass | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | skipped: no Outline | Page hash stable. |
| Hidden title | not identified | — | — | — | — | — | — | No page in the snapshot is evidently this item. |

### 10. Optional

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Outlook task flag | skipped: Phill | — | — | — | — | — | — | Not made. |
| Meeting Details | skipped: Phill | — | — | — | — | — | — | Not made. |
| Loop component | skipped: Phill | — | — | — | — | — | — | Not made. |
| Online video | skipped: Phill | — | — | — | — | — | — | Not made. |
| Sticker | skipped: Phill | — | — | — | — | — | — | Not made. |

### Not diagnosed

These `changed` cells and one failure have no cause yet and no bug (measured; the probe log keeps warning codes only, the Claude streams keep their text):

- OneNote `InvalidXml` (0x80042001) deleting a line in the attachment box (Images and files).
- `readBackDiffers` on the template page's unchanged resend (21 warnings) and its delete (4): possibly styles reset to Normal (45, corrected) or renumbered (44), unchecked. The recording's delete (1).
- The link line inside Links boxes 3 and 4 changed on their unchanged resend.
- The template's added line lost `ChildOELayout`.
- Delete-Outline on restored copies changed other elements on four pages (Lists 6, Tables 2, Text and styles 17, Images and files 5).

### Probe notes (test, not product)

- The Lists verdict counts renumbered neighbours as unexpected; it should expect them.
- The `math` feature didn't match OneNote's equation markup (the plan marked it a guess); the cause came from the refusal text.
- A delete after a failed add removes a box's only line, so the 51 cells are knock-ons of the refused add, not separate findings.
- **Backlog 49 was the rig, not the server (2026-12-02).** Resent unchanged through the server (Run › "Images and files" attachment box, Run › "Recording" box, main at 48), both writes went through with no dialog and no refusal (measured). The rig wrote without the server's memory of the `pathCache` names its reads return (`IssuedPathCaches`), so OneNote's renamed temp copy looked new (inferred from the code; unit tests reproduce the refusal without that memory and its absence with it: `AnAttachmentWithATempNameNoReadReturned_StillAsks` and `ARecordingResentExactlyAsRead_AsksNothing_OnlyWithTheReadsMemory`). The rig now keeps that memory (backlog 49). The "add" failures are expected: a copy's file is new.

## Claude tasks

Per task and model: **Pass** (right change, nothing else, at most one refused call, no unexplained warning), **Instructions gap** (landed only after retries or a wrong tool), **Fail** (wrong or missing change, or content lost). **Not judged**: Claude asked a question instead of acting (headless, so the task ended there). Cost per task $0.57–1.04; total $13.48 (measured, summary).

| Task | Page | Default model | Haiku | Reason |
|---|---|---|---|---|
| t01-summarise | text | Pass | deferred | Read only; no page changed. |
| t02-add-todo | tags | Fail | deferred | Refused `InvalidXml` (45); Claude reported it honestly; no page changed. |
| t03-tick-todo | lists | Fail | deferred | Refused `InvalidXml` (45); reported honestly. |
| t04-untick-todo | lists | Pass | deferred | Nothing was ticked; Claude said so and changed nothing. |
| t05-table-row | tables | Not judged | deferred | Asked which table: the page has two 3x3 tables. Prompt design, not a product failure. |
| t06-table-cell | tables | Not judged | deferred | Asked which table, as t05. |
| t07-bold | text | Fail: the box lost its styles (45, corrected) | deferred | Corrected 2026-12-02: Claude sent the style indexes it read but no style definitions, and after the write every line of the box was Normal (snapshots before and after, measured). The 9 warnings ("didn't apply the attribute quickStyleIndex") were true. The run then hit its $1 budget. |
| t08-highlight | text | Fail, caused by t07 (corrected) | deferred | Said the page has no Quote style. Corrected 2026-12-02: true at that point, since t07 had reset the box to Normal (45). |
| t09-nested-bullet | lists | Not judged | deferred | Asked which list: the page has several. Prompt design. |
| t10-numbered-step | lists | Not judged | deferred | Asked which list, as t09. |
| t11-heading-2 | text | Fail, caused by t07 (corrected) | deferred | Said the page has no Code style. Corrected 2026-12-02: true at that point, since t07 had reset the box to Normal (45). |
| t12-web-link | links | Pass | deferred | The box changed and one line was added, nothing else. |
| t13-important | tags | Fail | deferred | Refused `InvalidXml` (45); reported honestly. |
| t14-delete-paragraph | text | Pass | deferred | The line was deleted. The other two changed keys are the box it was deleted from and the colour line; the one warning is "didn't apply the attribute style" on that line: the 53 colour shift (measured). |
| t15-undo | text | Not judged | deferred | Listed the journal, then asked first, because a restore makes a new page. No page changed. |

## Recommended bugs

One bug per cause, each listing the cells it explains (Decision 4). All were filed (44 and 45 on main, 47–53 and 55 by `chore/file-backlog-47-55`); the 2026-12-02 correction then widened 45, narrowed 44 back and withdrew 55.
| Bug | Cause | Cells |
|---|---|---|
| 44 | `readBackDiffers` flags styles OneNote renumbered (new styles only; narrowed back 2026-12-02, corrected) | The formatting demo page (new styles). Not t07 or the text page's resend, which were 45. Possibly the template page's resend and delete (unchecked). |
| 45 | Edits lose or refuse formatting without the page's style and tag definitions (widened 2026-12-02, corrected) | Tags: every write. Lists: numbering from 5, bulleted to-do. Tables: box 2's resend, change and add. Text and styles: box 1's resend (styles reset). Tasks t02, t03, t07, t13; t08 and t11 followed from t07. |
| 47 | Links to local notebooks and files are refused | Links: change and add of `[[Page name]]`, section, paragraph and file links; the Links page's restore. |
| 48 | Lines holding an equation are refused | Math: change and add of Equation and Ink to Math; the math page's restore. |
| 49 | An unchanged attachment or recording asks for its file path | Images and files: attachment and printout resend and add. Recording: resend and add. |
| 50 | A refused write can move the page's date | Tags: the refused resend and change moved the date (`dateMovedOnFailure`), 2 of 39 refusals in the run; the other 37 didn't, including 14 OneNote `InvalidXml` refusals of the same cause. The void first run. |
| 51 | Deleting a box's last line gives a schema error | Links: four deletes. Math: two deletes. Tables: box 2's delete. |
| 52 | Resending a table re-creates it under a new ID | Tables: boxes 1 and 3, all four writes. |
| 53 | Spike: do font colours shift lighter on the first write? | Text and styles: box 3's resend and the page's restore; task t14 (measured). |
| 55 | Withdrawn 2026-12-02 (corrected) | t08 and t11 ran on the page t07 had flattened; see 45. |

Restore's other differences are expected or benign and need no bug: the auto `Size` height, `InsertedFile` `pathSource` (dropped on purpose by `RestoredPage.Build`; 49 notes it), `Image` `isSetByUser`, and the Outline's author attributes.

## Do 44's and 45's fixes need to change?

- **45: yes, its scope widens.** Tags break writes not only on the Tags page but in a numbered list, a bulleted to-do list and table cells (measured). The fix and its live check should cover tags nested in lists and table cells, a custom tag, and two tags on one line, not just the common tags in a plain box.
- **44: corrected 2026-12-02, not widened.** The existing-styles evidence (t07, the headings box's resend) was styles reset to Normal, which is 45. 44 stays with new styles renumbered in first-use order (the demo page).
- **45: widened again, 2026-12-02 (corrected).** A write that sends lines without their `QuickStyleDef`s resets them to Normal, silently except for `readBackDiffers`. OneMore sends the page's style and tag definitions with every write (`Models/Page.cs` `OptimizeForSave`, `OneNote.cs:2032`, commit `ca4dab8`).

## What was not tested

- **Page-level objects:** five ink drawings, three images, two attachments and the template's image are skipped by the per-Outline matrix (one `skipped` row each).
- **Phill's skips:** the right-to-left, emoji and Chinese or Japanese lines, the email link, handwriting in a text box, some images and files, and all of the Optional items.
- **Restore** on the Tags and Recording pages (their resend failed, so there was no journal entry from it), and delete-Outline on any page whose restore failed or was skipped.
- **Hidden title:** not identified in `Run`.
- **Haiku:** deferred until after the fixes (Phill).
- **Five Claude tasks** asked a question instead of acting: t05 and t06 (which table), t09 and t10 (which list), t15 (undo makes a new page). Rerun them with unambiguous prompts.

## Integration run

- **First run** (the full integration suite against v0.11.0-rc.1): 596 passed, 29 failed, 41 skipped. Blocked: eight OneNoteMcp servers from four Claude sessions were running, so most failures were `ComBusy` or another server's write lock (measured, coordinator).
- **Rerun with every server stopped, classes in parallel** (xUnit's default; the project never turns it off): 600 passed, 28 failed, 38 skipped in 31 min, still mostly `ComBusy`, `StaleWrite` and the two-process test's own write lock (measured). The suite clashes with itself, not with other sessions.
- **Serial run** (`-- xUnit.ParallelizeTestCollections=false`, every server stopped, 2026-12-02): **617 passed, 8 failed, 41 skipped, 11.3 min** (measured). Run alone afterwards, 2 of the 8 passed (P4 permanent delete with backup; the cross-notebook merge, whose three tries had all hit OneNote's 0x8004201F), so they are order- or timing-dependent. The other 6:
  - **P8, permanent delete of a recycled section: `StaleWrite`**, twice, also when run alone. It passed in the 2026-11-15 sitting, so it is likely a regression since then (inferred). Needs a bug.
  - **Locked protected sections** (the cloud soft-delete L4, the hierarchy read over MCP Test, the Vault test): the sections were locked; these need Phill to unlock them (environment).
  - **The throwaway notebook's package export** refuses sections left in it by earlier sittings (environment, not diagnosed further).
  - **Quick filing** waits for a person to pick in OneNote's dialog (hitl by design).
- The suite needs parallelism turned off in the project itself, so a plain `dotnet test` runs serially.
