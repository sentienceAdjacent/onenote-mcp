---
title: 'Live-run fixes: find_pages returns only matches; pasted text, copy pages and link wording'
type: 'bugfix'
ticket: '310'
created: '2026-12-08'
status: 'draft'
baseline_revision: '977a5784cee056c6db69df83a41a6051f979503d'
route: 'full'
route_source: 'auto'
review: ''
review_source: ''
lenses_ran: []
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The 2026-12-08 live run of the examples page (#244, desktop app, 0.14.0-rc.1) found four places where the server led Claude wrong (GitHub #310): `find_pages` from the root returned one hit inside ~120k characters of empty sections (313 of them) and Claude missed it; pasted text with no instruction was written to the last page viewed; "copy the pages from X into Y" was re-typed with `create_page` because `merge_sections` says "only when the user asks to merge"; "a link to my page" got the web link.

**Approach:** (1) After the page removals, search also cuts every notebook, section group and section (and `one:OpenSections`) below the root that holds no kept page, by text span, so the XML holds only the hits and their chains of parents. (2–4) Wording only: the server instructions, the guide and the tool descriptions say pasted text is not a request to write, `merge_sections` covers copying every page of one section into another, and "a link" means `get_hyperlink_to_object` unless the user asks for a web link or one to share.

## Boundaries & Constraints

**Always:** the cut stays AD-4's kind: by text span, never re-serialised, every byte outside a cut span is OneNote's; the root element always stays, even when nothing matched. A withheld (protected, ungranted) section holds no listed page, so its element is cut too; its ID stays in `meta.withheld` and its warning as now (AD-21). `get_hierarchy`'s AD-21 cut keeps its sections as now (`RemovePagesInSections` unchanged). The tool's output schema, `meta.possiblyIncomplete`, `meta.filtered`'s spill to a stored result (AD-20) and the server-instructions cap (2,000) stay. Made-up names only (Recipes, Home, Boiler service).

**Never:** a new meta field or error code; a version bump (the release is its own chore PR); edits to the desktop extension's or the plugins repo's files.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected |
|---|---|---|
| One hit, many sections | fromRoot, 3 notebooks, 40 sections, hit "Boiler service" in Home > Upkeep group > House section | XML: root > Home > Upkeep > House > that page only |
| No hit | any scope | the root element alone (its own start and end tags, children cut) |
| Hit in a nested group | page in group > group > section | the whole chain kept, sibling sections and groups cut |
| Start is a section | startNodeId = section, no hit | the `one:Section` root stays, empty |
| Withheld section | protected, no grant, in scope | element cut; ID in `meta.withheld`; one `readNotGranted` warning |
| Recycle bin | hit only in the recycle-bin group | page removed as `recycleBin`, the group and its sections cut |
| Empty section | section with no pages at all | cut |
| Nothing removed | every page matches | the input string itself comes back |

</frozen-after-approval>

## Open Questions

1. **What `meta.filtered` keeps.** (a) Unchanged: every removed page with its reason (`noMatch` included); in a large scope it spills to `filteredResultId` as today, so the inline result stays small. Output contract unchanged. (b) Only `recycleBin` and `notFound`; `noMatch` pages are no longer listed. Smaller meta, but a contract change (AD-4 "each one removed is listed", the description and guide change). Recommended: (a).
2. **`find_meta` too.** It shares `SearchResults.Result` and has the same empty-container noise. (a) Both search tools prune (one code path, one rule in AD-4/AD-12). (b) `find_pages` only, as the issue words it (a flag through `Result`). Recommended: (a).

## Code Map

- `src/OneNoteMcp.Xml/SearchResultFilter.cs` -- `Scan` :105 (span scanner with stacks), `Remove` :41 (span cut), `RemovePagesInSections` :68 (AD-21 cut for get_hierarchy; must keep sections, test `Remove_EveryPage_LeavesEverySectionAndGroup`). Add a search-only cut that also records container spans (`XmlPositions.StartTagStart`/`EndTagEnd`/`StartTagEnd`) and cuts the outermost spans among removed pages and non-root containers with no kept page.
- `src/OneNoteMcp.Core/UseCases/SearchResults.cs` -- `Result` :52 calls `SearchResultFilter.Remove`; switch it to the pruning cut. Shared by `FindPagesUseCase` and `FindMetaUseCase` (Q2).
- `src/OneNoteMcp.Server/Tools/FindPagesTool.cs` -- description :24: "returns only the matching pages and the notebooks, section groups and sections they're in; nothing else in it is changed". Same in `FindMetaTool.cs` if Q2 (a). Contract snapshot strips descriptions (`ToolContractTests` :229), so `tool-contract.json` doesn't change.
- `src/OneNoteMcp.Server/ServerInstructions.cs` -- add one bullet on pasted text (now 1,813 chars, cap 2,000); `tests/.../ServerInstructionsTests.cs` `TheText_CarriesTheMustKnowRules` gets a row.
- `src/OneNoteMcp.Server/Tools/MergeSectionsTool.cs` :29 -- "Call it when the user asks to merge sections or to copy every page of one section into another (never re-create pages with create_page for that: formatting, images and tables would be lost)."
- `src/OneNoteMcp.Server/Tools/GetHyperlinkToObjectTool.cs` :25, `GetWebHyperlinkToObjectTool.cs` :25 -- "the link to give when the user asks for a link" / "only when the user asks for a web link or a link to share".
- `plugin/skills/guide/SKILL.md` -- tool rows :53 (find_pages Returns), :55–56 (links), :82 (merge); links recipe :213–214; a pasted-text rule beside "User-visible actions and limits" :328; `references/hierarchy-writes.md` :125 (merge recipe). Then `pwsh -File scripts/pack-guide.ps1 -Plugin` regenerates `guide-plugin/` (`GuidePluginTests` compares).
- `README.md` :17 (find_pages row), :62 (merge row "Claude calls it only when you ask to merge").
- Spine `architecture-onenote-mcp.md` -- AD-4 :148 and AD-12 rule list :785: search also cuts containers holding no kept page (#310); they aren't listed.
- Tests: `tests/OneNoteMcp.Tests/SearchResultFilterTests.cs` (CutByRegex helper), `SearchToolTests.cs` :62, :169, :209 (expected XML now pruned), `ProtectedSectionToolTests.cs` :495–620 (withheld section elements), `FindResultCapTests.cs`.

## Tasks & Acceptance

**Execution:**
- [ ] `src/OneNoteMcp.Xml/SearchResultFilter.cs` -- add the pruning cut (containers: `Notebook`, `SectionGroup`, `Section`, `OpenSections` in the 2013 namespace, below the root) -- one scan, byte-exact
- [ ] `tests/OneNoteMcp.Tests/SearchResultFilterTests.cs` -- every matrix row at filter level, plus CRLF/comments kept byte for byte, plus the existing hierarchy cut still keeping sections
- [ ] `src/OneNoteMcp.Core/UseCases/SearchResults.cs` -- use it; update its and the use cases' doc comments
- [ ] `tests/OneNoteMcp.Tests/SearchToolTests.cs`, `ProtectedSectionToolTests.cs`, `FindResultCapTests.cs` -- update expected XML; add the issue's test: one hit across many sections returns only its chain
- [ ] Tool descriptions, server instructions, guide, README, spine -- the wording above; regenerate `guide-plugin/`
- [ ] `tests/OneNoteMcp.Tests` -- description tests: merge covers copying pages, the two link tools' rule, pasted text in the instructions

**Acceptance Criteria:**
- Given a fromRoot search with one hit among many sections, when `find_pages` returns, then its `xml` holds the root, the hit and its parents only, and `meta.withheld` is unchanged.
- Given the new wording, when the guide, the instructions and the descriptions are read, then each of items 2–4 is stated in each place that covers the tool.

## Design Notes

Pruning keeps AD-4's guarantee because the cut is still whole elements by span: a container holding no kept page is, by construction, made only of removed or withheld pages plus OneNote's own attributes and whitespace. The root stays so the result is always one well-formed element and still names the scope.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks:**
- Live (main session with Phill, after rc.2): fresh desktop chats for examples 2 (finds Boiler service), 4 (pasted text then summary: no write), 11 (uses merge_sections), 15 (link opens the OneNote app).

## Implementation Notes

## Plan Change Log

## Review Triage Log
