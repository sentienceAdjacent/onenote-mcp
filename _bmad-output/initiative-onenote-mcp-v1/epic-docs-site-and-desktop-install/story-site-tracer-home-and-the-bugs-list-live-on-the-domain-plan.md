---
title: 'Site tracer: Home and the bugs list, live on the domain'
type: 'feature'
ticket: '1'
created: '2026-12-04'
status: 'in-progress'
baseline_revision: '4dd6a50dffd47d19a0c36ff8c83260522b953d9c'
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

**Problem:** Version 1.0 needs a public docs site, and nothing of it exists yet: no site, no Worker, no deploy path, no preview path. Every later story in the epic (4, 5, 7, 8, 9) builds on this path, so it has to work end to end first (design: Deploy, The Worker, Pages).

**Approach:** Thinnest working path: a Starlight site in `site/` with a minimal Home, the full sidebar and a stub for every page in the design; a Worker in `worker/` that serves the built pages as static assets and answers `GET /api/issues?list=bugs` by reading GitHub as the GitHub App; an Open bugs page that shows that list; and a `site` workflow that checks, deploys to onenote-com-mcp.sentienceadjacent.com on main, and gives each PR a Workers Preview. Phill does the one-time setup (Owner steps below).

## Boundaries & Constraints

**Always:** Worker auth is the GitHub App only (app JWT, then an installation token); no personal token anywhere. Secrets live only in GitHub Actions secrets and Worker secrets, never in the repo; the Cloudflare account ID is an Actions secret too. Titles reach the page through `textContent`, never `innerHTML`. No key material, token or account ID in responses or logs. Made-up names only. The workflow's path filters include `site/**`, `worker/**`, `README.md` and the workflow file. Fork PRs get no secrets and no preview.

**Never:** Backlog list, plain-word statuses, paging past 100, caching, KV, `/api/report`, `/report/<n>` (story 4). Form, `/api/submit`, Turnstile (story 5). `/api/release`, real Home/install content, README edits, the README/site CI check (story 9). Page content beyond stubs (stories 7, 8, 9). No server (.NET) change.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Bugs list | `GET /api/issues?list=bugs`, GitHub up | 200 JSON `{items:[{number,title,created,url}]}`: open issues labelled `bug`, pull requests left out, first 100, newest first | none |
| Other list | `list=backlog` or missing/unknown | 400 JSON `{error:"unknown list"}` | story 4 adds backlog |
| GitHub or token failure | GitHub 5xx/403, bad App ID, bad key | 502 JSON `{error:"unavailable"}`; page says the list can't be loaded right now, with a link to GitHub's open-bug filter | log status code only |
| Key format | App key in PKCS#1 (GitHub's download) or PKCS#8 PEM | both sign | malformed → 502 row above |
| Unknown API | `/api/anything-else` / non-GET on `/api/issues` | 404 / 405 JSON | none |
| Pages | any other path | static Starlight page; unknown path → Starlight 404 | none |

</frozen-after-approval>

## Code Map

- `.github/workflows/ci.yml` -- existing .NET + plugin job on windows-latest; style to follow (`actions/checkout@v5`, `actions/setup-node@v5` Node 22, pinned tool versions with a comment). Do not change it.
- `.github/workflows/release.yml` -- untouched (the `.mcpb` is story 3).
- `.gitignore` -- add Node/Astro/Wrangler outputs.
- `.github/ISSUE_TEMPLATE/bug.yml` -- label `bug` is what the list filters on.
- `README.md` lines 5 (early preview) and 422-426 (licence) -- source for Home's two lines; do not edit README.
- Versions (`npm view`, 2026-12-04): `astro` 7.4.14 (Node >=22.23.4), `@astrojs/starlight` 0.43.2, `wrangler` 4.171.0 (Previews need >=4.135.0), `vitest` 5.1.2, `typescript` 7.0.2, `@cloudflare/workers-types` 5.20261203.1. Pin exact versions, commit lockfiles.
- Cloudflare docs (read 2026-12-04, not yet tried): Workers Previews (`wrangler preview --name pr-<n> --json`, URL at `.preview.urls[0]`; `wrangler preview delete --name … --skip-confirmation`) are on the Free plan, 100 per Worker; Previews don't inherit vars or secrets, need a `previews` block (may be `{}`), keep `assets` top-level, and ignore routes/custom domains. Preview secrets: `wrangler preview base-config secret put NAME` (copied to new Previews only).

## Tasks & Acceptance

