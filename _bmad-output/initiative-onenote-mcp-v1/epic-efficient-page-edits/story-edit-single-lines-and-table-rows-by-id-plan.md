---
title: 'Edit single lines and table rows by ID (#295)'
type: 'feature'
ticket: '4'
created: '2026-12-08'
status: 'built'
route: 'full'
route_source: 'auto'
baseline_revision: 'b447bdf1c64f82f44fd2031ac42027af82c07e1a'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Changing a few lines or rows of a big page with `update_page_content` means resending each touched Outline whole: about 270k characters to add one row on the reported page (change §1). The caller pays for every unchanged line.

**Approach:** A new tool, `update_page_elements(pageId, edits[], basis?)`, exactly as spine AD-7 "Element edits" and AD-17 "An `update_page_elements` call" set out. The caller names elements by `objectID`. The server applies the edits in order to step 3's read under the lock, rebuilds each touched Outline from that read, and sends only those Outlines in one `UpdatePageContent` through the whole PageWrite pipeline. The basis is the targets' hashes only. The result is a small basis plus `meta.newObjectIds` and `meta.replacedObjectIds`.

**Only the changed lines?** No, not with the COM API as measured. A sent Outline replaces its whole OE list, so omitting an OE deletes it (spike 2.2 constraints 1 and 14), and OneNote has no per-OE write (OneMore check, change §3). The smallest unit OneNote takes is one Outline. Outlines the tool doesn't touch aren't sent, so their lines keep their `lastModifiedByResolutionID`. Every line in a touched Outline is marked as changed by the writing account (live check of #292, 2026-12-08). The tool description says so.

## Boundaries & Constraints

**Always:** every shape rule, edit kind, refusal, empty-container rule and userAction in spine AD-7 "Element edits" and AD-17; the rebuild works on text spans of step 3's read, so every byte outside an edit stays as read; fragments are spliced in as sent; step 1's checks (HTML, file paths, links, dialogs) and step 4's checks (`PageWriteCheck.Validate` with the XSD gate, the `z` cut, the added definitions) run on the rebuilt page XML exactly as `update_page_content` runs them; then come the journal entry, the colour switch, the redraw bounce and the read-back; messages name IDs and counts only (AD-9, AD-21); COM always gets step 3's date.

**Never:** no change to `update_page_content`'s or `delete_page_content`'s behaviour, messages or tests (shared code moves only); no guide, README or site edits (story 6); no Markdown line markers (story 5); no `<Version>` bump (already 0.14.0-rc.1); no `NotSupported` refusal for merged, nested or cloud tables before the live check names a failing case; no live OneNote in this build.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|---|---|---|---|
| Cell edit | `replace` of a cell's OE, target hash in basis | Only that Outline sent; the OE's content replaced, its nested OEs kept; ok | — |
| Two inserts, one anchor | two `insertAfter` X, or 16 `append`s to one table | `insertAfter` X with A then B gives X, A, B; `insertBefore` X with A then B gives A, B, X; appends land at the end in edit order | — |
| Row append | `append` with `one:Row` to a `one:Table` | Row last in table; `newObjectIds[i]` holds the row's, cells' and OEs' IDs | Cell count ≠ the table's columns → InvalidArgument |
| Insert / remove | `insertBefore`/`insertAfter` an OE or row; `remove` an OE (with nested), a row, or a table's OE | Applied in order, all or none | — |
| Concurrent line | Another writer added an OE to the Outline before the lock | Kept (rebuilt from step 3's read) | — |
| Moved date | Basis date ≠ step 3's | ok + `dateMoved` | never StaleWrite |
| Stale target | Target hash ≠ step 3's | StaleWrite, no snapshot, no COM | — |
| Missing hash | `replace`/`remove` with no hash for its target | InvalidArgument, userAction: read the element for its hash | — |
| Bad target | Unknown ID / wrong kind / title / two replace or remove edits on one target / under a removed element | UnknownObjectId / InvalidArgument | before COM |
| Bad fragment | Root not OE or Row, several roots, no 2013 namespace, DOCTYPE | InvalidXml | — |
| Fragment IDs | An `objectID` in `xml` but a replace root's own; `one:OEChildren` in a replace; replacing a table's OE | InvalidArgument | — |
| Empty container | Last OE of an Outline / of a cell; last row | InvalidArgument with spine's userAction | — |
| Protected, no read grant | Any call | ReadNotGranted before the page is read | — |

## Decisions (Phill, 2026-12-08, via the team lead)

- **D1 size:** one plan, no split, though it runs to about 3,500 tokens against the 1,600 limit. Row-edit tasks come after line-edit tasks, so a session can stop cleanly between them.
- **D2 inserts at one anchor:** "two edits on one target" covers `replace` and `remove` only; several inserts at one anchor are allowed and land in edit order (spine AD-7 amended in this branch).
- **D3 `replacedObjectIds`:** every element with an `objectID` at the same position whose ID changed in a rewritten Outline (OEs, tables, rows, cells), not table OEs only (spine AD-7, AD-9, AD-17 amended in this branch).
- **D4 no basis:** an insert-only call with no basis gives no warning; with a `replace` or `remove`, the missing target hash is InvalidArgument.
- **D5 smallest unit:** the Outline is the smallest unit sent; the tool description says lines in a touched Outline are marked as changed by the writing account. No stub-OE work here (see Notes).
- **D6 minimal docs entries:** Phill kept the minimal README and guide entries the packaging tests require (one README row, one guide row, the write-tool count, the repacked guide-plugin copy), an exception to the Never line below; story 6 still writes the real guide text (Phill, 2026-12-08, via the team lead).

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `UpdatePageContentWrite` (l.451-1119) holds the steps to reuse: `AuthorizeAsync` (step 1: parse, read grant, write grant, HTML, paths, links, dialog, `confirmedPaths`/`confirmedLinks`), `Validate` (step 4: `PageWriteCheck.Validate`, `SentPositions.WithoutZ`, `SentDefinitions.Complete`), `CallAsync` (`ColourSwitch`, `RefusedByOneNoteUserAction`), `AfterCallAsync` (`CompareReadBack`, `ReadBackWarnings`, `readBackWithheld`), `Refusal`. `CheckBasis` (l.268) is update_page_content's rule; this tool needs its own check. `PageWrite.ReadAsync` (step 3) and `CheckWithoutReadGrant` hooks stay as they are.
- `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- `Validate(sentXml, pageId, readXml, removeObjectIds)` (l.163): removals must be OEs under sent Outlines, and the descendants of a removed OE are exempt; `CompareReadBack` (l.384) gives `ObjectIdChanged` with `NewObjectId`/`HoldsTable` (backlog 52).
- `src/OneNoteMcp.Xml/ElementSpans.cs` -- `ElementSpans.Page(xml)` → `SpanTree` with `Find(objectID)`, `SpanNode.Start/End/Children/Element`, root `Namespaces`: the span index for the rebuild. `CompactPage.cs` and `SentPositions.cs` are the cut-by-span pattern.
- `src/OneNoteMcp.Xml/PageBasis.cs` -- `From`; only Outlines and OEs (and page-level objects) are hashed, so a row's hash is its cells' OE hashes.
- `src/OneNoteMcp.Xml/Schema/OneNoteApplication_2013.xsd` -- OE: content, then `OEChildren*`, then `LinkedNote?`; `Table` (has `objectID`): `Columns?`, `Row+`; `Row`: `Cell*`; `Cell`: `OEChildren+`.
- `src/OneNoteMcp.Core/UseCases/UpdatePageContentUseCase.cs` -- template for the use case (pipeline, redraw bounce, `ToolMeta`).
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs`, `PageBasisArgument.cs`, `ServerSetup.cs` (l.267 `AddSingleton`, l.391 `WithTools`, l.563 object-argument member check) -- tool template and registration.
- `src/OneNoteMcp.Core/Results/ToolMeta.cs` -- add `NewObjectIds`, `ReplacedObjectIds` (the envelope output schema changes).
- `tests/OneNoteMcp.Tests/UpdatePageContentToolTests.cs`, `FakeGateway.cs` (`UpdateCalls`, the after-update hook at l.123), `Fixtures/synthetic/update-page-Basic.xml` -- test kit to reuse; `Contract/tool-contract.json`, `McpSdkBindingTests.cs` l.482 (tool count 38), `CoverageTableTests.cs`.

## Tasks & Acceptance

**Execution:**
- [x] **Line edits** `src/OneNoteMcp.Xml/ElementEdits.cs` (new), OE ops only -- `ElementEdits.Apply(readXml, pageId, edits)` → rebuilt `one:Page` text (root ID, the read root's namespace declarations, only the touched Outlines), the IDs of removed OEs (for `Validate`'s removals, row cells' top OEs included), the hash targets, and each inserting edit's position path (Outline ID plus child indexes). It also makes every refusal in the matrix as a typed problem. Splice by `SpanTree` spans; a replace keeps the read OE's `OEChildren` spans before the sent `LinkedNote` or end tag; appending to an OE without `OEChildren` wraps the fragment in one, using the read's prefix -- spine AD-7 Element edits.
- [x] `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- move `UpdatePageContentWrite`'s step 1, 4, 7 and read-back code into an abstract `PageXmlWrite : PageWrite` that gets its page XML from a virtual (fixed XML for update; rebuilt from the given read for elements); `UpdatePageContentWrite` keeps every message and constant. Add `UpdatePageElementsWrite`: `CheckWithoutReadGrant` always ReadNotGranted; step 1 rebuilds from step 1's read; step 4 rebuilds from `BasicXml`; its own basis check (targets' hashes only, missing → InvalidArgument, date → `dateMoved`, `pageHash` ignored, step 3's date to COM); result basis and the two meta lists from the read-back -- AD-7, AD-17.
- [x] `src/OneNoteMcp.Core/UseCases/UpdatePageElementsUseCase.cs`, `src/OneNoteMcp.Server/Tools/UpdatePageElementsTool.cs` (+ `PageElementEditArgument`), `ServerSetup.cs`, `ToolMeta.cs` -- the tool (`Destructive = true`), with a description that says only touched Outlines are sent and their lines are marked as changed by the user; register it -- AD-5, AD-14.
- [x] `tests/OneNoteMcp.Tests/ElementEditsTests.cs`, `UpdatePageElementsToolTests.cs` (new; a synthetic page with an Outline holding nested OEs and a table) -- one test per matrix row, byte-identity of untouched spans, the concurrent-line case, `newObjectIds` by position (and null + `readBackDiffers` when not found), `replacedObjectIds` -- Verify.
- [x] **Row edits** `src/OneNoteMcp.Xml/ElementEdits.cs`, `UpdatePageElementsWrite`, tests -- `one:Row` fragments: `insertBefore`/`insertAfter` a row, `append` to a `one:Table`, `remove` a row (its cells' top OEs as removals), cell count = columns, last-row refusal, row `newObjectIds` with cells and their OEs -- the row half of AD-7 Element edits; a session may stop before this task.
- [x] `tests/OneNoteMcp.Tests/Contract/tool-contract.json`, `McpSdkBindingTests.cs` -- snapshot and tool count; the spine's coverage rows 15 and 30 then name the tool in backticks.

**Acceptance Criteria:**
- Given the existing unit suite, when the shared code is moved, then every `update_page_content` and `delete_page_content` test passes unchanged.
- Given a page with two Outlines, when one OE in the first is replaced, then COM's XML holds only the first Outline, and every byte of it except that OE equals the read.
- Given the full suite, then `dotnet build -warnaserror` is clean and every test passes.

## Implementation Notes

- Built 2026-12-08. New: `src/OneNoteMcp.Xml/ElementEdits.cs` (the rebuild by text span, its refusals, `Locate`, `ReplacedIds`, `ResultIds`), `src/OneNoteMcp.Core/Writes/UpdatePageElementsWrite.cs`, `UseCases/UpdatePageElementsUseCase.cs`, `Results/NewObjectIdEntry.cs`, `Server/Tools/UpdatePageElementsTool.cs`, `PageElementEditArgument.cs`. `PageWrite.cs`: `UpdatePageContentWrite`'s steps 1, 4, 7 and read-back moved, unchanged, into the abstract `PageXmlWrite`; `AddWarning` added to `PageWrite`.
- Decision (alone): `ServerSetup.Close` now also closes the object items of an array argument (`edits`), so a misnamed edit member is refused like a misnamed basis member; no other tool has such an array, and the snapshot shows only the new tool changed.
- Decision (alone): the Never line "no guide, README or site edits" met the packaging tests (`GuideSkill_MentionsEveryContractTool`, `Readme_NamesEveryContractTool`, the guide-plugin copy). Minimal entries only: one README tools-table row, one guide tool-table row and the tool count (seventeen to eighteen write tools), `pack-guide.ps1 -Plugin` re-run. Story 6 still owns the real guide text.
- Decision (alone): an insert whose container a later edit in the same call removed is never sent; its `newObjectIds` entry is null with no `readBackDiffers` (nothing was lost). Not found otherwise: null plus `readBackDiffers`.
- Decision (alone): `dateMoved` is added only when the basis carries a date that differs; the date is never compared otherwise. A basis date that isn't a date stays `InvalidArgument`, as for `update_page_content`.
- The OneNote-refused `InvalidXml` advice says to fix the edits (`UpdatePageElementsWrite.RefusedByOneNoteUserAction`; spine AD-9 page-write notes).
- Fix during build: the rebuild skipped a dirty element's own start tag (malformed XML); caught by `ElementEditsTests`, whose every success case also runs `PageWriteCheck.Validate` with the XSD gate.
- Spine coverage rows 15 and 30 now backtick `update_page_elements`.
- Build `-warnaserror` 0/0; unit suite 6720 passed, 4 skipped (pre-existing `ProtectedByPathToolTests` skips), 0 failed, 2026-12-08. No live OneNote.
- Follow-up, not in this ticket: Phill files a separate experiment ticket to test whether an `objectID`-only stub OE counts as unchanged (so unchanged lines in a touched Outline might keep their author). Build nothing for it here.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, 2026-12-08): high 0, medium 1, low 3, false 1, maybe-false 0; plus 1 intent_gap. Patches applied by the build session (the implementer subagent had stopped); build -warnaserror clean, 6721 passed, 4 skipped, 0 failed.
- false -- `ElementEdits.Plan.Remove`: an edit under an element a later edit removes is "silently dropped". The edits apply in order (AD-7), so replace C then remove its parent P leaves the page without C, which is what applying both in order means; C's hash is still compared, and P's own hash covers C anyway. An insert there is a null `newObjectIds` entry (Implementation Notes).
- low / patch -- `EmptyOutlineUserAction` said "insert another OE in the same call", but an insert after the remove is refused (`EmptyOutline` or `UnderRemoved`). Now: "in an edit before the remove".
- medium / patch -- a fragment that passes the shape checks but fails the XSD gate gave positions in XML the caller never saw, with no userAction. `UpdatePageElementsWrite.Validate` now adds `SchemaUserAction` (the server built the XML from the edits; what to check in each xml); test `AFragmentTheSchemaRefusesWhereItGoes_IsInvalidXml_PointingAtTheEdits`.
- low / patch -- the tool description named only table OEs in `meta.replacedObjectIds`; now every element whose ID changed (OEs, tables, rows, cells), as D3.
- low / patch -- spine AD-7 "Which XML each check reads" said step 1 scans the sent fragments; the approved plan's Design Notes scan the page rebuilt from step 1's read (same outcome, no second scanner). The spine sentence now says what the code does.
- intent_gap (resolved: Phill kept the entries, 2026-12-08, D6) -- the frozen Never line "no guide, README or site edits (story 6)" conflicts with the packaging tests (`PluginPackagingTests.GuideSkill_MentionsEveryContractTool`, `Readme_NamesEveryContractTool`, `GuidePluginTests`), which fail for any contract tool the README and guide don't name. The build added the minimal entries (one README row, one guide row, the write-tool count, the packed guide-plugin copy). Not reverted: the only alternative is a failing suite. Needs Phill's call: keep the minimal entries, or another route.

## Design Notes

- Step 1 runs the existing scans on the page rebuilt from step 1's read, not on bare fragments. Untouched elements are "unchanged on the same element", so only the edits count as new: the same outcome as scanning the fragments, with no second scanner.
- A `replace` root without `objectID` gets the target's added by text; with a different one, it is InvalidArgument.
- `meta.newObjectIds`: one `{objectId, descendantIds?}` per inserting edit, in edit order; `descendantIds` lists a new row's cells and their OEs (and an inserted OE's nested ones) in document order. `meta.replacedObjectIds`: an old→new map of every element with an `objectID` whose ID changed at the same position in a sent Outline (D3).
- Result `elementHashes`: the replaced or new elements, their ancestor OEs and Outlines, the parents of removed elements, and the elements re-created under new IDs (D3), where hashed, all from the read-back.
- Considered copying `UpdatePageContentWrite`'s checks; going with the shared base, because the HTML, path and link gates are security code and must not fork.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live check (hitl, main session, after build): on a large table page, append a row, edit a cell and remove a row; add an OE in OneNote between the read and the write and confirm it survives; `restore_from_journal` restores the old content as a new page; try row edits in a merged table, a nested table and a cloud notebook, and record any that need `NotSupported`; measure the tokens of the reported 16-row, 9-cell update; record whether row and cell IDs survive a rewrite.

### Live check (Phill + main session, 2026-12-08, build 0.14.0-rc.1, MCP Test Cloud > Probes)

All passed; no case needs `NotSupported`.

- **Table edits (9 columns, 40 rows):** one call appended a row, replaced a cell's OE and removed a row; all applied. The Table, every Row and every Cell kept its objectID, and so did the edited cell's OE. Only the OE holding the table got a new ID, reported in `replacedObjectIds` with a `readBackDiffers` note. `newObjectIds` held the row, its 9 cells and their OEs, all present in the re-read. A row remove is checked through its cells' OE hashes (rows have no hash of their own), as designed.
- **Line typed by hand:** Phill typed a line in OneNote after the read; a replace in the same Outline with the older basis returned ok with `dateMoved`, and the typed line was still there.
- **Journal restore:** `restore_from_journal` on the first edit's entry made a new page with the content before the edit.
- **Nested table:** row append to the inner table, replace of an inner cell's OE, append of an OE to a cell, and a remove of an outer row: all applied; both table-holding OEs got new IDs, both reported.
- **Merged cells:** after Phill merged two cells in OneNote, the read shows a plain table with one fewer column and the merged cell holding both contents (the 2013 schema has no span). A row append with the new column count, and replaces in the merged table and its nested table, all applied.
- **Size:** appending 16 rows of 9 cells took 17.6k characters sent and 33.6k returned, against about 514k tokens for the same change before. A compact read of the 40-row page is 99k characters, a full read 299k.
- **Untouched Outlines:** their OEs kept their `lastModifiedTime`; every OE in a touched Outline got a new one (matches the #292 finding).
- Cloud notebook: all of the above ran in a cloud (OneDrive) notebook.
