---
title: 'Does page content survive edits of real OneNote pages?'
type: 'chore'
ticket: '46'
created: '2026-12-01'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '63509e544d6cb9aa63a5d8b1dfa7ca53aed1139e'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Page writes are tested mostly on plain pages. One hand-made demo page found two bugs (44, 45) in minutes. We don't know which kinds of content OneNote makes by hand fail, warn wrongly, or come back changed when edited through `update_page_content`, `delete_page_content` and `restore_from_journal`.

**Approach:** Three parts in one sitting. (1) Phill makes one page per content group in a throwaway notebook, by hand, from the checklist below. (2) An opt-in integration test runs five operations on every Outline of those pages and records a verdict per content kind. (3) Claude, headless, through the packed plugin, does everyday edits on the same pages. A findings doc beside this ticket holds the matrix, the Claude-task results and a recommended bug list.

## Boundaries & Constraints

**Always:** Only the one throwaway notebook Phill names, adopted by the existing throwaway guard. Every write goes through the real use cases (the same code the tools run), after the guard's live check. The matrix test is gated by `ONENOTE_MCP_INTEGRATION=1` and `ONENOTE_MCP_SCENARIO=content-survival`. Raw logs stay outside the repo (`%LOCALAPPDATA%\OneNoteMcp-Test\probes\`). The findings doc names content kinds and codes only: no page text, notebook names, author names, paths or account IDs.

**Never:** No change under `src/` or `plugin/`. Never MCP Test's seeded pages, MCP Test Cloud or Phill's own notebooks. The agent never runs the grant command and never edits Phill's real settings. No fix of any finding here: each becomes a bug if Phill agrees.

## I/O & Edge-Case Matrix

Per Outline, in this order; each write uses the previous result's `meta.basis`.

| Operation | Input | Pass | Other verdicts |
|---|---|---|---|
| Stable read | Two reads, no write | Same `pageHash` | `unstable-read`: later "unchanged" checks skip the moving element hashes |
| Resend unchanged | The Outline exactly as read | `ok`, no warnings, `pageHash` equals the first read's | `fail` (code), `wrong-warning`, `changed` |
| Change one OE | One T's text gets a marker, markup kept | `ok`, no warnings; only that OE, its parent OEs and its Outline change hash | same |
| Add an OE of the same kind | A copy of that OE, objectIDs removed, marker text | `ok`, no warnings; one new OE with the same features (tag, list, table, image…) | same |
| Delete one OE | `removeObjectIds` = an original OE | `ok`, no warnings; it and its children gone, nothing else changes | same |
| Restore (once per page) | The journal entry of the page's first resend | New page whose content matches the first read (IDs, dates, callback IDs, `pathCache` ignored) | `changed` with what differs; any warning noted |
| Delete Outline (on the restored copy) | `delete_page_content` of one Outline | `ok`, no warnings, Outline gone | same |

An operation that doesn't apply (no text to change in an image-only OE) is `skipped`.

## Decisions

Phill, 2026-12-01 (Inbox, via the coordinator), on the plan's open questions:

1. The edits run on the `Run` section, a copy Phill makes with OneNote's own Copy; `Originals` is never edited.
2. The matrix test writes its own write grant into a temporary settings file, as the existing page-write integration tests do; Phill's settings are untouched.
3. The Claude tasks run on the default model and on Haiku.
4. Findings become one bug per cause, each listing the cells it explains.
5. Captured page XML stays in the local probes folder, outside the repo; nothing from it is committed.
6. One plan; the Claude part runs last and may spill into a second session.
7. The build session doesn't run the gated scenarios, set `ONENOTE_MCP_INTEGRATION`, call a OneNote MCP tool or run the headless Claude tasks; the coordinator runs them with Phill.

</frozen-after-approval>

## Code Map

- `tests/OneNoteMcp.Integration/WriteProbes/ProbeSession.cs` -- reuse `RequireScenario`, `StepAsync` (with `ONENOTE_MCP_PROBE_STEPS` for reruns), `Recorder`, `Gateway`, `Finish`. Don't change.
- `tests/OneNoteMcp.Integration/TestNotebook.cs` -- `AdoptThrowawayNotebookAsync(gateway, exactName)` (local throwaway under `ThrowawayRoot`, name starts `MCP Test Throwaway `); `EnsureTestTargetAsync(gateway, id, method, throwawayNotebookIds, ct)` before every write. Don't change.
- `tests/OneNoteMcp.Integration/UpdatePageContentIntegrationTests.cs` `StartAsync` -- pattern for a temp `settings.json` with a `SettingsWriter` write grant, `PageWriteServices`, `UpdatePageContentUseCase`; grant the throwaway instead of MCP Test.
- `tests/OneNoteMcp.Integration/RestoreFromJournalIntegrationTests.cs` `RestoreRig.StartAsync` (line 125) -- pattern for `RestoreFromJournalUseCase`; `src/OneNoteMcp.Core/UseCases/DeletePageContentUseCase.cs` for the Outline delete.
- `src/OneNoteMcp.Xml/PageBasis.cs` -- `PageBasis.From(xml)`: `pageHash` and `elementHashes`, the basis for every comparison.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- read only: the HTML check covers new or changed text only (line ~639), so an unchanged local `onenote:` or `file:` link passes a resend but may refuse an edit; the read-back warnings (`readBackDiffers`, `imageLost`, `mediaLost`).
- `tests/OneNoteMcp.Integration/WriteProbes/ProbeHelpersTests.cs` -- where ungated helper tests live.

