---
title: 'Refuse a notebook package when the notebook has no section to pack'
type: 'bugfix'
ticket: '65'
created: '2026-12-04'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
baseline_revision: 'dac8e0282c2063b47e29b18540250bf3952b817f'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `publish` of a notebook as a package, when the notebook holds nothing OneNote will pack, raises OneNote's modal "only contains sections with sensitivity labels… can't be saved as .onepkg" dialog. The call times out (run 012: 5 min, `Timeout`) and every later write fails `0x80042030` until a person closes the dialog.

**Approach:** Add one more pre-COM refusal to the notebook-package check that already refuses locked and unsynced sections: a notebook with no section outside its recycle bin is refused, at step 1 and again under the lock, and `Publish` is never called.

## Boundaries & Constraints

**Always:** Refuse before any COM export call, at step 1 and in `ReadAsync` under the lock (the notebook may be emptied in between). Messages name the notebook ID only, never a name (AD-9, AD-21). Sections at any depth count, inside section groups too.

**Never:** Change page or section exports, the locked/unsynced/read-grant checks, or their order. No retry, no dismissing dialogs. No change to `open_package`'s product code (it takes a `.onepkg` path, never a notebook). No real notebook names in files.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Empty notebook | notebook XML with no `one:Section` | refused, 0 `Publish` calls, nothing on disk | `NotSupported` (Q2), `retryable: false`, userAction "add a section or export another notebook" |
| Recycle bin only | sections only under `OneNote_RecycleBin` / `isInRecycleBin` / `isDeletedPages` | refused as above | same |
| One live empty section | one live section, 0 pages | published as today | none |
| Live section in a group | only live section nested in a section group | published as today | none |
| Emptied before the lock | step-1 read has a live section, the locked re-read has none | refused, 0 `Publish` calls | same |

## Decisions (Phill, Inbox, 2026-12-04)

