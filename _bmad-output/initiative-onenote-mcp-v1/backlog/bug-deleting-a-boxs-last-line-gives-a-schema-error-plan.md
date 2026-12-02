---
title: 'Deleting a box''s last line gives a schema error'
type: 'bugfix'
ticket: '51'
created: '2026-12-02'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: 'e0de83c4235fe4bbd1621f02d7e5fbef88098db2'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Sending an Outline whose every OE is named in `removeObjectIds` (so the sent Outline holds no OE) fails the schema gate with "doesn't match the OneNote 2013 schema … (one:OEChildren)". The cause is right (an Outline can't be empty), but nothing tells the model what to do: delete the whole box with `delete_page_content`. The same schema error hits an OE sent with an empty `one:OEChildren` (all its nested lines removed).

**Approach:** In `PageWriteCheck.Validate`, before the schema gate, refuse a sent Outline (with an `objectID`) that holds no OE with `InvalidArgument` and a `userAction` naming `delete_page_content` with that Outline's `objectID`; refuse an OE whose `one:OEChildren` holds no OE with `InvalidArgument` and a `userAction` to leave the empty `one:OEChildren` out.

## Boundaries & Constraints

**Always:** the refusal happens before the journal and COM; ID-naming follows AD-21 (counts only without a read grant); removing some OEs still passes as today; XML that isn't well-formed still gets today's schema message.

**Never:** switch to `delete_page_content` automatically (the user's change stays explicit); change other schema messages; edit the caller's XML.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Last line removed | Outline X sent with an empty `one:OEChildren`, its only OE in `removeObjectIds` | Refused before COM | `InvalidArgument`; userAction: delete the box with `delete_page_content`, objectId X |
| Every line removed | 3-line Outline, all 3 in `removeObjectIds`, Outline sent with no `one:OEChildren` | Same refusal | as above |
| Some lines removed | 3-line Outline, 1 removed | Passes as today | none |
| Nested list emptied | OE sent with `<one:OEChildren/>`, its children removed | Refused before COM | `InvalidArgument`; userAction: leave out the empty `one:OEChildren` |
| New empty Outline | Outline without `objectID` and no OE | Today's schema refusal | unchanged |
| Not well-formed | Broken XML | Today's schema refusal | unchanged |
| No read grant | Protected section, empty sent Outline | Not reachable: no-grant writes can't send objectIDs (ReadNotGranted first) | unchanged |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- `Validate` (:118): schema gate at :125 (`SchemaValidation.Problems`), then parse (:131), removal checks (:165-209). XNames `Outline`, `OE`, `OEChildren` exist (:104-109). New checks go before :125, on a tolerant parse (skip them if the text isn't well-formed).
- `PageWriteProblemKind` / `PageWriteProblem` (same project) -- add kinds (e.g. `EmptyOutline`, `EmptyOeChildren`) carrying the objectIDs.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `UpdatePageContentWrite.Refusal(problem)` (:~798) maps kinds to `ErrorCode`, message and `userAction`; follow the existing kinds' pattern and the `NamesIds` rule.
- `plugin/skills/guide/references/page-writes.md` recipe 3 (Remove content) -- one sentence: to remove a box's last line, delete the box with `delete_page_content`.
- Tests: `tests/OneNoteMcp.Tests/PageWriteCheckTests.cs` (fixture `synthetic/update-page-Basic.xml`), `tests/OneNoteMcp.Tests/UpdatePageContentToolTests.cs` (end to end, `gateway.UpdateCalls` empty on refusal).

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/PageWriteCheck.cs` + `PageWriteProblemKind` -- the two pre-schema checks and kinds
- [x] `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- map the kinds to `InvalidArgument` with the userActions above
- [x] `tests/OneNoteMcp.Tests/PageWriteCheckTests.cs`, `UpdatePageContentToolTests.cs` -- one test per matrix row; refusal makes no COM call and no journal entry
- [x] `plugin/skills/guide/references/page-writes.md` -- the recipe sentence; tool description in `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` only if it describes removal and would mislead

**Acceptance Criteria:**
- Given a one-line box on a "Probe 45" page, when its only line is removed via `removeObjectIds`, then the call is refused naming `delete_page_content` and the box's objectID, and following that advice deletes the box.
- Given a box with a nested list, when every nested line of one item is removed, then the refusal says to leave out the empty `one:OEChildren`, and sending it that way succeeds with the item kept.

## Implementation Notes

### Live acceptance checks (2026-12-02, onenote-dev on this branch's build, a new "Probe 45" page)
- One-line box, its only line removed: refused InvalidArgument, userAction names delete_page_content with the box's objectID; following it deleted the box.
- Nested list emptied (OE sent with an empty one:OEChildren, the nested line in removeObjectIds): refused InvalidArgument with the "leave out the list" advice; sent that way it succeeded, the item kept and the nested line gone, no warnings.

## Plan Change Log

## Review Triage Log

### Pass 1 (quick lens, 2026-12-02)

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | EmptyOutline advice fires for a wrong page ID or an objectID that isn't this page's Outline | low | patch | `EmptyContainer` runs before PageIdMismatch/UnknownObjectId/WrongElement; following the advice then fails |
| 2 | Guide's nested-list sentence omits removeObjectIds | low | patch | Without it the call fails OeOmitted (`PageWriteCheck.cs:212-221`); the server's userAction says it |
| 3 | Emptying a table cell still gets the bare schema error | medium | defer | XSD :573/:636 require a cell's OEChildren with ≥1 OE; the right advice needs a live measurement of what OneNote accepts for an emptied cell |
| 4 | Spine AD-7 step-4 check list not updated | low | patch | architecture :421 |
| 5 | Matrix rows tested only at check level (not well-formed); no-grant row untested | low | patch (not-well-formed end to end); no-grant: false | No-grant writes can't carry objectIDs (ReadNotGranted first, existing tests pin it) |

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- The two live checks, run by the main session with onenote-dev on this branch's build.
