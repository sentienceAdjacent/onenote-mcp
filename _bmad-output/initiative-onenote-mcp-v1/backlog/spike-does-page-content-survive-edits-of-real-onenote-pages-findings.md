---
title: 'Findings: does page content survive edits of real OneNote pages?'
type: 'spike-findings'
findings_for: '46'
status: 'draft'
created: '2026-12-01'
machine: 'Pending: the commit the sitting ran, the OneNote build, and the plugin zip version.'
evidence: 'Pending: the content-survival probe log and the claude-tasks summary, both in %LOCALAPPDATA%\OneNoteMcp-Test\probes\ (outside the repo). This doc names content kinds and codes only: no page text, notebook names other than the throwaway''s, author names, paths or account IDs.'
---

# Findings: does page content survive edits of real OneNote pages?

**Status: draft, waiting on the live sitting.** The scenario code, the Claude-task runner and this layout are built; every cell below is `pending` until the coordinator runs the sitting with Phill (plan, Decisions 6 and 7).

Labels: **measured** is from the probe log or the Claude-task summary; **seen** is what Phill saw; **read** is from the code (file:line); **inferred** is reasoned from those.

## How it ran

- **Pages:** Phill's hand-made pages in the local throwaway `MCP Test Throwaway Content`, section `Run` (a OneNote copy of `Originals`, which is never edited).
- **Matrix:** `ONENOTE_MCP_INTEGRATION=1 ONENOTE_MCP_SCENARIO=content-survival ONENOTE_MCP_CONTENT_NOTEBOOK="MCP Test Throwaway Content" dotnet test tests/OneNoteMcp.Integration --filter FullyQualifiedName~ContentSurvivalProbes`. One row per Outline and operation in the probe log (`content-survival-<stamp>.jsonl`); this doc folds them into one row per checklist item.
- **Between the two:** Phill replaces `Run` with a fresh OneNote copy of `Originals`; the runner refuses a `Run` that holds the matrix's restored copies, and pauses for another fresh copy before Haiku.
- **Claude tasks:** `pwsh -File tests/OneNoteMcp.Integration/ClaudeTasks/run-claude-tasks.ps1 -Zip dist/onenote-<ver>-win-x64.zip -SettingsPath <scratch settings.json>`, on the default model and on Haiku. Summary: `claude-tasks-<stamp>.jsonl`.

