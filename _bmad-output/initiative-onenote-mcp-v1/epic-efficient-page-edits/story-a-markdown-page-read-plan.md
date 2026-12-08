---
title: 'A Markdown page read (#296)'
type: 'feature'
ticket: '5'
created: '2026-12-08'
status: 'built'
route: 'full'
route_source: 'auto'
baseline_revision: '32733072bfa61e25fa0fbceb5b17d426c6a4aac1'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** A page read costs far more than its text, even compact (99k characters for a 40-row page in #295's live check). An agent that only wants to read a page, or find the IDs for `update_page_elements` inserts and removes, pays for every attribute and tag.

**Approach:** `get_page_content` gets `format: "markdown"` (default `"xml"`) and `includeHashes` (default false), exactly as spine AD-4 "A Markdown read", AD-9 (`markdown` field) and AD-20 (Markdown bodies) set out. The server renders the piBasic read as Markdown, one line per element, each ending with one marker naming that element's `objectID`; `meta.basis` carries `elementHashes` only when asked. An oversized result is stored with one index node per line, so parts and runs fall on line boundaries.

## Boundaries & Constraints

**Always:** the AD-21 check runs before any read, as today (a protected page without a grant is `ReadNotGranted`, no body); the Markdown is rendered from step's piBasic read and the basis is that read's (AD-17); page text is escaped so no text forms a marker; the stored body is the Markdown text and every part is an exact substring of it; `format: "xml"` (or none) behaves byte-for-byte as today; messages carry IDs and counts only (AD-9).

**Never:** no write takes Markdown; no change to `update_page_elements`, `update_page_content` or the journal; no guide, README or site text beyond what the packaging tests require (D6 rule from #295; story 6 writes the real docs); no `<Version>` bump (already 0.14.0-rc.1); no live OneNote.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|---|---|---|---|
| Markdown read | `format: "markdown"` | `markdown` body, no `xml`; `meta.basis` {lastModifiedTime, pageHash} | — |
| Hashes asked | `includeHashes: true` | `meta.basis.elementHashes` = the full piBasic basis's | — |
| Marker-like text | a one:T whose text is `<!--id:{X}-->` | shown as `&lt;!--id:{X}-->`; the line ends with its real marker only | — |
| Oversized | body over `inlineMaxChars` | index of line nodes `/0`, `/1`, … (runs are line ranges); a part's basis has the hashes of the lines it holds when asked, none otherwise | — |
| Wrong mix | `format: "markdown"` with `includeBinary` or `compact` | — | InvalidArgument before any read |
| Protected, no grant | page in a protected section | — | ReadNotGranted, as today |
| Unknown format | `format: "html"` | — | InvalidArgument (schema enum check) |

## Decisions (made alone; the spine leaves the form to this plan)

- **M1 marker:** ` <!--id:OBJECTID-->` at the end of the line (one space before it; alone on a line with no content). Every `<` of page text is written `&lt;`, so a literal `<!--` in the body is always a marker.
- **M2 lines:** one line per element: the title's OEs (`# ` text), each Outline (a marker-only line that starts it), each OE, each table row, a table's delimiter row (naming the `one:Table`, the target for row `append`s), each page-level object (placeholder). Cells have no marker of their own (one marker per line); a cell's OEs are joined with `<br>` inside the row line.
- **M3 hashes in parts:** a line's hashes are those of the elements its marker names plus, for a row line, every hashed element inside the row. An element's hash goes with the part holding its marker line (the caller never sees what the hash covers in Markdown anyway; a stale target still fails as StaleWrite).
- **M4 mixes:** `includeBinary` or `compact` with Markdown is InvalidArgument; `includeHashes` with XML has no effect (XML always carries hashes).

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/UseCases/GetPageContentUseCase.cs` -- add the Markdown path: the access check, then a piBasic read (no `issued.Remember`: the body holds no `pathCache`), basis via `PageBasisResult.From` with `ElementHashes` dropped unless asked; `fileCopyMayRemain` as today.
- `src/OneNoteMcp.Server/Tools/GetPageContentTool.cs` -- `format` (enum argument; pattern `ToolArguments.cs` `StrictStringEnumConverter`) and `includeHashes`; description text.
- `src/OneNoteMcp.Core/Results/ToolSuccess.cs` -- `Markdown` init property; `Body => Xml ?? Markdown ?? Meta.Binary`; `ResultKind.Markdown`; `ResultSource` gains an optional prebuilt `SpanTree`.
- `src/OneNoteMcp.Server/ToolEnvelope.cs`, `ToolRunner.cs` (l.212 `Body`, `Header`) -- the `markdown` field, carried after the header line like `xml` (AD-9).
- `src/OneNoteMcp.Xml/ElementSpans.cs` -- `SpanNode.HashIds` (list; XML nodes get `[HashId]`); a builder for a line tree (root `/`, one child per line, refs `/n`, `Element` null, label = the line's text without indent or marker, 80 chars).
- `src/OneNoteMcp.Core/LargeResults/ResultDelivery.cs` (`Spans`, `SubtreeHashChars`), `ResultResponses.cs` (`Part` puts a Markdown body in `markdown`; `PartBasis` and `ExpandBasis` read `HashIds`; `PartBasis` gives null `elementHashes` when the stored basis has none).
- `src/OneNoteMcp.Xml/PageBasis.cs` -- `IsHashed` for each line's hash IDs. `PageWriteScan`/`HtmlStopgap` -- read only, not reused (their tokenizer is private and refusal-oriented).
- Tests: `PageContentToolTests.cs`, `CompactReadTests.cs`, `LargeResultTestKit.cs` (`Envelope`, `BigXml.Page`), `ProtectedSectionToolTests.cs`/`ProtectedSectionKit.cs`, `Contract/tool-contract.json` (paste the printed JSON), `Fixtures/synthetic/`.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/MarkdownPage.cs` (new) -- `MarkdownPage.Render(pageXml)` → text plus line tree. Title, Outlines, OEs (two spaces per nesting level; `- ` for a bullet, the `one:Number` `text` or `1.` for a number; `#`×(n+1), at most 6, for an OE whose QuickStyleDef is `hN`), tables (first row, delimiter, other rows; nested table in a cell is `[table]`), page-level objects. one:T: tags dropped, `<a href>` → `[text](url)`, `<br>` kept, `<!--[if mathML]>…-->` → `[equation]`, other comments dropped, entities decoded then escaped (`\\` ` * _ [ ] `, `<` → `&lt;`, an entity-like `&` → `&amp;`, `|` in cells, a leading `# > - + = ~` or `1.`). Placeholders: `[image]`, `[file]`, `[recording]`, `[ink]`, `[table]`, `[html]` (HTMLBlock), `[object]` (FutureObject) -- AD-4.
- [x] `ElementSpans.cs`, `ToolSuccess.cs`, `ToolEnvelope.cs`, `ToolRunner.cs`, `ResultDelivery.cs`, `ResultResponses.cs` -- the `markdown` body end to end, stored and parted by line -- AD-9, AD-20.
- [x] `GetPageContentUseCase.cs`, `GetPageContentTool.cs` -- the arguments, the mix refusals (before the access check), the description (what the markers are for; a `replace` needs the OE's XML; the title can't be a target; cells need an XML read) -- AD-4, AD-14.
- [x] `tests/OneNoteMcp.Tests/Fixtures/synthetic/markdown-page-Basic.xml` (new) and `MarkdownPageTests.cs` (new) -- headings, nested bullet and numbered lists, a table, a link, an image, an equation, a marker-like line, a page-level object; every OE's text in order, one marker per line naming its objectID, escaping -- Verify.
- [x] `tests/OneNoteMcp.Tests/MarkdownReadToolTests.cs` (new) -- the matrix through the tool: body field, basis with/without hashes, mixes refused, protected page without a grant refused with no body, oversized: index of line nodes, a run's and a line's part basis equal the full basis for their lines when asked and carry none when not, parts concatenate to the body; xml read unchanged -- Verify.
- [x] `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- snapshot; packaging-test entries only if they fail.

**Acceptance Criteria:**
- Given the existing unit suite, when the change lands, then every existing test passes unchanged except the contract snapshot.
- Given the full suite, then `dotnet build -warnaserror` is clean and every test passes.

## Implementation Notes

- Built 2026-12-08. New: `src/OneNoteMcp.Xml/MarkdownPage.cs` (renderer and line tree), `src/OneNoteMcp.Core/UseCases/PageFormat.cs`, `ElementSpans.Lines` and `LineSpan`, `SpanNode.HashIds` (XML nodes get `[HashId]`; `HashId` kept for `ElementEdits`), `PageFormatArgument` in `ToolArguments.cs`; tests `MarkdownPageTests.cs`, `MarkdownReadToolTests.cs`, fixture `synthetic/markdown-page-Basic.xml` (manifest entry added).
- The first implementer subagent stopped partway (the session's 10-minute script limit); the build session reviewed its uncommitted work and finished the plan directly.
- `PartBasis` now leaves `elementHashes` out when the stored basis has none (only a Markdown read without `includeHashes`); an XML result always has them, so XML parts are unchanged.
- Contract snapshot: `markdown` in the shared envelope, `format` (enum xml, markdown, default xml) and `includeHashes` on `get_page_content`; `McpSdkBindingTests` property count 104 → 106 and the argument lists in two messages; new test `PageContentFormat_OutsideItsEnum_IsInvalidArgument_BeforeAnyRead`.
- Packaging tests passed without README or guide edits (no new tool), so none were made (D6).
- Spine AD-4 (the marker form) and AD-20 (line refs, line hashes) amended; memlog entry for M1-M4.
- Build `-warnaserror` 0/0; unit suite 6747 passed, 4 skipped (pre-existing), 0 failed, 2026-12-08. No live OneNote.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, 2026-12-08): high 0, medium 2, low 3, false 0, maybe-false 0; 1 rejected. Patches applied by the build session; build -warnaserror clean, 6749 passed, 4 skipped, 0 failed.
- low / rejected -- `McpSdkBindingTests` edits (two argument-list messages, property count 104 → 106) against the AC "every existing test passes unchanged except the contract snapshot". The edits are real, but these tests restate the contract (each tool's declared arguments), and the only fix is to reword this plan's AC; rejected by the rule on plan-edit fixes. The stale "101 properties" in that comment predates this change.
- medium / patch -- `get_page_content`'s description told callers to use every marker with insertBefore, insertAfter, append and remove, but `update_page_elements` takes OEs and rows for inserts and removes, and Outlines, OEs, cells and tables for append; a page-level object can't be a target. The description now names which marker serves which edit, and that the title's and page-level objects' markers only name them.
- medium / patch -- `read_result`'s description said a part comes in `xml` and its basis always has hashes; a Markdown part comes in `markdown`, by line, with hashes only when asked. The description now has a Markdown sentence and the success shape names `markdown`; `ToolMetaKeys.LargeResultNote` names the Markdown body too.
- low / patch -- the description sent callers to "read_result expand" for an OE's XML; on a Markdown result expand gives a line index. Now: an XML read, or read_result on an oversized XML read.
- low / patch -- a `|` in a link address inside a cell split the row; `EscapeUrl` now writes `%7C` (test `APipeInALinkAddress_InACell_IsPercentEncoded`).
- low / patch -- `TagName` allowed whitespace after `<`, so `a < b > c` in raw HTML lost ` b `; it now needs a letter or `/` right after `<`, as HTML does (test `ALessThanFollowedBySpace_IsText_NotATag`).

## Design Notes

Golden example (the synthetic update page; IDs shortened):

```
# Synthetic update <!--id:{10}-->
<!--id:{20}-->
Outline A, first <!--id:{21}-->
  Outline A, nested <!--id:{22}-->
[table] <!--id:{23}-->
  | Cell one | Cell two | <!--id:{25}-->
  | --- | --- | <!--id:{24}-->
[image] <!--id:{30}-->
<!--id:{40}-->
Outline B, first <!--id:{41}-->
```

Every line ends with `\n`; a line node's span includes it, so the line nodes cover the body with no gaps and a run is an exact line range. Readers are agents, not renderers: the delimiter row carries the table's marker and rows end with theirs, so a strict GFM renderer may not draw the table.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