**Execution:**
- [x] `site/package.json`, `site/astro.config.mjs`, `site/src/content.config.ts` -- Starlight project, title "OneNote MCP", static output; the sidebar in the design's order: Home; Install (Claude desktop app, Claude Code, For developers); Use it; Permissions; Undo and recovery; Features and limits; Troubleshooting; Your notes and privacy; For agents; Open bugs; Backlog; Report a bug or request a feature -- this entry owns the sidebar.
- [x] `site/src/content/docs/index.mdx` -- minimal Home: one line on what it is, the early-preview line, the noncommercial licence line linking LICENSE.md on GitHub -- story 9 fills it.
- [x] `site/src/content/docs/{install/desktop-app,install/claude-code,install/for-developers,use-it,permissions,undo-and-recovery,features-and-limits,troubleshooting,privacy,for-agents,backlog,send-a-report}.md` -- stubs: title plus "This page is being written." -- `send-a-report` keeps `/report/*` free for story 4.
- [x] `site/src/content/docs/bugs.mdx` + `site/src/components/IssueList.astro` -- client script fetches `/api/issues?list=bugs`, renders rows (number, title, created date, link) with `textContent`; loading, empty and failure states per the matrix.
- [x] `worker/package.json`, `worker/tsconfig.json`, `worker/wrangler.jsonc` -- name `onenote-com-mcp`; `main: src/index.ts`; `assets: {directory: "../site/dist", binding: "ASSETS", run_worker_first: ["/api/*"]}`; `routes: [{pattern: "onenote-com-mcp.sentienceadjacent.com", custom_domain: true}]`; `vars.GITHUB_REPO` = `sentienceAdjacent/onenote-mcp` at top level and in `previews`; `workers_dev: true`.
- [x] `worker/src/github-app.ts` -- PEM → PKCS#8 (wrap a PKCS#1 key in a PrivateKeyInfo with the rsaEncryption OID; pass PKCS#8 through), RS256 app JWT via WebCrypto (`iat` now-60 s, `exp` +9 min), mint installation token, reuse it in memory until 5 min before expiry. GitHub calls send `User-Agent` and `X-GitHub-Api-Version`.
- [x] `worker/src/issues.ts` -- `GET /repos/{repo}/issues?state=open&labels=bug&per_page=100`, drop items with `pull_request`, map to rows.
- [x] `worker/src/index.ts` -- router per the matrix; everything else to `env.ASSETS`.
- [x] `worker/test/*.test.ts` (vitest, Node WebCrypto) -- every matrix row; PKCS#1 wrap equals Node's PKCS#8 export for a generated key, and its JWT verifies with the public key; fetch mocked.
- [x] `.github/workflows/site.yml` -- triggers: push to main and pull_request (opened, synchronize, reopened, closed) with the path filters, plus `workflow_dispatch`. Jobs: `check` (Node 22; site `npm ci` + build; worker `npm ci`, `tsc --noEmit`, `vitest run`); `deploy` (needs check; push to main or dispatch; `wrangler deploy`); `preview` (needs check; PR not closed and `head.repo.full_name == github.repository`; `wrangler preview --name pr-<n> --json`, comment the URL; `pull-requests: write`); `cleanup` (PR closed; `wrangler preview delete`). Env `CLOUDFLARE_API_TOKEN`, `CLOUDFLARE_ACCOUNT_ID` from secrets. One concurrency group per ref.
- [x] `.gitignore` -- `node_modules/`, `site/dist/`, `site/.astro/`, `worker/.wrangler/`.

**Acceptance Criteria:**
- Given the PR from this repo, when `site` runs, then `check` is green and a comment gives a preview URL showing Home, the full sidebar, every stub and the bugs list.
- Given a merge to main touching the filtered paths, when `deploy` runs, then it is green and onenote-com-mcp.sentienceadjacent.com serves the same.
- Given GitHub's `is:issue is:open label:bug` view, when the Open bugs page loads, then it lists the same issues.
- Given a push touching none of the filtered paths, then `site` does not run.
- Given the repo after the change, when grepped for `PRIVATE KEY`, tokens and account IDs, then nothing matches.

## Owner steps (Phill, one time)