## Tasks & Acceptance

**Execution:**
- [x] `tests/OneNoteMcp.Integration/WriteProbes/ContentKinds.cs` -- new, pure: an OE's features (tag index and TagDef type, list Bullet/Number format, Table, Image, InkDrawing/InkWord/InkParagraph, InsertedFile, MediaFile, link kind, `dir`, quickStyle name), the normalised page used by the restore compare, and the hash diff that sorts changed keys into expected and unexpected -- the verdict logic, testable without OneNote.
- [x] `tests/OneNoteMcp.Integration/WriteProbes/ContentKindsTests.cs` -- ungated unit tests on small inline XML: features found, normalising drops only IDs/dates/callback IDs/`pathCache`, an unexpected hash change is caught.
- [x] `tests/OneNoteMcp.Integration/WriteProbes/ContentSurvivalProbes.cs` -- the `content-survival` scenario: adopt the notebook named by `ONENOTE_MCP_CONTENT_NOTEBOOK` (refuse unless it is a local throwaway), only its section `Run`; one step per page and operation; one recorder row per Outline × operation with the verdict, features, codes and warning codes (no text).
- [x] `tests/OneNoteMcp.Integration/WriteProbes/ContentSurvivalProbes.cs` (second scenario, `content-snapshot`) -- read-only: writes every `Run` page's `pageHash`, `elementHashes` and per-OE features to a JSON file in the probes folder, named by `ONENOTE_MCP_SNAPSHOT_LABEL`; the before/after evidence for each Claude task.
- [x] `tests/OneNoteMcp.Integration/ClaudeTasks/run-claude-tasks.ps1` and `tasks.json` -- the headless runner: for each task and model, snapshot, run `claude -p` as in the Claude part, snapshot again, then write one summary row (tool calls, `isError` results, warning codes, pages and element hashes changed) to the probes folder. It stops if the `init` event shows no onenote server from the zip, or more than one onenote server. Judging the right change stays with the person reading the summary.
- [ ] `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` -- the matrix (rows: checklist items; columns: operations), the Claude-task table, the recommended bug list, and whether 44/45's fixes need to change.

**Acceptance Criteria:**
- Given the gates are unset, when the integration project runs, then the scenario is skipped and nothing touches OneNote.
- Given a notebook name that isn't a local throwaway, when the scenario starts, then it refuses before any write.
- Given the sitting is done, when the findings doc is read, then every checklist item has a verdict per operation (or `skipped` with why), and every Claude task a pass/fail with its reason.

## Phill's step: pages by hand

In OneNote, make a local notebook in `%LOCALAPPDATA%\OneNoteMcp-Test` named `MCP Test Throwaway Content`, with a section `Originals`. One page per group. Put each numbered item in its own box (click on an empty part of the page to start a new one). Skip what your OneNote doesn't have and note it. When done, right-click `Originals` > Move or Copy > Copy into the same notebook, and rename the copy `Run`. The test only edits `Run`.

1. **Tags:** To Do open; To Do ticked; Important; Question; Remember for later; Definition; Highlight; Contact; Idea; Critical; one custom tag you make (Customize Tags); two tags on one line; a tag on an indented line.
2. **Lists:** bullets three levels deep; numbered 1-2-3; lettered a-b-c; roman i-ii-iii; numbering that starts at 5; a numbered list with bullets nested under it; a bulleted to-do list.
3. **Tables:** a 3×3 table; one with the header row turned on, if offered; shaded cells; hidden borders; a cell holding a bullet list; a cell holding a to-do; a column you widened by dragging; merged cells, if offered; a table inside a table cell.
4. **Text and styles:** Heading 1 to 6; Title, Citation, Quote and Code styles; bold, italic, underline, strikethrough; subscript and superscript; another font, size and colour; two highlight colours; centred and right-aligned lines; a line in Hebrew or Arabic, right-to-left; a line mixing both directions; emoji; Chinese or Japanese characters.
5. **Links:** a web link (Ctrl+K); an email link; a link to another page by typing `[[Page name]]`; a pasted "Copy Link to Section"; a pasted "Copy Link to Paragraph"; a link to a file on disk; a web address typed so OneNote links it itself.
6. **Math and ink:** an equation (Insert > Equation); a drawing with a pen (Draw tab) beside text; handwriting inside a text box; highlighter ink over typed text; a shape (rectangle, arrow); Ink to Math, if offered.
7. **Images and files:** a picture inside a text box; a picture alone on the page; a screen clipping; a picture with alt text; a resized picture; a picture of printed text (for its searchable text); a file attachment; a file printout (a PDF); a new embedded Excel spreadsheet, if offered.
8. **Recording:** a 5-second audio recording, typing one line while it records.
9. **Page setup** (one page each): a page from a template (Insert > Page Templates); page colour and rule lines; a page with Insert > Date, Time, and Date & Time; a subpage and a sub-subpage under it; a page with its title hidden, if offered.
10. **Optional, only if you have them:** an Outlook task flag; Meeting Details; a Loop component; an online video; a sticker.

