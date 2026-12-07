---
title: 'Permissions, undo, limits and troubleshooting pages'
type: 'feature'
ticket: '8'
created: '2026-12-07'
status: 'built'
baseline_revision: '0521cee239b7050779c44ab94007e77034854e85'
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

**Problem:** Four site pages (Permissions, Undo and recovery, Features and limits, Troubleshooting) are stubs. A non-technical Claude desktop app or Claude Code user can't learn how permissions are asked, how to undo, what the tool can't do, or how to fix common failures.

**Approach:** Write the four pages in simple English from README.md and plugin/skills/guide/SKILL.md on main (0.13 behaviour), with drawn pictures of the dialogs and the in-chat form built from their real words in the source, and a "tried in" note per feature.

## Boundaries & Constraints

**Always:** Plain words for someone who isn't technical; jargon (tool names, settings keys, error codes) only where a reader must type or recognise it, explained in the same line. Made-up example names only (Trip plans, Recipes, Alex). Dialog and form words copied from the source, with the model-written names replaced by made-up ones. Every limit line of README "Safety model" (Requirements plus the table and "Limits, stated honestly") gets a plain-words line on Features and limits. Say which apps each feature was tried in, from the findings and live checks.

**Never:** Screenshots. Real notebook, employer or person names, real user paths, account or App IDs. Edits to README, the guide, the server, the Worker, the sidebar order, or other pages. Promising what the release doesn't do.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Build | `npm run build` in site/ | All four pages build; Permissions renders its pictures | Build error fixed before done |
| Dark mode | Starlight dark theme | Pictures stay readable (theme colours, no fixed white) | n/a |
| Screen reader | Picture of a dialog | Its words are real text inside a labelled figure | n/a |

</frozen-after-approval>

## Code Map

- `site/src/content/docs/{permissions,undo-and-recovery,features-and-limits,troubleshooting}.md` -- the stubs to fill. Slugs are fixed by `site/astro.config.mjs` (do not change it).
- `site/src/content/docs/bugs.mdx` -- pattern for an MDX page importing a component from `../../components/`.
- `site/src/components/IssueList.astro` -- existing component style.
- `src/OneNoteMcp.Core/Access/PermissionWords.cs` -- the exact words of every ask (Write, Read, PermanentDelete, Files, Folder, MissingFolder, Revoke). Claude Code buttons: Accept / Decline (defaults; spike-in-chat-form-safety-findings.md check 7). Read lifetimes: "This section, for 5 minutes", 1 hour, 8 hours, 24 hours, 7 days, "Until I revoke it", under "Allow for".
- `src/OneNoteMcp.Core/Access/PermissionRequests.cs:762-860` -- form titles and buttons: write "Allow Claude to write to this OneNote notebook?" Allow/Deny; read "Allow Claude to read this protected OneNote section?" Allow/Deny; delete "Delete this for good?" Delete for good/Cancel; files "Let Claude put files or file links on this OneNote page?" Allow/Deny; folder "Where should the new notebook go?" Create here/Cancel; missing folder "Create the missing folder?" Create folder and notebook/Cancel; revoke titles from `PermissionWords.Revoke`, Remove/Keep it.
- `src/OneNoteMcp.Server/Grants/permission-form.html` -- form layout (title, message, "Allow for" radios, Location radios + "Folder on this PC" box, two buttons) and the chat line "Permission form: you allowed the write Claude asked for. Claude will retry."
- `README.md` 75-108 (Requirements, Safety model), 109-162 (Grants, exe paths), 163-202 (journal, backups), 257-273 (desktop install, guide zip), 315 (large results), 427-457 (files, how it works, update check) -- sources of truth.
- `plugin/skills/guide/SKILL.md` 235-334 -- error and warning meanings for Troubleshooting.
- `src/OneNoteMcp.Core/Results/ToolErrors.cs:67-87` -- plain user actions per error.
- Tried-in evidence: `_bmad-output/.../epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md` (desktop chat: tools, form, no guide, Code tab), `story-permission-form-in-the-desktop-chat-write-and-read-grants-plan.md:191-192` (large results whole in the desktop chat; removal), `story-the-form-for-deletes-...-plan.md` (all form kinds live-checked in the desktop chat), `story-the-server-serves-the-guide-as-a-skill-plan.md:140` (Claude Code one-click delete dialog).

