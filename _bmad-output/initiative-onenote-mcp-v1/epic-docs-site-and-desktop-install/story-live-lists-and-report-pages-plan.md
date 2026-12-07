---
title: 'Live lists and report pages'
type: 'feature'
ticket: '4'
created: '2026-12-07'
status: 'built'
baseline_revision: '0521cee239b7050779c44ab94007e77034854e85'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/docs/superpowers/specs/2026-12-04-docs-site-design.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The site has only the Open bugs list, uncached, first 100, with no status, and nothing on Backlog or `/report/<n>`. Story D4 (design: The Worker; When things fail) needs both lists, plain statuses, paging, caching with stale answers, and the report status page.

**Approach:** Extend the tracer's Worker: one GitHub reader that pages, a cache layer (Workers Cache API for the 5-minute fresh copy, a KV namespace for the last good answer), `list=backlog`, `GET /api/report/<n>`, and the `/report/*` page route. The site gets a live Backlog page, statuses on both lists, and a Report status page. The KV namespace also holds the per-report record that entry 5 writes.

## Boundaries & Constraints

**Always:** GitHub App auth only (tracer's `github-app.ts`). Text reaches pages through `textContent` only. Logs carry status codes only, never keys or tokens. No KV namespace ID, account ID or App ID in any file: the KV binding has no `id`, so `wrangler deploy` provisions it. Every KV and Cache API failure is caught and degrades to "no cache", never a 5xx by itself. The Worker runs without the KV binding (previews have none).

**Never:** `/api/submit`, the form, Turnstile, writing report records (entry 5; this entry only defines and reads them). `/api/release` (entry 9). Page content beyond the three live pages. Server (.NET) changes. Workflow changes.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Bugs | `list=bugs` | 200 `{items:[{number,title,status,created,url}],updated}`: open, label `bug`, no PRs, newest first, all pages | none |
| Backlog | `list=backlog` | same shape: open, labelled `story` or `request`, not `bug`, `epic` or `spike`, no PRs | none |
| Status | labels | `review`→"nearly done" over `in-progress`→"being worked on" over `backlog`→"planned"; none → `null`; no other label returned | none |
| Paging | > 100 issues | follows `Link: rel="next"`, at most 10 pages | none |
| Fresh cache | same key within 5 min | served from cache, no GitHub call | cache failure → go to GitHub |
| GitHub down | 5xx/403/429/network, last good answer in KV | 200 with that answer, `stale:true`, `updated` = its time; page shows "Last updated <time>" | log status only |
| GitHub down, no KV answer | same, nothing stored | 502 `{error:"unavailable"}`; page links to GitHub | log status only |
| Report | `/api/report/<n>`, issue labelled `from-site`, or with a KV report record | 200 `{number,title,body,state,status,created,url,replies:[{author,body,created}],updated}`; replies only from maintainers and this App | stale/502 as lists |
| Report not found | bad number, not `from-site` and no record, PR, 404/410, transferred (3xx), other repo | 404 `{error:"not found"}`; page: "We can't find that report" + links to both lists | cached 5 min, not stored in KV |
| Report page | `GET /report/<anything>` | the static `/report/` page; its script reads the number from the path | none |

</frozen-after-approval>

## Code Map

- `worker/src/index.ts` -- router; `json()` helper; `issues()` handler to generalise. Keep 404/405 behaviour and the "status code only" log rule.
- `worker/src/issues.ts` -- `listBugs`; becomes the paged reader plus list/report mapping.
- `worker/src/github-app.ts` -- reuse `getInstallationToken`, `githubHeaders`, `GitHubError`, `GITHUB_API`. Do not change auth.
- `worker/src/env.ts` -- add `SITE_KV?: KVNamespace`.
- `worker/wrangler.jsonc` -- add `kv_namespaces: [{binding:"SITE_KV"}]` (no id), `"/report/*"` to `run_worker_first`. Not in `previews`: previews run without KV and without the App key (Phill, 2026-12-07).
- `worker/test/worker.test.ts` -- existing matrix tests; `list=backlog` currently asserts 400 and must change. Fetch is mocked with `vi.stubGlobal`.
- `site/src/components/IssueList.astro` -- client list renderer; add `backlog`, status, stale line.
- `site/src/content/docs/backlog.md` -- stub to replace. `bugs.mdx` is the model.
- `site/astro.config.mjs` -- sidebar is explicit; the report page stays out of it.
- `docs/site-setup.md` -- owner setup; add the KV note.
- Labels (`gh label list`, 2026-12-07): `bug story request epic spike backlog in-progress review from-site` exist.
- Comment authors (`gh api …/issues/comments`, 2026-12-07): the maintainer shows as `User`/`MEMBER`; `github-actions[bot]` also comments (`Bot`/`NONE`) and must be left out.
- Cloudflare facts (docs via Context7, 2026-12-07): KV free plan 1,000 writes/day, 100,000 reads/day, 1 write/s per key; Cache API works on custom domains, and the Worker's cache is shared across its hostnames. Wrangler 4.171.0 `deploy` auto-creates a KV binding with no `id` (`experimental-auto-create` defaults true) and later deploys inherit it; Previews need bindings in `previews` to get any.

## Tasks & Acceptance

**Execution:**
- [x] `worker/src/cache.ts` -- `cached(key, load, deps)`: Cache API fresh copy (5 min); on success store KV `cache:<key>` = `{v:1,saved,data}` only when data changed or the stored copy is ≥ 1 h old; on `GitHubError`/network failure return the KV copy marked stale, else rethrow. Not-found results cached in the Cache API only.
- [x] `worker/src/reports.ts` -- report record format: key `report:<n>`, value `{v:1,number,filed}`; `reportRecordKey`, `readReportRecord`, `writeReportRecord` (the last for entry 5, tested here).
- [x] `worker/src/issues.ts` -- paged `listOpenIssues(repo, token, labels?)`, `plainStatus(labels)`, `bugsRows`, `backlogRows`, `getReport(repo, token, n, appId, kv)` (issue with `redirect:"manual"`, `repository_url` check, comments paged and filtered).
- [x] `worker/src/index.ts`, `worker/src/env.ts`, `worker/wrangler.jsonc` -- routes per matrix; `/report/*` rewrites to the `/report/` asset.
- [x] `worker/test/*.test.ts` -- every matrix row, plus cache-hit/no-call, KV write throttle, KV-absent and KV-throwing paths, record round trip.
- [x] `site/src/components/IssueList.astro` -- `list: 'bugs'|'backlog'`, status per row, "Last updated" when stale.
- [x] `site/src/content/docs/backlog.mdx` (replaces `backlog.md`) -- the Backlog rule in plain words + the list + GitHub link.
- [x] `site/src/components/ReportStatus.astro`, `site/src/content/docs/report.mdx` -- Report status page: title, state, status, body, replies, not-found and unavailable states.
- [x] `docs/site-setup.md` -- KV note: created by the next deploy; check the binding; token needs KV edit.

**Acceptance Criteria:**
- Given the repo after the change, when grepped for key headers, tokens, account/namespace/App IDs, then nothing matches.
- Given `npm test` in `worker/` and `npm run build` in `site/`, then both pass and `site/dist/report/index.html` and `backlog/index.html` exist.
- Given `wrangler deploy --dry-run`, then the config is valid with the KV binding.

## Implementation Notes

- Missing App credentials are treated like GitHub being down (`MissingCredentialsError`), so a stored answer is still served; with none, 502 as before. Network failures are `TypeError`s from `fetch`; any other error is rethrown and gives 502 without touching KV.
- Cache API keys are built on the request's own origin (`<origin>/__cache/<key>`); the stored copy carries its save time and is ignored after 5 minutes even if the cache keeps it longer.
- `nextLink` follows only links on `https://api.github.com/`, so the token never goes elsewhere.
- A bad report number (not 1–999999999) returns 404 without a GitHub call or a cache entry.
- `docs/site-setup.md`: the KV step does not claim which token template includes KV edit (unverified); it says to check the token for Workers KV Storage Edit.
- 2026-12-07 (build lead): the implementation subagent stopped reporting after its last edit, so the build lead ran verification and applied the review patches. `site/src/content/docs/backlog.md` is deleted (replaced by `backlog.mdx`).

## Plan Change Log

## Review Triage Log

Quick lens, iteration 0 (2026-12-07). Verdicts checked against the code by the build lead. Counts: medium 1, low 4 (one from the build lead), false 0, maybe-false 0.

| # | Finding | Verdict | Evidence | Route |
|---|---------|---------|----------|-------|
| 1 | `cache.ts` `isUpstreamFailure` counts every `TypeError` as a network failure, so a bug in our own mapping serves the stale KV copy and logs "GitHub unavailable" | medium | `labelNames` and the row mappers can throw `TypeError` inside `load()`; `cached()` then returned the stored copy | patch: `githubFetch` in `github-app.ts` turns a fetch rejection into `GitHubError(0)`; used by the token mint, `getPaged` and `getReport`; `TypeError` dropped from `isUpstreamFailure`; test added |
| 2 | `getReport`: a 404 caused by the App losing repo access reads as "not found", not "unavailable" | low | real only after an uninstall, rename or access loss, when the lists are down too; telling the two 404s apart needs an extra repo call | rejected (low, unlikely, fix adds a branch) |
| 3 | Backlog pages all open issues before filtering, so past 1,000 open items it is cut without a sign | low | the repo has 11 open issues (`gh api`, 2026-12-07); the 10-page cap is the plan's | rejected (low, unlikely, fix adds a flag) |
| 4 | A 200 with a non-JSON body throws `SyntaxError`, giving 502 instead of the stored copy | low | GitHub answering 200 with a bad body is rare; the fix wraps three parses | rejected (low, unlikely, fix adds guards) |
| 5 | `/report/*` in `run_worker_first` makes report page views count toward the Worker's request limit, unlike the design's sentence | low | 100,000 requests a day against a handful of report views; the fix (an assets rewrite rule) is not a direct correction | rejected (low, unlikely to matter); noted for Phill |
| 6 | (build lead) `docs/site-setup.md`: a local interactive `wrangler deploy` writes the provisioned namespace ID into `wrangler.jsonc` | low | wrangler 4.171.0 `provisionBindings` writes IDs back when not CI | patch: one line telling the owner to discard that change |

Security review (coordinator, 2026-12-07, PR open). Verdict: medium, real: a report that became not found kept its KV last-good copy, so a later GitHub failure could serve its deleted content as stale.

| # | Finding | Verdict | Evidence | Route |
|---|---------|---------|----------|-------|
| S1 | `cache.ts` `cached()`: a not-found load leaves `cache:<key>` in KV | medium | the null branch only wrote the Cache API; the next upstream failure read KV and returned the old report | patch: a not-found result deletes the KV copy; tests in `live.test.ts` (cached() and an ok, gone, down report sequence) |
| S2 | A stored copy had no age limit | medium | `readStored` returned any v1 copy however old | patch: `STALE_MAX_MS` = 7 days; an older copy is deleted and not served; boundary test |
| S3 | Reports fell back to stale on any upstream failure, 4xx included | medium | 401/403/429 from the token mint or the issue read meant the copy was served after access or visibility changed | patch: `CacheDeps.staleOn`; reports pass `isOutage` (GitHub 5xx or network `GitHubError(0)` only); lists keep the wider rule; tests for 401/403/404/429 vs 0/500/503 |
| S4 | `cached()`: a report load refused by `staleOn` (a non-outage 4xx) rethrew but left the KV copy, so a later outage could still serve it | medium | after a 403 the copy stayed under `cache:report:<n>`; the next 503 would return it stale | patch: an upstream error that `staleOn` rejects deletes the stored copy before rethrowing; lists are unaffected (their `staleOn` is the default). Tests: a 403 deletes the report copy and the next 503 gives 502; a list keeps its copy on a 403 |

Checks after the patch: `npm test` in `worker/` 96/96, `npx tsc --noEmit` clean. After S4: 98/98, `tsc` clean.

## Design Notes

- **Replies "only from Phill and the bot":** kept as a rule, not a login: a `User` with `author_association` `OWNER` or `MEMBER`, or a comment whose `performed_via_github_app.id` equals `GITHUB_APP_ID`. No personal login is committed. Risk: GitHub can show a private org member as `CONTRIBUTOR`; the Verify run checks it on the live preview.
- **Two cache layers:** KV alone would write every 5 minutes per key and per list, which crosses 1,000 writes a day; the Cache API has no write limit but no stale copy after eviction. Write-on-change-or-hourly bounds KV writes to about 24 a day per key. "Last updated" can then read up to an hour older than the last check, never newer.
- **Titles and bodies** are returned raw in JSON and rendered with `textContent` (the tracer's rule); "escaped" in the design is met at render.
- **Status for closed reports:** `state` is returned separately; the page shows "Closed" in place of a status.

## Verification

**Commands:**
- `npm test` and `npx tsc --noEmit` in `worker/` -- all green.
- `npm run build` in `site/` -- succeeds; `dist/backlog/` and `dist/report/` exist.
- `npx wrangler deploy --dry-run --outdir .wrangler/dry` in `worker/` -- config valid.
- Secret/name grep over `site/src`, `worker/src`, `worker/test`, `worker/wrangler.jsonc`, `docs/site-setup.md` -- clean.

**Manual checks (if no CLI):**
- Ticket Verify on the live preview/site (Phill): lists vs GitHub views, label change within 5 min, a throwaway `from-site` issue on its report page with only maintainer and bot replies. Previews have no App key (Phill, 2026-12-07), so this runs after deploy.