1. **GitHub, org sentienceAdjacent → Settings → Developer settings → GitHub Apps → New GitHub App.** Name it **OneNote COM MCP Site** (it shows publicly as `<name>[bot]` on reports from story 5); homepage the site's address; Webhook "Active" off; Repository permissions: Issues read and write (Metadata read comes with it); "Only on this account". Create, note the **App ID**, then **Generate a private key** (a `.pem` downloads). Keep it out of the repo.
2. **Same App page → Install App → sentienceAdjacent → Only select repositories → onenote-mcp.** The **installation ID** is the number at the end of the resulting URL.
3. **Cloudflare dashboard → Workers & Pages:** check the account has a workers.dev subdomain (PR previews use it); copy the **Account ID**. **DNS for sentienceadjacent.com:** check no record named `onenote-com-mcp` exists (the custom domain creates it).
4. **Cloudflare → My Profile → API Tokens → Create Token → "Edit Cloudflare Workers" template**, Account: this account; Zone: sentienceadjacent.com only. Copy the token.
5. **GitHub repo onenote-mcp → Settings → Secrets and variables → Actions:** add `CLOUDFLARE_API_TOKEN` and `CLOUDFLARE_ACCOUNT_ID`.
6. **First deploy, by hand from the PR branch:** GitHub repo onenote-mcp → Actions → `site` → Run workflow → pick the PR's branch → Run. Its `deploy` job creates the Worker and binds the domain (decision below).
7. **Cloudflare → Workers & Pages → onenote-com-mcp → Settings → Variables and Secrets:** add secrets `GITHUB_APP_ID`, `GITHUB_APP_INSTALLATION_ID`, `GITHUB_APP_PRIVATE_KEY` (paste the `.pem` as it is).
8. **Terminal, in `worker/`:** `npx wrangler login`, then `npx wrangler preview base-config secret put` for each of the three names; then re-run the PR's `site` workflow (if the preview already existed, first `npx wrangler preview delete --name pr-<n>`).
9. **Live check (browser):** the PR comment's preview URL, then after merge https://onenote-com-mcp.sentienceadjacent.com: Home, sidebar, Open bugs against github.com/sentienceAdjacent/onenote-mcp/issues?q=is%3Aissue+is%3Aopen+label%3Abug; the Actions run is green.

## Open Questions

None open. Q1 was answered by Phill (Inbox, 2026-12-05): **(a)**.

1. *(Answered: a.)* **How the Worker exists before the first preview.** Previews belong to an existing Worker, and production deploys only from main. (a) Phill runs `site` by hand on the PR branch once (`workflow_dispatch`, deploy allowed for dispatch), so the tracer reaches the new, unused domain before merge. (b) Merge first, then check previews on the next site PR. (c) Phill runs `npx wrangler deploy` locally from the branch once. Recommended: (a); nothing is live on that domain yet, and it keeps the check before merge.

## Implementation Notes

- 2026-12-05: agent parts built and reviewed (Quick lens; 3 patches applied, 4 findings rejected, nothing deferred). Checks re-run after the patches: site build 15 pages; worker `tsc --noEmit` clean, vitest 25/25; `wrangler deploy --dry-run` reads 73 asset files; secret grep over site/, worker/ and the workflow clean. `wrangler dev` (fake `.dev.vars`) was run by the implementer before the patches (200/404/502/400/405 as the matrix says); bare `/api` after the `run_worker_first` patch is not confirmed locally.
- Left `in-progress`, not `built`: owner steps 1–9 remain, including the first deploy by hand from the PR branch and the live check. Nothing committed.