Verdicts: `pass`; `fail` (with its code); `wrong-warning` (ok, but a warning with no cause); `changed` (something else changed, or the asked-for change didn't land); `unstable-read` (two reads differ with no write; later "unchanged" checks skip the moving hashes); `skipped` (with why).

## Hypotheses to check first

From the plan's Design Notes (inferred from the code, not measured). Each gets a measured answer here.

| Hypothesis | Answer |
|---|---|
| An Outline with a local `onenote:` or `file:` link resends fine but refuses a text edit (the HTML check covers new or changed text only) | pending |
| Equations and ink may not survive restore (restore re-creates the page from XML) | pending |
| Merged cells flatten in xs2013 (AD-4 Deferred) | pending |
| Unlocked column widths and recordings' `pathCache` move between reads | pending |

## Matrix

### 1. Tags

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| To Do open | pending | pending | pending | pending | pending | pending | pending |  |
| To Do ticked | pending | pending | pending | pending | pending | pending | pending |  |
| Important | pending | pending | pending | pending | pending | pending | pending |  |
| Question | pending | pending | pending | pending | pending | pending | pending |  |
| Remember for later | pending | pending | pending | pending | pending | pending | pending |  |
| Definition | pending | pending | pending | pending | pending | pending | pending |  |
| Highlight | pending | pending | pending | pending | pending | pending | pending |  |
| Contact | pending | pending | pending | pending | pending | pending | pending |  |
| Idea | pending | pending | pending | pending | pending | pending | pending |  |
| Critical | pending | pending | pending | pending | pending | pending | pending |  |
| Custom tag | pending | pending | pending | pending | pending | pending | pending |  |
| Two tags on one line | pending | pending | pending | pending | pending | pending | pending |  |
| Tag on an indented line | pending | pending | pending | pending | pending | pending | pending |  |

### 2. Lists

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Bullets three levels deep | pending | pending | pending | pending | pending | pending | pending |  |
| Numbered 1-2-3 | pending | pending | pending | pending | pending | pending | pending |  |
| Lettered a-b-c | pending | pending | pending | pending | pending | pending | pending |  |
| Roman i-ii-iii | pending | pending | pending | pending | pending | pending | pending |  |
| Numbering from 5 | pending | pending | pending | pending | pending | pending | pending |  |
| Numbered list with nested bullets | pending | pending | pending | pending | pending | pending | pending |  |
| Bulleted to-do list | pending | pending | pending | pending | pending | pending | pending |  |

### 3. Tables

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| 3x3 table | pending | pending | pending | pending | pending | pending | pending |  |
| Header row | pending | pending | pending | pending | pending | pending | pending |  |
| Shaded cells | pending | pending | pending | pending | pending | pending | pending |  |
| Hidden borders | pending | pending | pending | pending | pending | pending | pending |  |
| Cell holding a bullet list | pending | pending | pending | pending | pending | pending | pending |  |
| Cell holding a to-do | pending | pending | pending | pending | pending | pending | pending |  |
| Widened column | pending | pending | pending | pending | pending | pending | pending |  |
| Merged cells | pending | pending | pending | pending | pending | pending | pending |  |
| Table inside a table cell | pending | pending | pending | pending | pending | pending | pending |  |

### 4. Text and styles

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Heading 1 to 6 | pending | pending | pending | pending | pending | pending | pending |  |
| Title, Citation, Quote, Code styles | pending | pending | pending | pending | pending | pending | pending |  |
| Bold, italic, underline, strikethrough | pending | pending | pending | pending | pending | pending | pending |  |
| Subscript, superscript | pending | pending | pending | pending | pending | pending | pending |  |
| Other font, size, colour | pending | pending | pending | pending | pending | pending | pending |  |
| Two highlight colours | pending | pending | pending | pending | pending | pending | pending |  |
| Centred and right-aligned lines | pending | pending | pending | pending | pending | pending | pending |  |
| Right-to-left line | pending | pending | pending | pending | pending | pending | pending |  |
| Mixed-direction line | pending | pending | pending | pending | pending | pending | pending |  |
| Emoji | pending | pending | pending | pending | pending | pending | pending |  |
| Chinese or Japanese characters | pending | pending | pending | pending | pending | pending | pending |  |

### 5. Links

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Web link (Ctrl+K) | pending | pending | pending | pending | pending | pending | pending |  |
| Email link | pending | pending | pending | pending | pending | pending | pending |  |
| [[Page name]] link | pending | pending | pending | pending | pending | pending | pending |  |
| Pasted link to section | pending | pending | pending | pending | pending | pending | pending |  |
| Pasted link to paragraph | pending | pending | pending | pending | pending | pending | pending |  |
| Link to a file on disk | pending | pending | pending | pending | pending | pending | pending |  |
| Auto-linked web address | pending | pending | pending | pending | pending | pending | pending |  |

### 6. Math and ink

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Equation | pending | pending | pending | pending | pending | pending | pending |  |
| Pen drawing beside text | pending | pending | pending | pending | pending | pending | pending |  |
| Handwriting in a text box | pending | pending | pending | pending | pending | pending | pending |  |
| Highlighter ink over text | pending | pending | pending | pending | pending | pending | pending |  |
| Shape | pending | pending | pending | pending | pending | pending | pending |  |
| Ink to Math | pending | pending | pending | pending | pending | pending | pending |  |

### 7. Images and files

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Picture in a text box | pending | pending | pending | pending | pending | pending | pending |  |
| Picture alone on the page | pending | pending | pending | pending | pending | pending | pending |  |
| Screen clipping | pending | pending | pending | pending | pending | pending | pending |  |
| Picture with alt text | pending | pending | pending | pending | pending | pending | pending |  |
| Resized picture | pending | pending | pending | pending | pending | pending | pending |  |
| Picture of printed text | pending | pending | pending | pending | pending | pending | pending |  |
| File attachment | pending | pending | pending | pending | pending | pending | pending |  |
| File printout (PDF) | pending | pending | pending | pending | pending | pending | pending |  |
| Embedded Excel spreadsheet | pending | pending | pending | pending | pending | pending | pending |  |

### 8. Recording

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Audio recording with a typed line | pending | pending | pending | pending | pending | pending | pending |  |

### 9. Page setup

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Page from a template | pending | pending | pending | pending | pending | pending | pending |  |
| Page colour and rule lines | pending | pending | pending | pending | pending | pending | pending |  |
| Date, Time, Date & Time | pending | pending | pending | pending | pending | pending | pending |  |
| Subpage | pending | pending | pending | pending | pending | pending | pending |  |
| Sub-subpage | pending | pending | pending | pending | pending | pending | pending |  |
| Hidden title | pending | pending | pending | pending | pending | pending | pending |  |

### 10. Optional

| Item | Stable read | Resend | Change OE | Add OE | Delete OE | Restore | Delete Outline (restored) | Codes and notes |
|---|---|---|---|---|---|---|---|---|
| Outlook task flag | pending | pending | pending | pending | pending | pending | pending |  |
| Meeting Details | pending | pending | pending | pending | pending | pending | pending |  |
| Loop component | pending | pending | pending | pending | pending | pending | pending |  |
| Online video | pending | pending | pending | pending | pending | pending | pending |  |
| Sticker | pending | pending | pending | pending | pending | pending | pending |  |

## Claude tasks

Per task and model: **Pass** (right change, nothing else, at most one refused call, no unexplained warning), **Instructions gap** (landed only after retries or a wrong tool), **Fail** (wrong or missing change, or content lost).

| Task | Page | Default model | Haiku | Reason |
|---|---|---|---|---|
| t01-summarise | text | pending | pending |  |
| t02-add-todo | tags | pending | pending |  |
| t03-tick-todo | lists | pending | pending |  |
| t04-untick-todo | lists | pending | pending |  |
| t05-table-row | tables | pending | pending |  |
| t06-table-cell | tables | pending | pending |  |
| t07-bold | text | pending | pending |  |
| t08-highlight | text | pending | pending |  |
| t09-nested-bullet | lists | pending | pending |  |
| t10-numbered-step | lists | pending | pending |  |
| t11-heading-2 | text | pending | pending |  |
| t12-web-link | links | pending | pending |  |
| t13-important | tags | pending | pending |  |
| t14-delete-paragraph | text | pending | pending |  |
| t15-undo | text | pending | pending |  |

## Recommended bugs

One bug per cause, each listing the cells it explains (Decision 4). Pending.

## Do 44's and 45's fixes need to change?

Backlog 44 (`readBackDiffers` flags new styles OneNote renumbered) and 45 (editing a block with tags fails without the tag definitions): pending, from the Tags and Text and styles rows.