## Claude part: headless tasks

- Pack: `pwsh -File scripts/pack-plugin.ps1` gives `dist/onenote-<ver>-win-x64.zip`.
- Settings kept apart: set `ONENOTE_MCP_SETTINGS_PATH` to a scratch `settings.json` (the journal sits beside it). Phill runs `OneNoteMcp.exe grant --write "MCP Test Throwaway Content"` himself in a terminal with that variable set. Headless runs can't show grant dialogs, and no real notebook has a grant there.
- Run each task from a scratch folder: `claude -p "<task>" --plugin-dir dist\onenote-<ver>-win-x64.zip --output-format stream-json --verbose --no-session-persistence --allowedTools "mcp__plugin_onenote_desktop__*" --disallowedTools "Bash PowerShell Edit Write" --max-budget-usd 1`. Check the first `init` event lists one onenote server, from the zip; if the installed onenote plugin also loads, turn it off for the run with `--settings` (per run, no file edited).
- Tasks, each on a named `Run` page: summarise the page; add a to-do "Buy milk"; tick the third to-do; untick it; add a row to the table; change one cell's text; make a line bold; highlight a phrase yellow; add an item under a nested bullet; add a step to the numbered list; turn a line into Heading 2; add a web link; mark a line Important; delete a paragraph; undo the last change.
- Judging, per task: from the stream, the tool calls, every `isError` and every warning; from a read-only re-read, the asked-for change is there and nothing else changed (hash diff from `ContentKinds`). **Pass:** right change, nothing else, at most one refused call, no unexplained warning. **Instructions gap:** the change landed only after retries or a wrong tool. **Fail:** wrong or missing change, or content lost.

## Implementation Notes