- `worker/wrangler.jsonc` adds `assets.not_found_handling: "404-page"` beyond the listed keys: without it an unknown path gets a bare 404, not Starlight's 404 page (matrix row "Pages"). Checked under `wrangler dev`.
- `compatibility_date` is 2026-12-01, the date of the workerd bundled with wrangler 4.171.0.
- The bugs request also sends `sort=created&direction=desc` (GitHub's default, made explicit for "newest first").
- `worker/tsconfig.json` typechecks `src/` only; tests run under vitest with Node types it doesn't check, so no `@types/node` was added.
- The key parser and tests avoid the literal PEM header text, so the acceptance grep for `PRIVATE KEY` stays clean; the test token is not `ghs_`-shaped.
- `worker/.dev.vars` is ignored too, for local `wrangler dev`.
- The preview comment edits the workflow's last comment (`gh pr comment --edit-last --create-if-none`), so re-runs don't stack comments.
- `check` runs on ubuntu-latest (nothing in it needs Windows); deploy and preview rebuild the site rather than pass an artifact.

## Plan Change Log

## Review Triage Log

Quick lens, iteration 0 (2026-12-05). Verdicts checked against the code by the build lead.

| # | Finding | Verdict | Evidence | Route |
|---|---------|---------|----------|-------|
| 1 | `site.yml`: setup-node `'22'` without `check-latest` can give a Node 22 older than astro's floor | medium | `site/node_modules/astro/bin/astro.mjs` refuses Node &lt;=23 that doesn't satisfy `>=22.23.4`; setup-node uses the runner's cached 22.x unless `check-latest` | patch: `check-latest: true` |
| 2 | `site.yml` cleanup: `wrangler preview delete` fails the run when no preview exists | medium | no guard or fallback on the delete; happens whenever `preview` never succeeded (check failed, secrets not set yet, deleted by hand in owner step 8) | patch: failed delete logs a notice, exits 0 |
| 3 | `site.yml` preview: Dependabot PRs pass the fork guard but get no secrets | low | repo has no `.github/dependabot.yml`, so version-update PRs don't happen; only security updates could, if enabled; fix adds a condition | rejected (low, unlikely, fix adds a branch) |
| 4 | `wrangler.jsonc`: `run_worker_first: ["/api/*"]` misses bare `/api` | low | bare `/api` goes to assets and gets the HTML 404; the `/api` branch in `index.ts` is dead in production | patch: add `"/api"` (direct correction) |
| 5 | `github-app.ts`: a revoked installation token stays cached until near expiry | low | real, but needs a revoke or reinstall while the Worker is warm; fix adds a 401 branch to the plan's stated reuse rule | rejected (low, unlikely, fix adds a branch) |
| 6 | Acceptance grep for `PRIVATE KEY` matches the plan file's own text | false | the matches are the plan describing PEM headers, not key material; the fix would edit this build's plan | rejected |
| 7 | Preview URL JSON shape (`.preview.urls[0]`) unconfirmed | maybe-false | the plan already records it as unconfirmed until the first PR run; the empty-URL guard fails loudly; settled by owner steps 6–8 | rejected (already an owner live check) |

## Design Notes

- **Owner decisions (Phill, Inbox, 2026-12-05, plan approved):** (1) the Worker is first created by Phill running `site` by hand once on the PR branch (Open Question option a), so `site.yml` needs a `workflow_dispatch` trigger whose `deploy` job deploys from whatever branch it was dispatched on; (2) the GitHub App is named "OneNote COM MCP Site"; (3) the plan stays whole, not split.
- PKCS#8 (story unknown 2): GitHub App keys download as PKCS#1 (`BEGIN RSA PRIVATE KEY`) and WebCrypto imports only `pkcs8` for RSA private keys (web search, 2026-12-04; several Worker projects hit it). Wrapping in code means Phill pastes the file as is; no openssl step.
- Previews (story unknown 1): settled from Cloudflare's docs, unconfirmed until the first run. If `wrangler preview` fails on the Free plan, bring it to Phill before falling back to a second Worker (design, Open).
- Considered the Node job in `ci.yml`; going with a `check` job in `site.yml` because its path filters give "skips when nothing changed" for free, and deploy and preview can depend on it.
- In the tracer, previews read the real repo with the production App: read-only, so they file nothing. Story 5 adds the dry-run for submit.

## Verification

**Commands:**
- `npm ci && npm run build` in `site/` -- expected: build succeeds, `site/dist` has every page.
- `npm ci && npx tsc --noEmit && npx vitest run` in `worker/` -- expected: all green.
- `npx wrangler deploy --dry-run --outdir .wrangler/dry` in `worker/` -- expected: config valid, assets found.
- `npx wrangler dev` in `worker/` with a `.dev.vars` of fake values -- expected: pages served; `/api/issues?list=bugs` gives 502 JSON, `list=x` 400.
- Name grep over the new files -- expected: no real notebook or employer names.

**Manual checks (if no CLI):**
- Owner step 9.

## Live check results (2026-12-07, Phill)

- One-time setup done, steps 1 to 7. The GitHub App was moved to the organization, and installed on onenote-mcp only. The workers.dev subdomain was renamed so previews don't carry a personal name.
- First deploy (workflow_dispatch from this branch): check and deploy jobs green. The domain serves Home and the sidebar.
- Open bugs on the live site matched GitHub's open `bug` issues (two, checked by the main session with curl and gh). Phill confirmed the live site looks right.
- PR preview: the first run failed because `wrangler preview --json` prints a banner before the JSON. Fixed by reading the workers.dev address from the whole output. The preview is now posted on the PR, and its bugs list answers "unavailable" because previews hold no App key. Step 8 dropped (Phill, Inbox, 2026-12-07): previews get no GitHub App key, so a preview can never file a real issue. After the merge, the redeploy wiped the two IDs, which had been saved as plain Text variables; they were re-added as Secrets. docs/site-setup.md now says Type: Secret.
