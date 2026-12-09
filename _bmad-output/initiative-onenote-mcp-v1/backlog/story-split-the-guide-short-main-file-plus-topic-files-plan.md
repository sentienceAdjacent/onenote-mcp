---
title: 'Split the guide into a short main file plus topic files; read pages as Markdown first'
type: 'refactor'
ticket: '319'
created: '2026-12-09'
status: 'built'
baseline_revision: '469f0c6d2f31759a517298c9fc6d652507343bb3'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The guide's SKILL.md is 105,396 characters (measured 2026-12-09 at the baseline revision; the issue's 96,902 was 0.14.0-rc.2), and every client loads all of it whenever the guide is used, though most tasks need a small part (GitHub #319).

**Approach:** Cut SKILL.md to at most 15,000 characters: which tool to use for what, the safety rules, the short write rules, and a "read this file when…" table. Move the rest, word for word where it can be, into topic files under `references/` that are read only when the task needs them. Reading guidance asks for `format: "markdown"` first and XML only when a write needs it (the tool default stays `xml`).

## Boundaries & Constraints

**Always:** no guidance is lost: every moved paragraph lands in a topic file, and cross-references ("see Large results") name the file. Every contract tool stays named with the plugin prefix in SKILL.md or a reference (existing tests). The safety rules (write only when asked, grants are the user's alone, never edit settings.json or run the grant command, journal folder alone, outcomeUnknown re-read, ask before a permanent delete, user-visible tools only when asked, never work around a missing tool) stay in SKILL.md. Search guidance for `find_pages` (its tool row, the title recipe, the search caveats) stays in SKILL.md unchanged, so #321 (title-only search, built in parallel) merges easily. `guide-plugin/` regenerated with `scripts/pack-guide.ps1 -Plugin`.

**Never:** change tools, schemas, the tool default format, or server instructions; change the frontmatter description; rewrite the four existing references beyond their pointers into SKILL.md.

</frozen-after-approval>

## Code Map

- `plugin/skills/guide/SKILL.md` -- 105,396 chars; sections: intro (3.1k), When to use, Writing (8.8k), Tool map (27k, with envelope and "Choosing the cheapest call"), Large results (3k), Password-protected sections (5.2k), Reading the XML (6.4k), Recipes (7.5k), Search caveats (2.5k), Errors and warnings (35k), User-visible actions and limits (3k).
- `plugin/skills/guide/references/{page-writes,hierarchy-writes,exports-and-packages,app-state}.md` -- point at SKILL.md sections by name (`SKILL.md`, Large results / Errors and warnings / reading recipes / Missing images / Password-protected sections / User-visible actions and limits); retarget to the new files.
- `src/OneNoteMcp.Server/OneNoteMcp.Server.csproj` -- embeds `plugin/skills/guide/**/*.md`, so new files are served with no code change (`GuideSkill.Files()`).
- `tests/OneNoteMcp.Tests/GuideSkillServingTests.cs` -- `GuideFiles` lists every served file; add the new ones.
- `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- guide tests (`GuideSkillTexts()` already covers references); add the size cap and the table-links check here.
- `scripts/pack-guide.ps1 -Plugin` -- regenerates `guide-plugin/skills/onenote-com-mcp-guide`; revert `guide-plugin/.claude-plugin/plugin.json` if only line endings change. `GuidePluginTests`/`GuideZipTests` compare it with the source.

## Tasks & Acceptance

**Execution:**
- [x] `plugin/skills/guide/references/` -- new topic files, text moved from SKILL.md: `tools.md` (full tool map, envelope, cheapest call), `large-results.md`, `protected-sections.md`, `reading-xml.md`, `reading-recipes.md` (non-search recipes), `links.md` (Get a link), `errors.md` (errors and warnings), and the full user-visible rules folded into the top of `app-state.md`.
- [x] `plugin/skills/guide/SKILL.md` -- rewrite to ≤15,000 chars: intro, the read-this-file table (every `references/*.md`), safety rules, short write rules, a short tool list (the `find_pages`/`find_meta` rows, title recipe and search caveats kept as they are), Markdown-first reading, envelope and error basics.
- [x] Existing references -- retarget pointers to the new files; "Read a page as text" and the cheapest-call bullet lead with Markdown.
- [x] `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- SKILL.md ≤15,000 chars; every references file is linked from SKILL.md's table. `GuideSkillServingTests` -- new file list.
- [x] `guide-plugin/` -- regenerate.

**Acceptance Criteria:**
- Given the guide, when SKILL.md is measured, then it is at most 15,000 characters, and a test checks it.
- Given every `references/*.md`, then SKILL.md's table links it, and a test checks it.
- Given the served skill, the zip and guide-plugin, then they hold the same files as `plugin/skills/guide` (existing tests pass).
- Given a request to read a page for the user, then the guide says `format: "markdown"` first and XML (`compact: true`) only before a write.

## Implementation Notes

- Sizes (2026-12-09, LF): SKILL.md 105,396 → 14,731 characters (cap 15,000, `GuideSkill_StaysWithinFifteenThousandCharacters`). Eleven references now (seven new: tools, large-results, protected-sections, reading-xml, reading-recipes, links, errors); the "Read this file when…" table links all of them (`GuideSkill_ReadThisFileTable_LinksEveryReferenceFile`).
- Text moved word for word by script; a line-by-line check of the old SKILL.md against the new files left only the retargeted pointers and the rewritten lines: "Read a page as text" and the cheapest-call bullet (Markdown first), and the old list of four references (now the table).
- SKILL.md keeps a short "Which tool" list (bare names, by task) so tool choice doesn't need tools.md; the full map is in tools.md. The old intro's tool count, "When to use", the two "In short" write paragraphs and "Removing a permission" (revoke flow) moved to tools.md; SKILL.md keeps a one-line pointer for each. The dialog's extra folder question and the form's folder choices stay in hierarchy-writes.md (recipe 1), which already said them.
- "User-visible actions and limits" sits at the top of app-state.md; SKILL.md keeps one safety line for it.
- Search: the `find_pages`/`find_meta` rows, the title and full-text recipes and the search caveats stay in SKILL.md, word for word except "resolve its ID as above", which now names reading-recipes.md (the recipe it meant moved). tools.md names SKILL.md for those two tools instead of repeating the rows, so #321's row edit has one home. #321 adds about 182 characters there (measured by the reviewer from its branch): about 14,913 after merge, under the cap.
- `GuideZipTests` had the file count (5) hard-coded; now 12. guide-plugin regenerated with `scripts/pack-guide.ps1 -Plugin`; plugin.json reverted (line endings only).
- Rebased on origin/main after #321 (PR #329) merged: its two lines (the `find_pages` row's `titleOnly`, and step 2 of "Find a page by title") applied in SKILL.md's Search section; SKILL.md is 14,913 characters. Tests after the rebase: 6,902 passed, 4 skipped.
- Not done here: the issue's live re-run (desktop app and Claude Code) needs a person and OneNote.

## Plan Change Log

## Review Triage Log

### Pass 1 (quick lens) — high 0, medium 2, low 1, false 0, maybe-false 0, rejected 1

| Finding | Verdict | Route | Evidence |
|---|---|---|---|
| 118 characters of headroom; #321's lines (+~182) would fail the 15,000 cap after merge | medium | patch | Real (reviewer diffed #321's branch). Condensed the journal and grant-failure lines and the intro: 14,731 now. |
| find_pages/find_meta rows in both tools.md and SKILL.md; #321 edits one copy | medium | patch | Real: duplicate source of truth. tools.md now points at SKILL.md's Search section. |
| tools.md's table row doesn't name Writing in short / Removing a permission | low | patch | Real; row text now names them. |
| Title recipe step 1 changed ("as above" → reading-recipes.md); note it in the plan | low | reject | Fix is an edit to this build's plan (recorded in Implementation Notes anyway). |

## Design Notes

Moving text word for word keeps every measured fact and its wording; only the new SKILL.md and the pointers are newly written. The live re-run the issue's Verify names (desktop app and Claude Code, no wrong tool choices, no skipped write rules) needs a person and OneNote, so this CI-only build leaves it to a later sitting.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
- `pwsh -File scripts/pack-guide.ps1 -Plugin` then `git status guide-plugin` -- expected: skills match the source
