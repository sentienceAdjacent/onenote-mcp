---
title: 'create_section_group gives the same answer as rename for a name with a dot'
type: 'bugfix'
ticket: '66'
created: '2026-12-06'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: []
baseline_revision: '24380c2de5e90cc6e2be49cb6a18c1b6fba00f3a'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `create_section_group` refuses any name with a `.` before COM, while `rename_hierarchy_object` gives a section group the same name. The refusal is deliberate: OneNote's `OpenHierarchy(cftFolder)` fails `0x80042018` for a dotted name (5.3 sitting, 2026-11-15), and Phill chose a two-call recipe instead (5.7 plan Q4 b: create without the `.`, then, with the user's OK, rename). That recipe was proven live 2026-11-15 ("v12" renamed to "v1.2" survived a sync and a OneNote restart). GitHub #233 asks the two tools to agree.

**Approach:** `create_section_group` runs the proven recipe itself: it creates the group under a stand-in name without the `.`, then renames it to the asked name with one `UpdateHierarchy`, and reads it back. Where rename refuses a group (a notebook stored on OneDrive), create refuses a dotted name the same way.

## Boundaries & Constraints

**Always:** the name rules in `SectionFileNames.NameProblem` still apply first; the existing-name step (`alreadyExisted`, other-kind clash) uses the asked dotted name; the stand-in never clashes with a live sibling of either kind (ignoring case); the message never quotes the name; a failure after the create names the new group's ID, so the caller can rename or delete it; `ComGateway.CreateSectionGroupAsync` keeps its defence-in-depth dot refusal.

**Decisions (Phill, Inbox, 2026-12-06):** Q1 (a) `create_section_group` runs create-then-rename itself (not: rename also refuses; not: close as by design). Q2 a dotted group create in a OneDrive notebook is `NotSupported`, as rename. Q3 the stand-in is the name with every `.` removed, then " 2", " 3"… on a clash. Q4 the spine edits (l.346, AD-7 `Create` row) and a `.memlog.md` entry go in this change.