- Build session, 2026-12-01: the scenario code, the runner and the findings layout are built; the findings doc stays `status: 'draft'` with every cell `pending` until the live sitting (Decision 7: this session ran no gated scenario and no headless task).
- Target OE per Outline (change, add, delete): the first OE whose content kinds are more than a paragraph style, else the first with text, else the first (`ContentSurvivalProbes.PickTarget`). Its ID is kept across the three operations; if OneNote drops it, a new one is picked and the row says `repicked`.
- Change appends ` cs46-edit` to the OE's first non-empty `one:T` (markup kept). Add copies the OE without its OEChildren, objectIDs removed, ` cs46-add` appended to each non-empty text, inserted after the original; the expected new keys are the copy's OE plus any OEs in its table cells. Delete sends the Outline without the OE and names it in `removeObjectIds`, as the tool requires.
- The restore compare drops the IDs (`ID`, `objectID`, `callbackID`), `pathCache`, and the attributes AD-17's hash already ignores (dates, authorship, selection, view state). It names paths and reasons only (`Page/Outline[0]/…/T[0]: text`), never text.
- Restored copies are listed in `%LOCALAPPDATA%\OneNoteMcp-Test\probes\content-survival-restored.txt`, so a re-run leaves them out of the matrix; the snapshot marks them `restoredCopy`.
- Content kinds come from the XML only. The equation (`math`) and right-to-left (`dir:rtl`) detection are guesses at the 2013 markup (inferred, not checked against a real page); any element the features don't know shows as `other:<name>`, so the sitting's stable-read rows show what an item really is.
- Runner: settings for the run (installed onenote plugin off) and an empty MCP config go in the run folder and are passed by path. Measured 2026-12-01 (headless, Haiku, the 0.11.0-rc.1 zip, one run each): `--strict-mcp-config` also drops the plugin's own server, so it is off by default (`-StrictMcp` turns it on); other servers such as `onenote-dev` stay loaded, their tools denied (`--allowedTools` names only the plugin's, and `mcp__onenote-dev` is disallowed), and the init check counts only servers named `plugin:onenote…`. `--settings` with `enabledPlugins` false for `onenote@sentienceadjacent` (the installed plugin's name, from `claude plugin list`) leaves only the zip's plugin (`source: onenote@inline`). The init event's `mcp_servers[].name/status` and `plugins[].name/path/source` fields are as the runner reads them.
- Page titles in `tasks.json` (`pages`) are guesses at Phill's page names; rename them to match `Run` before the run.

- Matrix test audit: the I/O matrix rows are live behaviour. Their verdict logic is covered by the 24 ungated `ContentKindsTests`. The rows themselves are checked only by the gated `content-survival` scenario, which this session didn't run (Decision 7). The coordinator runs it with Phill.
- Order at the sitting: the matrix first, on `Run`. Then, before the Claude part, Phill replaces `Run` with a fresh OneNote copy of `Originals`, and the runner asks for another fresh copy before Haiku.

## Plan Change Log

## Review Triage Log

Pass 1, 2026-12-01, lens `quick` (one context-free reviewer) plus one finding from the build session's own read of the diff. Verdicts: high 0, medium 6, low 2, false 0, maybe-false 0. All patched by the implementer; nothing deferred.

| # | Finding | Verdict | Route | Evidence and action |
|---|---|---|---|---|
| 1 | `ChangeAsync`: a table Outline's change is always `skipped` | medium | patch | `PickTarget` picks the OE holding `one:Table`, which has no own `one:T`. Now the first nested OE with text (a cell's) is changed, and the row records `changedOe` and `nested`. |
| 2 | Page-level objects get no matrix row | medium | patch | Rows were written per Outline only; AC 3 needs a verdict or `skipped` per item. `StableAsync` now writes a `skipped` row per page-level Image, InkDrawing, InsertedFile or MediaFile, with a reason. |
| 3 | `Normalise` keeps unlocked column widths | medium | patch | `ElementHash.IsExcluded` drops them (src/OneNoteMcp.Xml/ElementHash.cs:98-104); `Normalise` didn't. It now also drops every `IsExcluded` attribute; new test `Normalise_DropsAnUnlockedColumnWidth_KeepsALockedOne`. |
| 4 | The restore and delete-Outline checks ignore moving elements | low | patch | The delete-Outline check now reads the restored copy twice and passes the moving keys. The restore compare matches by path, not by key; finding 3's fix covers the known movers (`pathCache`, unlocked widths). |
| 5 | The stable-read per-page row has no verdict | low | patch | It now gets `pass` when the two page hashes match, else `unstable-read`. |
| 6 | Claude tasks start from pages the matrix changed (restored copies with the same titles, marker text); Haiku starts from pages the default model changed | medium | patch | The runner now snapshots before each model and stops if `Run` holds a restored copy or two pages with one title. Before each model after the first, it pauses for Phill to replace `Run` with a fresh copy of `Originals`. |
| 7 | `Compare-Snapshot` records counts only | medium | patch | The summary now lists the changed, added and removed element keys per page. |
| 8 | (build session) The runner's real-settings refusal checks `%LOCALAPPDATA%` | medium | patch | The real file is `%APPDATA%\OneNoteMcp\settings.json` (`SettingsStore.cs:62`, `SpecialFolder.ApplicationData`). It now compares against `$env:APPDATA`. |

After the patches: `dotnet build OneNoteMcp.slnx -warnaserror` gave 0 warnings; `dotnet test tests/OneNoteMcp.Tests` gave 5104 passed, 3 skipped, 0 failed; `dotnet test tests/OneNoteMcp.Integration` with no gates set gave 552 passed, 140 skipped (every gated scenario, both new ones included), 0 failed.

## Design Notes

Hypotheses to check first (inferred from the code, not measured): an Outline with a local `onenote:` or `file:` link resends fine but refuses a text edit (the HTML check covers new or changed text only); equations and ink may not survive restore (restore re-creates the page from XML, OneMore's Duplicate Page way); merged cells flatten in xs2013 (AD-4 Deferred); unlocked column widths and recordings' `pathCache` move between reads (OneMore lessons row 15; AD-17). The stable-read step exists so those don't read as `changed`.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: no warnings.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: pass.
- `dotnet test tests/OneNoteMcp.Integration --filter FullyQualifiedName~ContentKindsTests` -- expected: pass with no OneNote gate set.
- Live (Phill present): `ONENOTE_MCP_INTEGRATION=1 ONENOTE_MCP_SCENARIO=content-survival ONENOTE_MCP_CONTENT_NOTEBOOK="MCP Test Throwaway Content" dotnet test tests/OneNoteMcp.Integration --filter FullyQualifiedName~ContentSurvivalProbes` -- expected: one row per Outline × operation in the probe log.

**Manual checks:**
- `git grep` the findings doc for notebook names other than the throwaway's, user paths and page text before commit.
