---
title: 'find_pages returns a short excerpt around the match for each hit (#323)'
type: 'feature'
ticket: '323'
created: '2026-12-09'
status: 'built'
baseline_revision: 'd638670e1b9237ee7772d7ddac4f0cae57f5ee43'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: false
context:
  - '{project-root}/CLAUDE.md'
warnings: ['oversized']
deferred: []
---

<intent-contract>

## Intent

**Problem:** GitHub issue #323: a `find_pages` hit carries only the page's ID and title, so answering a question from search results needs one `get_page_content` read per hit. Verify line of the issue: "unit tests on captured page text (excerpt length cap, match centred, protected sections excluded)."

**Approach:** `find_pages` (full-text, not `titleOnly`) adds an optional `meta.snippets`: `[{pageId, text}]`, one entry per kept page whose text the server already had for the match (read or page-text-cache hit), the text being at most 200 characters of that page's text centred on the first match. The XML stays OneNote's bytes (AD-4). A list too long for the text block moves to a stored result as `meta.snippetsCount` + `meta.snippetsResultId`, as `meta.filtered` does (AD-20, no loss). It is a contract addition: version 1.1.0-rc.1, contract 1.1 (AD-14).

## Boundaries & Constraints

**Always:**
- Snippet text comes from `PageText.Of`'s text (the same text the match used), never from XML; whitespace runs (including the one-per-`one:T` newlines) collapse to one space.
- Centre: the window is centred on the earliest occurrence (ordinal, ignoring case) of any query term in the collapsed text. Total length, including a leading and/or trailing `…` (U+2026) when the excerpt is cut there, is at most 200 characters; never split a surrogate pair.
- No snippet for: pages in a password-protected section, granted or withheld (`broad.IsProtected`); pages kept on their title alone (no read happens for them, Phill 2026-11-05); `titleOnly: true` (no `meta.snippets` at all); a page whose text holds none of the terms; an empty query.
- `meta.snippets` entries are in document order and only for pages kept in the XML (never removed, withheld or filtered ones). A full search always sets `meta.snippets` (empty list when none); `titleOnly` and `find_meta` leave it null (omitted).
- Snippet text is page content: it never goes in logs (AD-13), warnings or error messages. The stored list is under the result's grants like the other moved lists.
- Large results: list moves follow the existing order `filtered`, then `withheld`, then `snippets` (new, last), in both the #316 inline path and the stored-body path, and every `read_result` index response carries `snippetsCount`/`snippetsResultId` like the other moved lists.

**Never:**
- No extra page reads to make a snippet; no change to which pages match or to `meta.filtered`.
- No change to `find_meta`, the cache's keys, eviction or fill.
- No snippet from a protected page even if its text happens to be in hand.
- No real notebook, person or employer names in tests or docs: neutral names like "notebook A", "Trip plans".

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Short text | page text "Trip plans\nPack the tent" , query "tent" | snippet "Trip plans Pack the tent" (no ellipsis) | none |
| Long text, match in middle | 1,000-char text, term at char 500 | length ≤ 200, starts and ends with "…", term is within ±a few chars of the centre | none |
| Match near start / end | term in first 10 / last 10 chars of long text | window clamps: no leading "…" / no trailing "…", length ≤ 200 | none |
| Several terms | query "tent stove", stove appears before tent | centred on stove (earliest) | none |
| Case | text "TENT", query "tent" | matched, original case kept in snippet | none |
| Surrogate at cut | emoji straddling a cut point | no lone surrogate in the snippet | none |
| Term only in title | page read because one term only in text, other term only in name | centred on the text term | none |
| No term in text | all terms in name only (kept without read) | no entry for that page | none |
| Protected, granted | page in a protected section with a read grant, read and matched | kept in XML, no snippet entry | none |
| Protected, withheld | page in a protected section without grant | no entry (page withheld as today) | none |
| Cache hit | page matched from cached text | snippet from cached text, same as a read | none |
| titleOnly | `titleOnly: true` | `meta.snippets` absent | none |
| Removed pages | noMatch / recycleBin / notFound pages | no snippet entries | none |
| Large result | many hits, snippets push the text block past `results.inlineMaxChars` | `meta.snippets` moved to a stored JSON array; `snippetsCount` + `snippetsResultId` set; `read_result` on it returns the same `[{pageId,text}]` | none |

</intent-contract>

## Code Map