- **Q1 Nothing to pack (A):** a notebook with no section outside its recycle bin. Sections inside section groups count; an empty live section counts as packable.
- **Q2 Error code (A):** `NotSupported`, `retryable: false`, as the unsynced-page refusal. No public contract change.
- **Q3 Integration tests (A):** the two integration tests that package the throwaway first make sure it has a live section, creating one if needed, so coverage stays.
- **Q4 Recycle-bin protected sections (A):** a protected section in the recycle bin failing a package with `SectionLocked` is out of scope: record it in deferred work, don't fix.

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/UseCases/PublishUseCase.cs` -- `RefuseASectionThatWouldBlockThePackageAsync` (called from `AuthorizeAsync` and `ReadAsync`) already reads the notebook at `HierarchyScope.Sections` and refuses locked/unsynced. Add the empty check there, using `HierarchyNode.InRecycleBin` per section. Add a `NotebookNothingToPackUserAction` const beside `NotebookNotDownloadedUserAction`; extend the class summary.
- `src/OneNoteMcp.Xml/HierarchyNode.cs` -- `Sections()` returns every section at any depth, recycle bin included; `InRecycleBin` covers `isInRecycleBin`/`isDeletedPages`. Check that a section inside the `OneNote_RecycleBin` group carries `isInRecycleBin`; if a fixture shows it may not, reuse `NotebookSections` (`src/OneNoteMcp.Xml/NotebookSections.cs`), which skips the bin group itself. Don't change `HierarchyNode`.
- `tests/OneNoteMcp.Tests/PublishToolTests.cs` -- pattern: `NotebookSections(...)` fixture, `Error(..., code)`, `AssertRefusedAsync()`, `HookedGateway.BeforeHierarchy` for the under-the-lock case (see `ANotebookWhoseSectionStopsBeingAvailableBeforeTheLock_...`).
- `tests/OneNoteMcp.Integration/PublishIntegrationTests.cs:217` and `OpenPackageIntegrationTests.cs:70-75` -- both package the local throwaway; the open_package test calls `TestNotebook.PublishAsync` straight through the gateway, so it hit the dialog itself (run 012 log: "The package didn't land"). See Q3.
- `architecture-onenote-mcp.md` AD-11 Formats by scope (line ~389) and Exports (~686), AD-21 Exports (~1000) -- add the rule beside the locked/unsynced ones.
- `plugin/skills/guide/references/exports-and-packages.md:20-29` and `README.md` Exports section -- one line each.

## Tasks & Acceptance

**Execution:**
- [x] `tests/OneNoteMcp.Tests/PublishToolTests.cs` -- add the matrix rows as tests (empty, bin only, live empty section published, nested live section published, emptied before the lock) -- the ticket's Verify.
- [x] `src/OneNoteMcp.Core/UseCases/PublishUseCase.cs` -- the check, const and summary -- the fix.
- [x] `tests/OneNoteMcp.Integration/PublishIntegrationTests.cs`, `OpenPackageIntegrationTests.cs` -- per Q3 -- stop the suite raising the dialog itself.
- [x] `architecture-onenote-mcp.md`, its `.memlog.md`, `exports-and-packages.md`, `README.md` -- record the rule and Phill's answers.
- [x] `publish` tool description (`src/OneNoteMcp.Server`, grep the tool's `[Description]`) -- mention the new refusal if it already lists the locked/unsynced package refusals.
- [x] `_bmad-output/initiative-onenote-mcp-v1/deferred-work.md` -- append one entry per Q4 (protected section in the recycle bin makes a notebook package `SectionLocked`; whether OneNote packs the bin is unprobed).

**Acceptance Criteria:**
- Given an empty throwaway MCP Test notebook, when `publish` packages it, then the refusal comes back at once and no dialog opens (a person watches OneNote).
- Given run 012's integration suite, when it runs, then neither package test raises the dialog.

## Implementation Notes

- Run nothing that touches OneNote: never set `ONENOTE_MCP_INTEGRATION`, never touch `%APPDATA%\OneNoteMcp` or `%LOCALAPPDATA%\OneNoteMcp`. No commits, no stash, no push. Only `MCP Test*` names in files; no user paths or account IDs.
- Live-check here means: the integration project must build and its offline run (`dotnet test tests/OneNoteMcp.Integration` without the env var) must pass (tests skip).
- For the check, reuse the existing pattern: `NotebookSections.Find(xml).Where(s => !s.InRecycleBin)` (as `RestoreFromJournalUseCase.cs:369`), on the same Sections-scope XML already read in `RefuseASectionThatWouldBlockThePackageAsync`.
- Order decision: keep the locked/unsynced/grant checks first and unchanged ("Never: change ... their order"), and add the empty check after them. A bin-only notebook with a locked bin section therefore stays `SectionLocked` (Q4, deferred).

## Plan Change Log

## Review Triage Log

| # | Lens | Finding | Verdict | Evidence | Route |
|---|------|---------|---------|----------|-------|
| 1 | quick | `EnsureLiveSectionAsync` seeds an empty section; an empty-only notebook may still raise the dialog in the integration package tests | medium | Spine lines 114/380: `Publish` of an empty section failed `0x80042006`; nothing shows an empty-only notebook packs. Product rule (Q1) unchanged; only the test seed gets a page. | patch |
| 2 | quick | Open-package test skips its read-grant part when only the empty seed is packed | medium | `OpenPackageIntegrationTests` skips on "The copy listed no page"; same root fix as 1 (seed page). | patch (with 1) |
| 3 | quick | Pending live check not tracked in the spine's Deferred table | low | Backlog 43 added a Deferred row for its pending live check; this change added none. Direct one-row addition. | patch |

## Design Notes

Evidence (2026-12-04 run 012 log, read this session): `TheThrowawayNotebook_ExportsAsAPackage_WithNoRefusal` passed its "no encrypted section" assert, then timed out at 5 min; the rerun passed in 2 s. The log doesn't show what the throwaway held, so "no live section" is **inferred**: the test tenant has no sensitivity labels (spike 3.1 LB), so the dialog's label wording looks like OneNote's generic "nothing to pack" text. The live check must first reproduce it on an empty throwaway before trusting the rule.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass, new tests included.
- `dotnet test tests/OneNoteMcp.Integration` (no env var) -- expected: builds, all skip/pass.

**Manual checks (if no CLI):**
- Live sitting with Phill: an empty throwaway and a recycle-bin-only throwaway, each refused with no dialog; a throwaway with one empty live section packs.

**Live check (2026-12-04, about 20:47 UTC, Phill present, build from this branch over onenote-dev, a test throwaway notebook whose only sections were in its recycle bin, one run each):**
- Old build (v0.12.0-rc.1): `publish` as a package raised OneNote's modal "This notebook only contains sections with sensitivity labels which cannot be exported to the .onepkg format…"; the tool timed out after 300 s (`Timeout`, `outcomeUnknown`) and no file landed.
- Fixed build, same call: `NotSupported` in 0.4 s, `userAction` naming "no section outside its recycle bin", nothing sent.
- After adding one empty section: the package landed in 0.8 s (an empty live section is packable).
- Not run: a notebook with no section at all, a live section inside a section group (unit tests only). The inferred cause in Design Notes is now measured.