**Never:** a retry of either write (AD-3); a rename journal entry for the just-made group (Create has none, AD-7); changing `rename_hierarchy_object`'s behaviour; touching sections or notebooks (they already take a `.`).

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Dotted, local | "Notes 2.0" under a local notebook | `OpenHierarchy` with "Notes 20", then `UpdateHierarchy` name "Notes 2.0"; ok, `meta.objectId` the new ID | none |
| Stand-in taken | sibling "Notes 20" exists | stand-in "Notes 20 2" (first free " N") | none |
| Already exists | live group "Notes 2.0" | ok, `alreadyExisted`, no COM | none |
| Other kind | live section "Notes 2.0" | `InvalidArgument`, no COM | as today |
| OneDrive notebook | dotted name, parent in a cloud notebook | `NotSupported` before COM, `userAction`: create it in OneNote, or use a name without `.` | not retryable |
| Rename fails | `UpdateHierarchy` throws after the create | error with the mapped code; message names the new ID and says it kept a name without the `.` | `outcomeUnknown` only on a disconnect, as today |
| Read-back differs | re-read shows another name | ok, warning `readBackDiffers` | none |
| Undotted | "Notes" | unchanged path, one `OpenHierarchy` | none |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/UseCases/CreateHierarchyUseCase.cs` -- l.50-51 `GroupPeriodUserAction`; l.389-393 the step-1 dot refusal (move it to after the read); `Validate` (~l.404-433) has the sibling read and `alreadyExisted`; `CallAsync` (~l.436-448) does the create. `WriteOperation.FailureNote` is the hook for "the group exists" text.
- `src/OneNoteMcp.Core/SectionFileNames.cs` -- l.110-122 `GroupPeriodUserAction`, `GroupPeriodProblem`: reuse; reword the user action.
- `src/OneNoteMcp.Core/Writes/HierarchyWrite.cs` -- rename: l.231 how the `UpdateHierarchy` XML is sent; l.504-506 + l.517-524 the OneDrive test (`HierarchyWalk.OwningNotebookAsync` + `CloudNotebookCreate.IsUrl`) and `CloudGroupUserAction`. Reuse the test, don't call the rename write (it takes its own lock).
- `src/OneNoteMcp.Core/UseCases/HierarchyRules.cs` -- `Named(parent, name, exceptId)` for the stand-in clash check.
- `src/OneNoteMcp.Com/ComGateway.Writes.cs` -- l.119-160 `CreateSectionGroupAsync`, l.348 `UpdateHierarchyAsync`: no change.
- `src/OneNoteMcp.Server/Tools/CreateSectionGroupTool.cs` l.26-27, `plugin/skills/guide/SKILL.md` l.68, `plugin/skills/guide/references/hierarchy-writes.md` recipe 1, `README.md` (dotted-group line) -- wording.
- `tests/OneNoteMcp.Tests/CreateHierarchyToolTests.cs` l.293-312 (the refusal theory to replace), `tests/OneNoteMcp.Tests/UpdateHierarchyToolTests.cs` l.245, l.397 (rename fixtures, cloud group), `tests/OneNoteMcp.Tests/Contract/tool-contract.json` (description snapshot).
- Spine `architecture-onenote-mcp.md` l.346 and AD-7 `Create` row l.500 -- the rule and the extra `UpdateHierarchy`.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/UseCases/CreateHierarchyUseCase.cs` -- drop the step-1 refusal; for a dotted group, after `Validate`'s sibling checks: OneDrive refusal, pick the stand-in, create, `UpdateHierarchy` the name, read back; failure note names the ID -- one call gives rename's answer.
- [x] `src/OneNoteMcp.Core/SectionFileNames.cs` -- stand-in helper (remove `.`, trim, first free " N"); reword `GroupPeriodUserAction` for the OneDrive refusal.
- [x] `src/OneNoteMcp.Server/Tools/CreateSectionGroupTool.cs`, `plugin/skills/guide/SKILL.md`, `plugin/skills/guide/references/hierarchy-writes.md`, `README.md` -- say a dotted name works, except in a OneDrive notebook; regenerate `tool-contract.json`.
- [x] `tests/OneNoteMcp.Tests/CreateHierarchyToolTests.cs` -- one test per matrix row.
- [x] `tests/OneNoteMcp.Tests/UpdateHierarchyToolTests.cs` (or a new `GroupNameAgreementTests.cs`) -- theory over "A.B", "Notes 2.0", "v1.2": create and rename both ok in a local notebook, both `NotSupported` in a OneDrive one.
- [x] spine l.346, l.500 and `architecture-onenote-mcp/.memlog.md` -- record the decision (Phill, 2026-12-06, #233).

**Acceptance Criteria:**
- Given a dotted name, when create and rename run on the same kind of parent, then both give the same outcome code.
- Given the build, when `dotnet build OneNoteMcp.slnx -warnaserror` and the unit tests run, then both pass.

## Design Notes

Why not `UpdateHierarchy`-create (OneMore's `AddTopSectionGroupCommand` appends `<one:SectionGroup name=…>` with no ID to the notebook XML and calls `UpdateHierarchy`, with no dot check): one write instead of two, but unprobed here for dotted names, for folders on disk and for cloud notebooks, and it resends every sibling (OneMore warns an omitted sibling is deleted). The chosen path uses only calls already proven live.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (Phill, MCP Test notebooks only):**
- MCP Test: `create_section_group` "Dot Check 1.2" -> ok; `get_hierarchy` and OneNote show "Dot Check 1.2"; still there after a sync and a OneNote restart; delete it after.
- MCP Test, with a sibling "Dot Check 12" present: the dotted create still works and leaves no second stand-in group.
- MCP Test Cloud: the same create -> `NotSupported`, nothing created.

## Implementation Notes

- The dotted path lives in `CreateInParent` (`CreateHierarchyUseCase.cs`): step 3 also finds the owning notebook's path (the parent's own when it is a notebook, else `HierarchyWalk.OwningNotebookAsync`), step 4 refuses OneDrive and picks the stand-in after the existing-name checks, step 7 creates then sends `HierarchyUpdate.Rename` (schema-checked) through `CallNamingFailureNoteAsync`, and `AfterCallAsync` reads the group back at `self`. `FailureNote` names the new ID once it exists, so the pipeline's cancel and deadline messages carry it too.
- `SectionFileNames.GroupStandIn` also skips a candidate that fails `NameProblem` ("CO.N" gives "CON 2") and cuts a long stem to fit the number within 128.
- Follow-up (Phill, 2026-12-06, via team lead): a disconnect during the rename gave AD-9's shared outcome-unknown `userAction`, which invites a re-call. `OneNoteException.UserActionCoversUnknownOutcome` (opt-in, kept by `WritePipeline`'s rewrap) lets `StandInKeptUserAction` win; `ToolErrors.From` honours it. Opt-in so mapped HRESULT advice on other writes never replaces the re-read text. Spine l.346 and `.memlog.md` updated.
- `tool-contract.json` needed no regeneration: the snapshot strips descriptions, and no schema changed.

## Plan Change Log

## Review Triage Log

### Pass 1 (quick, 2026-12-06): high 0, medium 1, low 3, false 0, maybe-false 0, rejected 2

| # | Finding | Verdict | Route | Evidence / action |
|---|---------|---------|-------|-------------------|
| 1 | `CreateHierarchyUseCase` rename after create keeps the error's `retryable` and `userAction` | medium | patch | `WriteOperation.CallNamingFailureNoteAsync` (l.75-84) rethrows with `ex.Retryable`/`ex.UserAction`; a `ModalDialogOpen` (retryable) invites a re-call, which misses `alreadyExisted` (the group has the stand-in name) and makes a second group. Fixed: `retryable: false`, a `userAction` to rename or delete the named group, never re-call create; tests assert it. |
| 2 | Gateway's defence-in-depth refusal reuses `GroupPeriodUserAction`, now worded for OneDrive | low | reject | Real, but reachable only through a bug (the use case never sends a dotted name to the gateway); the fix adds a new constant. |
| 3 | README `create_section_group` row: ", A name" | low | patch | Comma made a full stop. |
| 4 | Plan task for spine and memlog left unticked | low | reject | Fix edits this plan (rule); ticked as bookkeeping. |
| 5 | Closing brace on the assert's line in `Group_Undotted_IsOneOpenHierarchy_WithNoRenameOrReadBack` | low | patch | Moved to its own line. |