## Tasks & Acceptance

**Execution:**
- [x] `site/src/components/DialogPicture.astro` -- new: draws one ask as a framed box (which app, title, message lines, optional choice list or text box, buttons, caption) with Starlight theme colours -- pictures from real text, readable in dark mode and by screen readers.
- [x] `site/src/content/docs/permissions.mdx` (replaces `permissions.md`) -- why it asks and that only you can answer; the three ways (Claude Code dialog, desktop chat form, terminal command); each ask with its picture; the chat line and "Use caution" note; removing a permission; permanent-delete grant by terminal only; tried-in notes.
- [x] `site/src/content/docs/undo-and-recovery.md` -- undo a change, bring back an earlier version, the recycle bin, permanent-delete copies and section backups, what doesn't come back, how long copies are kept, the journal holds copies of your notes.
- [x] `site/src/content/docs/features-and-limits.md` -- what it can do; one plain line per Safety model limit; how the two apps differ (table with tried-in).
- [x] `site/src/content/docs/troubleshooting.md` -- symptom, cause, what to do: OneNote not running, dialog open, administrator mismatch, locked section, busy, "outcome unknown", changed since read, permission never appeared, settings file broken, missing images, search misses a new page, page background left light, no tools after install, update notice; link to report a bug.

**Acceptance Criteria:**
- Given README Safety model, when each limit is looked up on Features and limits, then it has a plain-words line.
- Given the source words, when each picture is compared, then title, message and buttons match (names made up).
- Given a jargon read-through, when a non-technical reader reads the pages, then no unexplained term (COM, MCP config, XML, stdio) appears.

## Implementation Notes

- 2026-12-07: `DialogPicture.astro` draws each ask from props (app, title, message, choices, text box, two buttons, caption) as a `figure role="group"` with an `aria-label` and a `figcaption`; the radio marks are `aria-hidden` with a screen-reader "(picked)". Colours are Starlight variables only (gray-2..6, white, black, accent, accent-low), so the box follows the theme. Seen in the built page with Playwright, both themes, read and folder and revoke pictures (screenshots not kept).
- `permissions.md` replaced by `permissions.mdx` (same slug). Ten pictures: write, read and permanent delete in both apps; files, new-notebook folder, missing folder and revoke (write) in the desktop form. Messages were built from `PermissionWords` with the form's and the dialog's button words, made-up names (Trip plans, Passports, Packing list, Italy 2027, Recipes, Alex) and the README's exe paths with user Alex; the folder picture uses the no-OneDrive variant so no OneDrive label had to be invented.
- Claude Code's own frame text around a dialog ("MCP server … requests your input", spike check 7) isn't drawn: its server-name part is elided in the findings, so the picture labels the app instead.
- Tried-in notes: Claude Code write/read (entry 12 check 3), permanent delete (guide-as-skill check 3); desktop write/read (entry 12 checks 1-2), delete and revoke (entry 13 live checks, commits 71a2952, 2f4ca9a), large results (entry 12 check 7). Review fix (2026-12-07): the page now says only write, read, delete and revoke were tried in the desktop app, and that the files and new-notebook forms weren't recorded as tried; entry 13's plan records only live checks 1-2 (delete) explicitly, and the missing-folder step and revoke wording came from that sitting. Claude Code's files and folder dialogs are described as "the same words, Accept and Decline", not as tried.

Safety model checklist (README 75-107 -> Features and limits):
- Requirements: Windows 10/11; OneNote desktop in a window, not the store app; Claude Code / desktop app / other; same privilege level -> "What you need".
- Table: Reading, Focus, Logs, Writing, Permanent delete, Undo, Stale edits -> "How it keeps your notes safe", one line each.
- Limits: search incomplete -> Search 1; search cache old text and `search.cacheMaxMB` -> Search 2; missing images -> Images 1; File Printout -> Images 2; grants vs hostile software, location inheritance, one-click auto-answer and headless, plugin guard (Claude Code only, best effort) -> Permissions 1-4; permission form gate, chat line as user, approvals file unguarded, Windows only -> Permissions 5; journal holds copies -> Your notes on disk; what writes can't do (notebook delete/move, images/ink, OneDrive personal only, HTMLBlock/HTML) -> What it can't change 1-4; images and attachments from a file -> Images 3; page you're editing -> What it can't change 5; outcome unknown -> 6; OneNote's temp copies -> Images 4; files on protected pages -> Images 5.

