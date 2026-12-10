---
title: 'Compact hierarchy listing (#324)'
type: 'feature'
ticket: '324'
created: '2026-12-09'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: false
baseline_revision: 'd638670e1b9237ee7772d7ddac4f0cae57f5ee43'
context:
  - '{project-root}/CLAUDE.md'
warnings: []
deferred:
  - summary: >-
      Kept-attribute list (ID, name, nickname plus pageLevel, isInRecycleBin, isRecycleBin, isDeletedPages, locked, encrypted, readOnly) is a marked assumption against the issue's "names and IDs only"; Phill to confirm before 1.1.0 is tagged.
    evidence: |-
      Plan Boundaries "MARKED ASSUMPTION"; the list is now in the tool description, README, guide and spine AD-4, and removing an attribute after a tag is an AD-14 contract change.
    location: >-
      src/OneNoteMcp.Xml/CompactHierarchy.cs
    severity: medium
---

<intent-contract>

## Intent

**Problem:** `get_hierarchy` returns OneNote's hierarchy XML unchanged, about 230 characters per page, so a sections- or pages-level listing of a real machine (about 97k characters measured at sections level) sits at the inline result limit. Most of those characters are paths, dates and colours a caller listing things doesn't need (GitHub issue #324).

**Approach:** An optional `compact` boolean on `get_hierarchy` (default `false`, same name and shape as `get_page_content`'s compact read, #292). With `compact: true` each `one:Notebook`, `one:SectionGroup`, `one:Section` and `one:Page` keeps only its identity and the few flags that change what an item is; every other attribute is cut by text span, as `CompactPage` does. Access withholding (AD-21), locked warnings and `meta` are computed from the full read exactly as today.

## Boundaries & Constraints

**Always:**
- Kept attributes (allow-list, unprefixed, no namespace): `ID`, `name`, `nickname`, `pageLevel`, `isInRecycleBin`, `isRecycleBin`, `isDeletedPages`, `locked`, `encrypted`, `readOnly`. Everything else on those four elements (`path`, `lastModifiedTime`, `dateTime`, `color`, `isUnread`, `isCurrentlyViewed`, `isCollapsed`, `isSubpage`, `areAllPagesAvailable`, unknown future ones…) is cut, each with the whitespace before it. MARKED ASSUMPTION: the issue says "names and IDs only"; the flags are kept because without them a recycle-bin item, a subpage or a locked/protected section is indistinguishable from a normal one, and they cost a few characters. Flag for Phill.
- Only elements in the 2013 namespace with local name Notebook, SectionGroup, Section or Page are touched, at any depth including the root. Namespace declarations (`xmlns:one`), prefixed or namespaced attributes, other elements (`one:Notebooks`, `one:OpenSections`, `one:UnfiledNotes`, `one:Meta`), text and every other byte stay as OneNote returned them; never re-serialise. With nothing to cut the input string itself comes back.
- The cut runs last in `GetHierarchyUseCase`, after the AD-21 page removal and the locked-section scan, so warnings, `meta.withheld` and grants are identical to a non-compact read of the same XML.
- Malformed XML throws `OneNoteXmlException` (via `XmlPositions.NotWellFormed`), wrapped by the use case's `Readable` like the other reads.
- Tool description says: compact keeps names, IDs and those flags; a hierarchy write's `basis` (`lastModifiedTime`) and a notebook's `path` need a read without compact.
- AD-14: an optional argument is an addition after the published tag v1.0.0, so the version goes to `1.1.0-rc.1` (Directory.Build.props, guide-plugin plugin.json via the pack script) and the contract snapshot's `contractVersion` to `1.1`.
- No live OneNote: never set ONENOTE_MCP_INTEGRATION, never start OneNoteMcp.exe or OneNote. No real notebook, person or employer names, user paths or account IDs in code, tests, docs (use "notebook A", "Trip plans").

**Never:**
- No change to `find_pages`, `find_meta` or any other tool's output; no compact for them in this story.
- No removal of whole elements (`one:Meta` stays); no attribute rewriting other than the cut.
- No change to the default (`compact` false) output: still byte-identical.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| DEFAULT | `get_hierarchy` without `compact` or `compact: false` | XML byte-identical to the gateway's | none |
| COMPACT_PAGES | root read at scope pages, `compact: true` (fixture `mcp-test/hierarchy/root-pages.xml`) | every Notebook/SectionGroup/Section/Page keeps exactly its kept attributes in original order and text; `path`, `lastModifiedTime`, `dateTime`, `color` gone; `xmlns:one` and `one:Meta` unchanged; result shorter and well-formed | none |
| NOTHING_TO_CUT | XML whose hierarchy elements have only kept attributes | same string instance returned | none |
| ODD_FORMATTING | attributes split by CRLF/tabs, single quotes, spaces around `=`, a prefixed attribute (`xml:lang` or `x:foo` with its own xmlns) on a Section | only allowed-list cuts happen; prefixed/namespaced attributes and declarations stay | none |
| START_NODE_ROOT | a read starting at a section (root is `one:Section` with `path`) | root's `path`/`lastModifiedTime`/`color` cut too | none |
| WITHHELD | broad compact read over a password-protected section without grant | section kept (with `encrypted`), its pages removed, `meta.withheld` and `readNotGranted` warning same as non-compact | none |
| LOCKED | compact read containing a locked section | `sectionLocked` warning as non-compact; `locked="true"` kept | none |
| MALFORMED | not-well-formed XML to the cut | `OneNoteXmlException` | tool returns its usual unreadable-XML error envelope |

</intent-contract>

## Code Map

- `src/OneNoteMcp.Xml/CompactPage.cs` -- the pattern to mirror: XmlReader walk, `XmlPositions.AttributeSpan(reader)` gives each attribute's span with its leading whitespace, `XmlPositions.ReaderSettings`, `XmlPositions.NotWellFormed(ex)`, StringBuilder splice, return input when no cuts. `XmlPositions` is internal to the Xml project.
- `src/OneNoteMcp.Xml/CompactHierarchy.cs` -- NEW: `public static class CompactHierarchy` with `KeptAttributes` (IReadOnlySet<string>, ordinal) and `Cut(string hierarchyXml)`. Same xml-doc style as CompactPage (cite spine AD-4 and #324).
- `src/OneNoteMcp.Core/UseCases/GetHierarchyUseCase.cs` -- add overload `ExecuteAsync(context, startNodeId, scope, bool compact, ct)`; keep the existing 4-arg overload delegating with `compact: false` (other callers/tests use it). Apply `Readable(() => CompactHierarchy.Cut(xml))` just before building `ToolSuccess`. Update the class summary.
- `src/OneNoteMcp.Server/Tools/GetHierarchyTool.cs` -- add `[Description(...)] bool compact = false` after `scope`, pass it through; add a sentence to the tool Description.
- `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- add `compact` {type boolean, default false} to get_hierarchy's input schema (run ToolContractTests; it prints the replacement JSON on mismatch) and `contractVersion` 1.1.
- `tests/OneNoteMcp.Tests/McpSdkBindingTests.cs` -- `SnapshotToolProperties_CoverEveryToolWithArguments` count +1 and comment note "get_hierarchy's compact, #324"; any "Its arguments are:" message for get_hierarchy.
- `tests/OneNoteMcp.Tests/LargeResultTestKit.cs` -- `Hierarchy()` helper may gain `bool compact = false`.
- Other tests calling `GetHierarchy(...)` positionally with a CancellationToken may break when the parameter is inserted; fix call sites (use named args).
- `Directory.Build.props` -- Version 1.0.0 -> 1.1.0-rc.1. Then `pwsh -File scripts/pack-guide.ps1 -Plugin` regenerates `guide-plugin/` (plugin.json version and guide copy); commit its output.
- `plugin/skills/guide/references/tools.md` -- get_hierarchy row (line ~29): mention `compact: true` (names, IDs and kept flags only; much shorter; read without it for a write's `lastModifiedTime` basis or a `path`). Source of the guide; `guide-plugin/` is generated from it.
- `README.md` -- tool table row for get_hierarchy: one clause about `compact: true`.
- `_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md` -- AD-4 exceptions list (~line 147, "The server never adds, changes or removes …"): add a bullet for the compact hierarchy listing; AD-14 (~line 832 area): add a bullet that `compact` on `get_hierarchy` (#324) is an addition taking 1.1 (newest tag v1.0.0, checked 2026-12-09).
- `tests/OneNoteMcp.Tests/Fixtures/mcp-test/hierarchy/*.xml` -- captured fixtures to test against (read via existing fixture helpers, see how GetHierarchyToolTests / XmlModelTests load fixtures; `RepoPaths.cs`).

## Tasks & Acceptance

**Execution:**
- [x] `tests/OneNoteMcp.Tests/CompactHierarchyTests.cs` -- NEW, written first (TDD): unit tests for every matrix row that is pure XML (COMPACT_PAGES on root-pages.xml and notebook-Sections.xml, NOTHING_TO_CUT, ODD_FORMATTING, START_NODE_ROOT on section-Pages.xml, MALFORMED), plus a size test: on root-pages.xml and on a generated realistic hierarchy (3 notebooks x 15 sections x 30 pages, OneNote-shaped IDs and attributes, local paths like `C:\\Users\\user\\Documents\\OneNote Notebooks\\Notebook A\\Trip plans.one`, neutral names) assert compact length <= 50% of full, and write both sizes with `TestContext.Current.SendDiagnosticMessage` or output helper. Also assert every ID and name of the full read is still present.
- [x] `src/OneNoteMcp.Xml/CompactHierarchy.cs` -- implement the cut.
- [x] `src/OneNoteMcp.Core/UseCases/GetHierarchyUseCase.cs`, `src/OneNoteMcp.Server/Tools/GetHierarchyTool.cs` -- wire `compact`.
- [x] `tests/OneNoteMcp.Tests/GetHierarchyToolTests.cs` -- tool-level tests: DEFAULT, compact via the tool, WITHHELD and LOCKED with compact (reuse helpers already used for those cases in GetHierarchyToolTests / ProtectedSectionKit).
- [x] Contract snapshot, McpSdkBindingTests, version bump, pack-guide, guide/README/spine text -- as in Code Map.

**Acceptance Criteria:**
- Given an MCP client calling `get_hierarchy` with `compact: true`, when the result returns, then its `xml` holds every ID and name of the full read and none of `path`, `lastModifiedTime`, `dateTime`, `color`, and its warnings and `meta.withheld` equal a non-compact call's.
- Given the tool list, when a client reads `get_hierarchy`'s schema, then `compact` is an optional boolean defaulting to false and the server version is 1.1.0-rc.1.

## Implementation Notes

- Full route: implemented by a subagent from this plan; the coordinator's session then verified the tree (the subagent's session was cut off by a wall-clock limit after writing all files; build and tests were re-run here).
- New `src/OneNoteMcp.Xml/CompactHierarchy.cs` (allow-list cut by text span, mirroring `CompactPage`); `GetHierarchyUseCase` cuts last; `GetHierarchyTool` gains `compact`. Test call sites that passed the cancellation token positionally now name it.
- Size bound changed from the plan's "<= 50%" to 65%: measured 2026-12-09 (`CompactHierarchyTests` Size tests) root-pages.xml fixture 6,091 -> 3,728 chars (61.2%); generated 3 notebooks x 15 sections x 30 pages 316,514 -> 202,103 chars (63.9%). IDs and names alone would still be 51.6% of the fixture: a page's ID (about 90 chars) dominates, so the 50% guess in the plan was unreachable without dropping IDs.
- Version 1.0.0 -> 1.1.0-rc.1 (AD-14 addition after tag v1.0.0); contract snapshot 1.1; guide-plugin regenerated with `scripts/pack-guide.ps1 -Plugin`.

## Plan Change Log

## Review Triage Log

### 2026-12-09 — Review pass
- verdicts: 2 findings — high 0, medium 1, low 1, false 0, maybe-false 0
- findings:
  - `[low]` `[reject]` Size bound relaxed 50% -> 65% without a plan record — real (test comment only), but the fix is editing this build's plan; recorded in Implementation Notes with the measurements.
  - `[medium]` `[defer]` Kept-attribute list is an unconfirmed assumption now fixed in contract text — a decision for Phill, not a code defect; added to `deferred`.

## Design Notes

Allow-list rather than cut-list: the point is "only what a listing needs", and an allow-list keeps future OneNote attributes out too. Restricting to the four node elements leaves `one:Meta` (name/content pairs) intact, since cutting `content` there would change meaning rather than trim noise.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass (integration tests are compiled by the build only, never run)

## Auto Run Result

- **Summary:** `get_hierarchy` takes an optional `compact` (default false). With it, each notebook, section group, section and page keeps only ID, name, nickname and the flags pageLevel, isInRecycleBin, isRecycleBin, isDeletedPages, locked, encrypted, readOnly; paths, dates and colours are cut by text span after the AD-21 and locked checks.
- **Files:** CompactHierarchy.cs (new cut), GetHierarchyUseCase.cs and GetHierarchyTool.cs (wiring, description), CompactHierarchyTests.cs (new), GetHierarchyToolTests.cs / HierarchyReadToolTests.cs (tool-level, withheld and locked), test kits and call sites (named token), tool-contract.json and McpSdkBindingTests.cs (snapshot), Directory.Build.props and guide-plugin (1.1.0-rc.1), README, plugin guide tools.md, spine AD-4 and AD-14.
- **Review:** quick lens; 0 patches, 1 deferred (kept-attribute list for Phill), 1 rejected (plan-record finding; recorded above).
- **Follow-up review recommended:** false (no patches).
- **Verification:** `dotnet build OneNoteMcp.slnx -warnaserror` 0 warnings 0 errors; `dotnet test tests/OneNoteMcp.Tests` 6936 passed, 0 failed, 4 skipped (pre-existing skips in ProtectedByPathToolTests). Integration tests compiled only.
- **Residual risks:** no live check; the kept list awaits Phill; savings on a pages-level listing are about a third, since page IDs dominate.