- `src/OneNoteMcp.Xml/PageText.cs` -- add `public static string? Snippet(string text, IReadOnlyList<string> terms, int maxChars)` (null when no term occurs). Reuse its surrogate guard idea from `Label`.
- `src/OneNoteMcp.Core/UseCases/FindPagesUseCase.cs` -- the per-page loop already has `pageText` after read/cache; collect `(page.Index, page.Id, snippet)` when the page is not protected and is kept. Pages kept by the name check `continue` before any text: they get none. Pass to `SearchResults.Result` or set on the result with `with`.
- `src/OneNoteMcp.Core/UseCases/SearchResults.cs` -- builds `ToolMeta`; shared with `FindMetaUseCase` (must keep `Snippets` null there).
- `src/OneNoteMcp.Core/Results/ToolMeta.cs` -- add `IReadOnlyList<PageSnippet>? Snippets`, `int? SnippetsCount`, `string? SnippetsResultId` at the END of the record's parameters; document them in the summary. New record `PageSnippet(string PageId, string Text)` beside `FilteredPage` (`src/OneNoteMcp.Core/Results/FilteredPage.cs`), camelCase on the wire.
- `src/OneNoteMcp.Core/LargeResults/ResultDelivery.cs` -- `InlineAfterMovingLists` and `Deliver`'s stored path move `Filtered` then `Withheld`; add `Snippets` third, same pattern (`StoreList`).
- `src/OneNoteMcp.Core/LargeResults/ResultResponses.cs` -- `WithMovedList` (~line 215): carry `SnippetsCount`/`SnippetsResultId`. Check `OriginalIndex` keeps them too.
- `src/OneNoteMcp.Server/Tools/FindPagesTool.cs` -- description: one sentence naming `meta.snippets` (and that protected and title-only matches have none).
- `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- regenerate from the failure message of `ToolContractTests.Tools_MatchTheContractSnapshot`; `contractVersion` "1.1".
- `Directory.Build.props` -- `<Version>` 1.0.0 -> 1.1.0-rc.1 (AD-14: addition after published v1.0.0).
- Tests to extend (read first for fixtures/fakes): `tests/OneNoteMcp.Tests/SearchToolTests.cs`, `FindPagesCacheTests.cs`, `ProtectedSectionKit.cs`, `FindResultCapTests.cs` (list moves), and the PageText unit tests (find with `rg -l "PageText\." tests`).
- Docs: `plugin/skills/guide/SKILL.md` Search table + "Full-text search" step 3 + caveats (snippets, and the stored-list form); the same edits in `guide-plugin/skills/onenote-com-mcp-guide/SKILL.md` if it mirrors it (check for a sync test such as `PluginPackagingTests`); `README.md` only if it lists find_pages' outputs. Spine `_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md`: AD-12 one bullet "Snippets (#323)" stating the rules above; AD-14 one bullet recording the addition and 1.1.0-rc.1; AD-20's Contract line one sentence for `snippetsCount`/`snippetsResultId`.
- Don't touch: `PageTextCache`, `PageTextCacheFill`, `FindMetaUseCase` behaviour, COM project.

## Tasks & Acceptance

**Execution:**
- [ ] `tests/...PageText tests` -- write failing tests for `PageText.Snippet` covering the matrix rows on captured-style text -- TDD.
- [ ] `src/OneNoteMcp.Xml/PageText.cs` -- implement `Snippet`.
- [ ] `src/OneNoteMcp.Core/Results/*` -- `PageSnippet`, three `ToolMeta` fields, docs.
- [ ] `tests/OneNoteMcp.Tests/SearchToolTests.cs` / `FindPagesCacheTests.cs` -- failing use-case tests: snippets present for read pages and cache hits, absent for title-matched, protected (granted and withheld), removed pages, titleOnly; document order.
- [ ] `src/OneNoteMcp.Core/UseCases/FindPagesUseCase.cs`, `SearchResults.cs` -- collect and emit.
- [ ] `tests/OneNoteMcp.Tests/FindResultCapTests.cs` -- failing tests: snippets list moves (inline #316 path and stored-body path), read_result index responses carry the moved IDs, stored list JSON is `[{pageId,text}]`.
- [ ] `src/OneNoteMcp.Core/LargeResults/ResultDelivery.cs`, `ResultResponses.cs` -- implement the move.
- [ ] `src/OneNoteMcp.Server/Tools/FindPagesTool.cs`, `Directory.Build.props`, `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- description, version, snapshot.
- [ ] Docs listed in the Code Map.

**Acceptance Criteria:**
- Given a full-text `find_pages` call through the tool (`FindPagesTool`/envelope), when a page matches on its text, then the envelope's `meta.snippets` holds `{pageId, text}` for it with the match inside a ≤200-character excerpt.
- Given any search, when the result is logged, then no snippet text appears in the log (existing AD-13 log tests still pass; add an assertion if a log test covers find_pages).
- Given the contract snapshot, when the build runs, then `ToolContractTests` passes with contractVersion 1.1 and Version 1.1.0-rc.1.

## Implementation Notes

- The implementing subagent was cut off by a session time limit before reporting; the parent session verified its diff, then fixed two failing tests itself: the guide's SKILL.md went over its 15,000-character cap (the stored-list bullets for filtered, withheld and snippets moved to a new "Moved lists" part of references/large-results.md, and SKILL.md's search text was tightened), and find_pages' description had lost the "returns only the matching pages and the notebooks, section groups and sections they're in" wording a test pins (rewritten within the 600-character cap). guide-plugin regenerated with scripts/pack-guide.ps1 -Plugin; its plugin.json version follows Directory.Build.props.
- The contract snapshot changed for the meta schema only (descriptions aren't in it); contractVersion 1.1.

## Plan Change Log

## Review Triage Log

### 2026-12-09 — Review pass
- verdicts: 4 findings — high 0, medium 1, low 3, false 0, maybe-false 0
- findings:
  - `[medium]` `[patch]` Snippet can centre on the title line: PageText.Of includes the one:Title text, so for "Trip plans" + query "trip tent" the earliest term was "trip" in the title and "tent" could fall outside the excerpt — fixed: FindPagesUseCase passes only the terms the page's name lacks (TermsNotIn); test FindPages_Snippets_CentreOnTheTermTheNameLacks_NotOnTheTitleLine; spine and guide wording updated.
  - `[low]` `[patch]` Description dropped "readNotGranted", "(a syncing notebook…)" and "fast" — restored readNotGranted and "fast" within the 600-character cap; the syncing aside stays out for length (SKILL.md's caveats keep it).
  - `[low]` `[patch]` Description didn't say title matches get no snippet — now "none for title matches or protected sections".
  - `[low]` `[patch]` No test for recycle-bin/notFound pages having no snippet — added FindPages_Snippets_NoneForRecycleBinOrVanishedPages.

## Auto Run Result

- **Summary:** full-text find_pages returns meta.snippets, [{pageId, text}], up to 200 characters around the match for each kept page read (or cached) for the match; none for title matches, protected sections (granted or not), titleOnly or find_meta. Long lists move to a stored result (snippetsCount, snippetsResultId) after filtered and withheld. Version 1.1.0-rc.1, contract 1.1.
- **Files:** PageText.Snippet (Xml); ToolMeta + PageSnippet; FindPagesUseCase/SearchResults (collect); ResultDelivery/ResultResponses (list move); FindPagesTool description; contract snapshot; Directory.Build.props; guide SKILL.md + references/large-results.md (+ regenerated guide-plugin); README; spine AD-12/AD-14/AD-20/AD-9 text block; tests (PageTextSnippetTests new; SearchToolTests, FindPagesCacheTests, FindResultCapTests, ProtectedSectionToolTests, ToolRunnerLoggingTests).
- **Review:** 4 findings, 4 patched (1 medium, 3 low), 0 deferred, 0 rejected. followup_review_recommended: false (one medium patched).
- **Verification:** dotnet build -warnaserror clean; dotnet test tests/OneNoteMcp.Tests 6939 passed, 0 failed, 4 skipped (pre-existing skips). No live OneNote run.
- **Residual risks / for a person:** assumptions (a)-(e) in Design Notes; snippet usefulness on real pages is unmeasured (live check); 1.1.0-rc.1 may collide with other post-1.0 lanes bumping the version.

## Design Notes

Assumptions made without a person (flag them in the final report): (a) snippets in `meta`, not the XML, because AD-4 keeps the XML OneNote's bytes; (b) always on, no opt-in argument; (c) title-only matches and protected pages (even granted) get none, per the issue's "protected sections excluded" and the no-read rule for title matches; (d) cap 200 characters; (e) version 1.1.0-rc.1.

Golden example: text "Day 1\nDrive to the lake\nDay 2\nHike to the ridge and pitch the tent", query "TENT", cap 30 -> "…the ridge and pitch the tent" style: centred as far as the end allows, no trailing "…" since the window reaches the end.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` (from the worktree root) -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass, new tests included
- Never run integration tests, OneNoteMcp.exe or OneNote; never set ONENOTE_MCP_INTEGRATION; never touch %APPDATA%\OneNoteMcp, %LOCALAPPDATA%\OneNoteMcp or %USERPROFILE%\.onenote-mcp. No git push, no gh writes, no commits (the parent session commits).
