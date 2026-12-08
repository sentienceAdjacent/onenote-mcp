---
title: 'Home, install, agent and privacy pages'
type: 'feature'
ticket: '9'
created: '2026-12-07'
status: 'built'
baseline_revision: 'de7b506be634466baf2ef25e9f748e3fa82bdaf3'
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

**Problem:** Home is thin and the Install (desktop app, Claude Code, For developers), For agents and Your notes and privacy pages are stubs, so a new user can't install from the site, an agent has no page to follow, and nothing keeps the site's install commands in step with the README.

**Approach:** Write the five pages in simple English from README.md on main (release 0.13.0-rc.2), add `GET /api/release` to the Worker and a download button that uses it, and add a dependency-free Node check, run in the site workflow, that fails when the README's agent section and the site's install commands disagree.

## Boundaries & Constraints

**Always:** README "Install", "Uninstall", "For agents installing this" and "Files it uses" are the source; site pages say the same thing in plain words. Asset `onenote-com-mcp.mcpb`, plugin `onenote-com-mcp@sentienceadjacent`, marketplace `sentienceAdjacent/plugins`, desktop guide plugin `onenote-com-mcp-guide` (Customize > Plugins > Add > Add marketplace; after a release, the marketplace's menu > Check for updates; no "Sync automatically"). Each install path says which apps and release it was tried with, from build records only. Purge before removing, for each app. Made-up names only. The Worker reads GitHub as the GitHub App, cached like the lists.

**Never:** Real notebook, employer or person names, user paths or account IDs. Designing a fix for #285 (one pointer only). Pre-fill link parameters (entry 5's). Changes to the server, the guide, the sidebar order, the Permissions, Undo or Features pages. Anonymous GitHub calls from the Worker.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Newest release has the bundle | `GET /api/release` | `{tag, prerelease, published, mcpb, sha256, page, updated}` from the newest non-draft release (prereleases included) that has `onenote-com-mcp.mcpb` | none |
| Newest releases lack it | first page has none with the asset | 404 `{error:'not found'}` | button keeps the releases-page link |
| GitHub down, copy stored | upstream 5xx | stored copy, `stale: true` | as lists |
| No credentials (previews) | env without App secrets | 502 | button keeps the releases-page link |
| Wrong method | `POST /api/release` | 405, `Allow: GET` | none |
| README and site disagree | a command changed in one place only | check exits 1 naming the command and the file it's missing from | none |

## Decisions (Phill, 2026-12-07, relayed by the main session)

- Hash check on the desktop page: an optional "Check the download" fold.
- /api/release uses the App token as is; the button falls back to the releases page. Phill adds "Contents: read" only if production gets 403.
- Troubleshooting gains one bullet under "The permission question never appeared": some desktop chats don't show the form; use the Code tab or the typed command.
- Keep the whole ticket in one plan (about 2,200 tokens).

</frozen-after-approval>

## Code Map

- `worker/src/index.ts` -- route table; reuse `respond()`, `token()`, `deps()`; add `/api/release` before the `/api/` 404.
- `worker/src/issues.ts` -- `GITHUB_API`, `githubFetch`, `githubHeaders`, `repoPath()` (export it or copy the one-liner).
- `worker/src/cache.ts` -- `cached()`; default `staleOn` is right for releases.
- `worker/test/worker.test.ts` -- `mockGitHub`/`makeEnv`/`call` pattern; the mock routes by URL substring, add a `/releases` handler.
- `site/src/components/IssueList.astro` -- client-fetch and textContent-only pattern for the new button.
- `site/src/content/docs/{index.mdx,install/desktop-app.md,install/claude-code.md,install/for-developers.md,for-agents.md,privacy.md}` -- stubs (index has the preview and licence lines to keep). Slugs fixed by `site/astro.config.mjs`.
- `site/src/content/docs/troubleshooting.md` -- anchors to link: `#the-permission-question-never-appeared`, `#no-onenote-tools-after-installing`.
- `README.md` 242-401 (Install, Uninstall), 403-431 (For agents), 433-446 (Files it uses). CRLF line endings: normalise before comparing.
- `.github/workflows/site.yml` -- `check` job; README.md is already in its path filters.
- Tried-in evidence: `spike-mcpb-live-check-findings.md`, entry 12/13 plans (desktop chat, rc.1), issue #285 (Code tab, rc.1), `spike-in-chat-form-safety-findings.md` check 7 (Claude Code 2.1.337).

## Tasks & Acceptance

**Execution:**
- [x] `worker/src/releases.ts` -- new: `newestBundle(repo, token)` reads `/releases?per_page=30`, skips drafts, returns the first release with the `.mcpb` asset (and its `.sha256` when present), else null.
- [x] `worker/src/index.ts` -- `GET /api/release` through `respond('release','release', …)`.
- [x] `worker/test/worker.test.ts` -- one test per matrix row on the Worker side.
- [x] `site/src/components/DownloadButton.astro` -- a link to the releases page, upgraded in the browser to the bundle's address and tag from `/api/release`.
- [x] `site/src/content/docs/index.mdx` -- what it is, three everyday examples, two install cards, keep the preview and licence lines.
- [x] `site/src/content/docs/install/desktop-app.mdx` (replaces `.md`) -- button, optional hash check, drag onto Settings > Desktop app > Extensions, the unsigned warning's words, quit fully, add the guide plugin (the "1 plugin failed validation" note), try "list my OneNote notebooks", moving from `onenote`, one line: some chats don't show the permission form, see Troubleshooting.
- [x] `site/src/content/docs/install/claude-code.md` -- the two `/plugin` commands, restart, try it, updating, moving from `onenote` and the old marketplace.
- [x] `site/src/content/docs/install/for-developers.md` -- own marketplace, other clients, from source, in short, linking to README sections.
- [x] `site/src/content/docs/for-agents.md` -- written fresh: checks, the three routes with the README's exact commands, verify with `get_hierarchy`, never grant or purge, reporting two ways, never note content in a report.
- [x] `site/src/content/docs/privacy.md` -- what stays on the PC and where, what leaves it (the daily update check), Claude Code's own result files, uninstall and purge per app.
- [x] `site/scripts/check-install-commands.mjs` + `site/scripts/check-install-commands.test.mjs` -- the check and node:test fixtures (agree, README-only, site-only); `npm run check:install` in `site/package.json`.
- [x] `.github/workflows/site.yml` -- run the check and its tests in `check`.

**Acceptance Criteria:**
- Given the built site, when a reader goes Home > either install card, then every step to a working "list my notebooks" is on the site except the download.
- Given only the For agents page, when an agent follows it, then it can install by either route and check with `get_hierarchy`.
- Given a jargon read-through, then no unexplained COM, stdio, MCP config or XML outside For developers and For agents.

## Implementation Notes

- 2026-12-08: implemented by a subagent, review patches applied. Verification: site `npm run build` (16 pages), `npm run check:install` exit 0, `node --test scripts/check-install-commands.test.mjs` 9/9; worker `tsc --noEmit` clean, `vitest run` 107 passed, 1 failed: the pre-existing date-bound stale test in live.test.ts (deferred-work.md), not touched here. Name grep over added lines: no real names or user paths. Helpers `GITHUB_API`/`githubFetch`/`githubHeaders` live in `github-app.ts`, not `issues.ts` as the Code Map said.

## Plan Change Log

## Review Triage Log

- Pass 1 (2026-12-08, lens: quick). Verdicts: high 0, medium 4, low 0, false 0, maybe-false 1.
  - medium, patch: install/claude-code.md "Tried with" names 0.11.0-rc.1 for installing the plugin; the only record (spike-mcpb-live-check-findings.md:103) is the old `onenote` plugin, no record of installing `onenote-com-mcp`. Reword to what is recorded.
  - medium, patch: index.mdx says reading needs no asking and changes/deletes ask "the first time"; password-protected sections need a read grant and deleting for good asks each time (README 26, 139). Also the two install pages' "read straight away" lines. Reword.
  - medium, patch: check-install-commands.mjs checks only the two Install pages; privacy.md (purge paths, plugin uninstall) and for-developers.md (dotnet publish, claude mcp add) copy README Install commands unchecked. Add both to installPages.
  - medium, defer: worker/test/live.test.ts stale-copy test fails from 2026-12-08 (fixed date vs real clock and the 7-day limit). Pre-existing, file untouched; logged in deferred-work.md.
  - maybe-false, reject: desktop-app.mdx "Updating" (download the new bundle and install it the same way) has no README source. Troubleshooting on main already says the same; one live update would settle whether a drag replaces the installed extension. If wrong it would be low.

## Design Notes

- The check: commands are code spans and fenced-block lines starting with `claude `, `/plugin `, `$release`, `foreach`, `Invoke-`, `(Get-FileHash`, `git clone`, `dotnet `, `explorer.exe` or `& "`. README "For agents installing this" set must equal for-agents.md's set; each command on the two Install pages must appear in README "Install" or "Uninstall".
- Considered building For agents from the README at build time; going with a fresh page plus the check, because the design asks for a page written for the site.
- 0.13.0-rc.2 is published with `onenote-com-mcp.mcpb` (gh release view, 2026-12-07), so the merge condition holds.

## Verification

**Commands:**
- `npm ci && npm run build && npm run check:install && node --test scripts/` in `site/` -- expected: build passes, check exits 0, tests pass.
- `npx tsc --noEmit && npx vitest run` in `worker/` -- expected: pass.
- Name grep over changed files -- expected: no real names or paths.

**Manual checks (if no CLI):**
- On production after merge: the button points at the newest release's bundle; Phill's walk-through of both install paths.

