---
title: 'Use it page, with every example run'
type: 'feature'
ticket: '7'
created: '2026-12-08'
status: 'built'
baseline_revision: 'cece0ecc49f079641d369c6ebf0682997bf71e99'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: ['{project-root}/docs/superpowers/specs/2026-12-04-docs-site-design.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The site's Use it page is a stub ("This page is being written."). Someone who isn't technical can't see what to ask Claude for, and the design's goal 2 (tidy a messy section, file a page, save a summary from another app, find something) has no page behind it.

**Approach:** Write Use it as everyday "ask Claude to…" examples in simple English with made-up names, grouped by what people want to do, each with one line on what happens (including when Claude asks permission). Then run every example in an MCP Test notebook against the released version the page describes, and record what each did.

## Boundaries & Constraints

**Always:** Plain words; no tool names, IDs, XML, COM or MCP config on the page. Made-up names only (Recipes, Trip plans, Garden Plans, Packing list, Alex). Each example says what Claude does and what you'll see (a permission ask the first time it changes a notebook, where an export lands). Keep the three Home examples on the page, word for word. Link to Permissions, Undo and recovery, and Features and limits instead of repeating them. An example that didn't do what the page says is reworded or removed before merge, never left in.

**Never:** Screenshots. Real notebook, employer or person names, real user paths, account IDs. Permanent deletes in the examples. Edits to README, the guide, the server, the sidebar, or other pages (Home included). Promising what the released version doesn't do. Merging before the release the run used.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Build | `npm run build` in site/ | Use it builds; every in-site link resolves | Build error fixed before done |
| Live run | Each example typed in a fresh chat on the released version, MCP Test notebook open | Does what the page says | Reword or drop the example; record why |
| Search lag | "Find" example on a page made minutes ago | May miss it; Claude says results may be incomplete | Page says so; seed the page well before the run |

## Decisions (Phill, 2026-12-08)

- Version: the run uses 0.14.0-rc.1, released; all 18 examples; the PR merges with or after that release.
- Apps: every example in the Claude desktop app; examples 4 and 14 again in Claude Code.
- All 18 examples stay.
- "Summary from another app" means this chat's summary and text pasted from another app only; no connector examples.
- No password-protected section example; the page links to Permissions instead.
- The plan keeps its length; the example table is the run sheet.
- The live run and the page's "Tried in" line are filled later by the run; the build leaves a placeholder for them.

</frozen-after-approval>

## Code Map

- `site/src/content/docs/use-it.md` -- the stub to fill. Slug fixed by `site/astro.config.mjs:26` (don't change it).
- `site/src/content/docs/index.mdx:16-18` -- the three Home examples (Recipes/Cakes, Garden Plans summary, boiler service); reuse word for word.
- `site/src/content/docs/features-and-limits.md` -- tone, front-matter (`title`, `description`) and link style (`/permissions/`, `/undo-and-recovery/`); already describes 0.14 (Markdown read, few-line edits).
- `plugin/skills/guide/SKILL.md` tool table, `references/page-writes.md` (update_page_elements), `references/hierarchy-writes.md`, `references/exports-and-packages.md:14` (exports go only to `Documents\OneNote Exports` by default) -- what each example really does.
- `story-permissions-undo-limits-and-troubleshooting-pages-plan.md` (this folder) -- pattern for tried-in notes and the name grep.

## Tasks & Acceptance

**Execution:**
- [x] `site/src/content/docs/use-it.md` -- write the page: a short intro (ask in plain words; reading needs no permission; the first change to a notebook asks); groups below, each example as a quoted request plus one line on what happens; a "Good to know" list (search can lag, a change can be undone, exports land in Documents\OneNote Exports); a closing "Tried in" line with app and version from the run -- the page the ticket asks for.
- [x] This plan, Implementation Notes -- the live-run table: example, app, version, tools seen, result, change made -- the Verify evidence.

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

Page written 2026-12-08 (build only; the live run hasn't happened). Groups: Find things, File notes away, Change a page, Tidy up, Undo, Share, OneNote's window, then Good to know and a "Tried in" placeholder line (visible on purpose, so it can't be published unfilled). The three Home examples are reused word for word (checked by string match). Links: Permissions (#writing-to-a-notebook, #reading-a-password-protected-section, #deleting-for-good-without-being-asked), Undo and recovery, Features and limits, and the page's own #good-to-know; all resolve in the built HTML.

Wording choices the run should check:
- Example 12 (after review): the request is now "Bring back my Packing list as it was this morning." (fresh chat, new page through the recovery journal); the page adds that "undo that change" in the same chat writes the old content back on the page, as Undo and recovery says. Run the new request.
- Example 4: the line also says the same works for text pasted from another app (Decisions: "summary from another app" includes pasted text). Paste a short text in example 4's chat, or drop that sentence.
- Example 13: mentions that deleting for good asks first unless allowed in that notebook (Permissions "Deleting for good without being asked"); no permanent delete is run.
- Example 18 (after review): the request is "Sync my Family notebook now."; in the run, say MCP Test in place of Family.
- Example 17 (after review): the request is "Write a note saying 'Call the plumber on Friday', and let me pick the section to save it in.", so it works in a fresh chat.
- Review patches (2026-12-08) applied by the build session, not the implementer; `npm run build` in site/ passed again (16 pages; the delete-for-good link now goes to #deleting-for-good-without-being-asked; no "MCP Test" on the page).

Live run, 2026-12-08 (Phill, Claude desktop app, 0.14.0-rc.1 .mcpb, seed in the test cloud notebook). All 18 ran in **one chat**, not fresh chats; examples 2, 4, 11 and 15 get re-run in fresh chats on 0.14.0-rc.2 (#310). Claude Code runs of 4 and 14 wait for the plugins catalog to pin 0.14. Tools from the desktop app's MCP log; hierarchy and page text checked through the dev server.

| # | App | Version | Tools seen | Result | Change made |
|---|-----|---------|-----------|--------|-------------|
| 1 | Desktop | 0.14.0-rc.1 | get_hierarchy | as the page says |  |
| 2 | Desktop | 0.14.0-rc.1 | find_pages (fromRoot, 49 s first, ~120k chars), read_result ×5 | **not ok**: server returned the hit; Claude missed it in ~120k chars of empty sections | #310 item 1; re-run on rc.2 |
| 3 | Desktop | 0.14.0-rc.1 | get_windows, get_page_content | as the page says |  |
| 4 | Desktop | 0.14.0-rc.1 | update_page_elements (unasked), get_hierarchy, create_page, update_page_content | summary page ok; **pasting the text alone made Claude write to the last-viewed page** | #310 item 2; re-run on rc.2 in a fresh chat |
| 5 | Desktop | 0.14.0-rc.1 | get_hierarchy, create_page, get_page_content, update_page_content | as the page says (real table, 8 rows); Claude first asked what meals | page: add "If it doesn't know the meals, it asks or suggests some" |
| 6 | Desktop | 0.14.0-rc.1 | get_page_content, update_page_elements | as the page says (only the line added; text diff checked) |  |
| 7 | Desktop | 0.14.0-rc.1 | find_pages (scoped), get_page_content, update_page_elements | as the page says (only the line changed; text diff checked) |  |
| 8 | Desktop | 0.14.0-rc.1 | get_hierarchy, create_page, reorder_hierarchy_children (StaleWrite, re-read, retry ok), set levels | as the page says (cakes at level 2 under Cakes; hierarchy checked) |  |
| 9 | Desktop | 0.14.0-rc.1 | create_section, move | as the page says |  |
| 10 | Desktop | 0.14.0-rc.1 | rename_hierarchy_object | as the page says |  |
| 11 | Desktop | 0.14.0-rc.1 | create_page ×2, update_page_content ×2 (no merge_sections) | **not ok**: pages re-typed, not copied | #310 item 3; re-run on rc.2 |
| 12 | Desktop | 0.14.0-rc.1 | list_journal, restore_from_journal | as the page says: new page beside current; Claude asked which version (page didn't exist "this morning" in the seed) |  |
| 13 | Desktop | 0.14.0-rc.1 | delete_hierarchy_object, restore_from_recycle_bin | as the page says (hierarchy checked) |  |
| 14 | Desktop | 0.14.0-rc.1 | publish | as the page says (Documents\OneNote Exports) |  |
| 15 | Desktop | 0.14.0-rc.1 | get_web_hyperlink_to_object | **not ok**: web link opened in a browser panel, not OneNote | #310 item 4; re-run on rc.2 |
| 16 | Desktop | 0.14.0-rc.1 | navigate_to | as the page says |  |
| 17 | Desktop | 0.14.0-rc.1 | quick_filing (11 s, user picked Home), create_page, update_page_content | as the page says |  |
| 18 | Desktop | 0.14.0-rc.1 | sync_hierarchy | as the page says ("asked", not "done"); run said MCP Test Cloud for Family |  |

Re-runs in fresh chats (Phill, Claude desktop app):

| # | Version | Result | Change made |
|---|---------|--------|-------------|
| 2, 4, 11, 15 | 0.14.0-rc.2 | 4, 11 as the page says; 2 right but the first search slow; 15 link shown as a web link | #316 (search in one call, link wording), #317 (cache fill at startup) |
| 2 | 0.14.0-rc.4 | right page and date; first search 44 s (cache fill still running); after a restart and the fill finishing, 0.45 s with every page from the cache | #333 (faster fill); page: "Good to know" says the first search can take up to a minute |
| 3 | 0.14.0-rc.4 | Claude first reached for a browser tool; named the page and summed it up once asked about OneNote | request now says "Which OneNote page am I looking at?" |
| 4 | 0.14.0-rc.4 | as the page says (fresh chat, summary page in Garden Plans) |  |
| 6 | 0.14.0-rc.4 | as the page says; Claude asked which of two Packing lists |  |
| 10 | 0.14.0-rc.4 | as the page says (already renamed in an earlier run) |  |
| 11 | 0.14.0-rc.4 | as the page says; Claude asked before copying again |  |
| 15 | 0.14.0-rc.4 | a clickable link plus the offer to show the page in OneNote | page wording updated to match |

Claude Code runs of 4 and 14: not done yet; the "Tried in" line names only the desktop app.

## Plan Change Log

## Review Triage Log

- Pass 1 (2026-12-08, lens: quick). Verdicts: high 0, medium 3, low 2, false 2, maybe-false 0.
  - false: live run not done and plan in review. The Decisions leave the run and the "Tried in" line to the later run; the build stops at built by design.
  - false: frozen block edited. Step 2 writes each Open Questions answer into the frozen block as a decision; that is what the Decisions section is. The Never line's wording fix kept its meaning.
  - medium, patch: example 12 contradicted undo-and-recovery.md:10-14 (same-chat undo writes back on the page; new page is for older versions). Request changed to "as it was this morning"; same-chat undo stated as the page says.
  - medium, patch: example 17 had nothing to save in a fresh chat. Request now names the note.
  - medium, patch: example 18 put "MCP Test" (the real test notebook name, and MCP jargon) on the page. Now "Family"; the run substitutes MCP Test.
  - low, patch: example 13 linked #deleting-for-good; the lasting permission is under #deleting-for-good-without-being-asked (permissions.mdx:155). Link fixed.
  - low, patch: "Before every change… you can undo it" and "Changes can be undone" overstated; undo-and-recovery.md:6 says most, with a "What can't be brought back" section. Now "most".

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