Verification (2026-12-07): `npm run build` in site/ passed (15 pages; the i18n and 404 content warnings are Starlight's own and predate this change); `dist/{permissions,undo-and-recovery,features-and-limits,troubleshooting}/index.html` present; 10 `dialog-picture` figures on Permissions; every in-site `#` link among the four pages resolves to an id. `npm ci` was not rerun (node_modules already installed, per the session). Name grep over the five files: no real names; the only user folder name is Alex.

- 2026-12-07 (build session): review patches applied by the implementer; `npm run build` in site/ passed again after them (15 pages; 10 pictures on Permissions; no `role="group"`). Left uncommitted, as the dispatch asked; bmad-build's commit step was skipped.

## Plan Change Log

## Review Triage Log

- Pass 1 (2026-12-07, lens: quick). Verdicts: high 0, medium 3, low 3, false 1, maybe-false 1.
  - medium, patch: permissions.mdx "Where this was tried" claims the files and new-notebook forms were tried in the desktop app. Story 13's plan records live checks of delete (checks 1-2) and the revoke words (commit 2f4ca9a); its planned checks 2-3 (files, new notebook) have no recorded result. Narrow the claim.
  - medium, patch: features-and-limits.md large-results desktop cell says "came through whole"; entry 12 check 7 says it came through `meta.result` (stored, read in parts). Say in parts, as in Claude Code.
  - medium, patch: jargon. `%USERPROFILE%\.onenote-mcp` is unexplained on undo-and-recovery.md and troubleshooting.md, and the dotted keys (`search.cacheMaxMB`, `journal.retentionDays`, `journal.maxSizeMB`) give no example of how they're written, on pages that warn a mistake turns writing off. Explain the folder in plain words; show the README's snippets.
  - low, patch: DialogPicture.astro `role="group"` overrides the figure role the matrix asks for. Delete it.
  - low, patch: undo-and-recovery.md has no tried-in note. Evidence: restore from journal live-tried in Claude Code (epic-safe-writes/story-restore-from-journal-plan.md:148-150, Nov 2026); permanent delete (guide-as-skill plan:140, Dec 2026). Add a short note; nothing recorded for the desktop app.
  - false: troubleshooting.md lacks tried-in notes. It describes error situations and fixes, not features; the "each feature names the apps" rule doesn't reach it.
  - maybe-false, defer: Claude Code read picture draws Accept/Decline. Accept/Decline is seen only for field-less asks (spike check 7); the read ask has a list field, and entry 12 check 3 says "Allow/Deny plus the lifetime list" (informal wording). Settle by looking at Claude Code's read dialog once.

## Design Notes

- Considered SVG files for the pictures; going with an Astro component because the words stay real text (exact, searchable, read aloud) and follow the dark theme.
- 0.13 (unreleased at planning: tag `v0.13.0-rc.1` at main, no GitHub release; newest release `v0.12.0-rc.1`): the in-chat form, one-click permanent delete, the `onenote-com-mcp` name, `permanently_delete_object`, the shared folder and the update check are all 0.13. Per the design ("Content and releases"), the pages describe 0.13 and the PR merges with or after the 0.13 release; no per-line hedging.
- README says Claude Code's write dialog is "Allow"; the server's dialog words and the spike say Accept / Decline. Pictures follow the source.

## Verification

**Commands:**
- `npm ci && npm run build` in `site/` -- expected: success, `dist/permissions/index.html` and the other three pages present.
- Name grep over the changed files -- expected: no real notebook, employer or user names or paths.

**Manual checks (if no CLI):**
- Every Safety model limit maps to a line (checklist in Implementation Notes).
