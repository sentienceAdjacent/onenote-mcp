---
title: 'Use it page, with every example run'
type: 'feature'
ticket: '7'
created: '2026-12-08'
status: 'ready-for-dev'
route: 'full'
route_source: 'auto'
review: ''
review_source: ''
lenses_ran: []
review_loop_iteration: 0
context: ['{project-root}/docs/superpowers/specs/2026-12-04-docs-site-design.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The site's Use it page is a stub ("This page is being written."). Someone who isn't technical can't see what to ask Claude for, and the design's goal 2 (tidy a messy section, file a page, save a summary from another app, find something) has no page behind it.

**Approach:** Write Use it as everyday "ask Claude to…" examples in simple English with made-up names, grouped by what people want to do, each with one line on what happens (including when Claude asks permission). Then run every example in an MCP Test notebook against the released version the page describes, and record what each did.

## Boundaries & Constraints

**Always:** Plain words; no tool names, IDs, XML, COM or MCP config on the page. Made-up names only (Recipes, Trip plans, Garden Plans, Packing list, Alex). Each example says what Claude does and what you'll see (a permission ask the first time it changes a notebook, where an export lands). Keep the three Home examples on the page, word for word. Link to Permissions, Undo and recovery, and Features and limits instead of repeating them. An example that didn't do what the page says is reworded or removed before merge, never left in.

**Never:** Screenshots. Real notebook, employer or person names, real user paths, account IDs. Permanent deletes in the examples. Edits to README, the guide, the server, the sidebar, or other pages (Home included). Promising what the released version doesn't do. Merging before the release the run used is out.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Build | `npm run build` in site/ | Use it builds; every in-site link resolves | Build error fixed before done |
| Live run | Each example typed in a fresh chat on the released version, MCP Test notebook open | Does what the page says | Reword or drop the example; record why |
| Search lag | "Find" example on a page made minutes ago | May miss it; Claude says results may be incomplete | Page says so; seed the page well before the run |

</frozen-after-approval>

## Open Questions

1. **Version for the run.** (a) 0.14.0-rc.1 once it is released, all 18 examples; PR merges with or after that release. (b) 0.13.0-rc.3 now; examples 6 and 7 are reworded to not promise the few-line edit, and the page is redone for 0.14. Recommended: (a).
2. **Which app runs the examples.** (a) All in the Claude desktop app, plus examples 4 and 14 again in Claude Code (their permission asks look different). (b) Desktop app only. (c) Every example in both apps (double the run). Recommended: (a).
3. **How many examples.** (a) All 18. (b) Trim to about 12 (drop 3, 5, 10, 15, 17, 18). Recommended: (a); each is a short request and the window ones are what people ask most about.
4. **"Save a summary from another app"** (design goal 2). (a) Use this chat's summary and text pasted from another app only. (b) Add an example that pulls from a connected app such as email; the run would need a connector with made-up data. Recommended: (a).
5. **Password-protected section example.** (a) Leave it out; link to Permissions. (b) Include "Read my password-protected Passports section"; Phill makes a protected section in MCP Test first. Recommended: (a).
6. **Plan length** (~2,000 tokens, over the 1,600 guide; the example table is most of it). (a) Keep as is: the table is the run sheet. (b) Move the table to a companion run-sheet file. Recommended: (a).

## Code Map

- `site/src/content/docs/use-it.md` -- the stub to fill. Slug fixed by `site/astro.config.mjs:26` (don't change it).
- `site/src/content/docs/index.mdx:16-18` -- the three Home examples (Recipes/Cakes, Garden Plans summary, boiler service); reuse word for word.
- `site/src/content/docs/features-and-limits.md` -- tone, front-matter (`title`, `description`) and link style (`/permissions/`, `/undo-and-recovery/`); already describes 0.14 (Markdown read, few-line edits).
- `plugin/skills/guide/SKILL.md` tool table, `references/page-writes.md` (update_page_elements), `references/hierarchy-writes.md`, `references/exports-and-packages.md:14` (exports go only to `Documents\OneNote Exports` by default) -- what each example really does.
- `story-permissions-undo-limits-and-troubleshooting-pages-plan.md` (this folder) -- pattern for tried-in notes and the name grep.

## Tasks & Acceptance

**Execution:**
- [ ] `site/src/content/docs/use-it.md` -- write the page: a short intro (ask in plain words; reading needs no permission; the first change to a notebook asks); groups below, each example as a quoted request plus one line on what happens; a "Good to know" list (search can lag, a change can be undone, exports land in Documents\OneNote Exports); a closing "Tried in" line with app and version from the run -- the page the ticket asks for.
- [ ] This plan, Implementation Notes -- the live-run table: example, app, version, tools seen, result, change made -- the Verify evidence.

Examples (request · tools it should use · what to check):

| # | Group | Request | Tools | Check |
|---|-------|---------|-------|-------|
| 1 | Find | "What notebooks do I have?" | get_hierarchy | Lists MCP Test |
| 2 | Find | "Find my notes about the boiler service and tell me when it's next due." | find_pages, get_page_content | Right page and date; says results may be incomplete |
| 3 | Find | "Which page am I looking at? Give me the gist." | get_windows, get_page_content | Names the page on screen |
| 4 | File | "Save a summary of this chat as a new page in my Garden Plans section." | create_page, update_page_content | Write ask the first time; page with title and summary |
| 5 | File | "Make a new page in Recipes with this week's meals as a table." | create_page, update_page_content | A real table |
| 6 | Edit | "Add 'sun hat' to the end of my Packing list." | get_page_content, update_page_elements | Line added, rest unchanged |
| 7 | Edit | "On my Packing list, change 'two towels' to 'three towels'." | get_page_content (Markdown), update_page_elements | Only that line changes |
| 8 | Tidy | "My Recipes section is a mess. Sort the pages by title and put the cake recipes under a page called Cakes." | get_hierarchy, reorder_hierarchy_children, create_page, set_page_level | Order and subpages right |
| 9 | Tidy | "Make a section called Ideas and move my Holiday ideas page into it." | create_section, move_hierarchy_object | Page now in Ideas |
| 10 | Tidy | "Rename my Misc section to Odds and ends." | rename_hierarchy_object | Renamed |
| 11 | Tidy | "Copy the pages from Old recipes into Recipes." | merge_sections | Pages copied; Old recipes still there |
| 12 | Undo | "Undo the change you just made to my Packing list." | list_journal, restore_from_journal | Earlier version comes back as a new page (the page says so) |
| 13 | Undo | "Delete my Old notes page." then "Bring it back." | delete_hierarchy_object, restore_from_recycle_bin | Recycle bin, then back |
| 14 | Share | "Save my Trip plans section as a PDF." | publish | File in Documents\OneNote Exports |
| 15 | Share | "Give me a link to my Packing list page." | get_hyperlink_to_object | Link opens the page in OneNote |
| 16 | Window | "Show me my Packing list in OneNote." | navigate_to | OneNote shows it |
| 17 | Window | "Let me pick the section to save this in." | quick_filing | OneNote's picker opens; page lands there |
| 18 | Window | "Sync my MCP Test notebook now." | sync_hierarchy | Says sync was requested, not finished |

Seed (by the run, through the tool, in MCP Test, before the examples): sections Recipes (Lemon cake, Pea soup, Carrot cake, Bread, Chocolate cake, out of order), Old recipes (two pages), Trip plans (Packing list with "two towels"), Garden Plans, Home (Boiler service, next due 14 March), Misc, and a page Old notes; Holiday ideas in Misc. Seed at least an hour before example 2 so search has indexed it.

**Acceptance Criteria:**
- Given the released version in the Claude desktop app, when each example is typed in a fresh chat, then it does what the page says, recorded in the run table.
- Given a jargon read-through by Phill, when he reads the page, then no unexplained term (tool names, COM, MCP, XML, IDs) appears.
- Given a name grep over the changed files, then no real notebook, employer or user names or paths appear.

## Implementation Notes

## Plan Change Log

## Review Triage Log

## Design Notes

- Examples follow what people want (find, file, edit, tidy, undo, share, OneNote's window), not the tool list; tool names stay in this plan only.
- Version: examples 6 and 7 use `update_page_elements` and example 7 the Markdown read, both 0.14 (merged, `Directory.Build.props` 0.14.0-rc.1, not released; newest tag `v0.13.0-rc.3`). The run needs **0.14.0-rc.1 or later, released**, and the PR merges with or after it (design, "Content and releases"). On 0.13 those two still work through `update_page_content` but the run would not test what ships.
- Considered an .mdx page with drawn chat pictures; going with plain .md because Permissions already draws the asks and text examples read aloud cleanly.

## Verification

**Commands:**
- `npm run build` in `site/` -- expected: success, `dist/use-it/index.html` present.
- Name grep over the changed files -- expected: only made-up names.

**Manual checks (if no CLI):**
- Every row of the run table says "as the page says", or the page was changed to match.
