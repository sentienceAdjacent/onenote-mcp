---
title: 'Report form with Turnstile'
type: 'feature'
ticket: '5'
created: '2026-12-08'
status: 'built'
baseline_revision: '103be17ddb5365a0dd2c0bd8280ca8deda9bcf51'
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

**Problem:** The "Report a bug or request a feature" page is a stub, and the Worker has no `POST /api/submit`, so someone without a GitHub account can't report anything (design D5: The Worker, Pre-filled links, When things fail).

**Approach:** Add `GET /api/form` (is the form open, which Turnstile site key, dry run or not) and `POST /api/submit` (checks, Turnstile on the server, files through the GitHub App, writes entry 4's `report:<n>` record). Build the form page as a client component that reads pre-filled values after `#`, never sends by itself, and handles every submit row of "When things fail". Previews run in dry-run mode with Turnstile's published test keys and never call GitHub.

## Boundaries & Constraints

**Always:** GitHub App auth only (`token()` in `index.ts`). Fail closed: no Turnstile secret or site key, the off switch set, or (outside dry run) no App credentials means the form is paused. Dry run is set only in `previews.vars`; production config never sets it. Logs carry status codes and outcome words only: never user text, addresses, tokens or keys. The visitor's address is used only as a SHA-256 hash, for the rate limit and the duplicate rule, and is stored nowhere longer than 60 s. User text reaches pages through `textContent` only. Every `@` in user text gets a zero-width joiner after it; user text goes into the issue as quoted lines. Every KV, Cache API and rate-limiter failure degrades to "no check", never a 5xx. No secret, account ID, KV namespace ID or real person's name in any file; examples use made-up names.

**Never:** Sending automatically from a pre-filled link. Server-side trimming of over-long fields (the server refuses; the page trims and says so). Email, accounts or comments. Retrying a failed issue creation. Changes to the lists, report reader or `/api/release` beyond reuse. .NET server changes. Workflow changes.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Form state | `GET /api/form` | `{open, siteKey?, dryRun}`; `open:false` when paused or anything required is missing | never 5xx |
| Filed | valid fields + passing token, production | 201 `{number, issueUrl, reportUrl}`; issue labelled `from-site` + `bug`/`request`; KV `report:<n>` written | record write failure ignored |
| Dry run | same, preview | 200 `{dryRun:true, title, labels, body}`; no GitHub call, no record | none |
| Labels dropped | created issue lacks either label | added with `POST …/issues/<n>/labels` | failure logged by status; report still returned |
| Bad input | unknown kind, empty required field, field over cap, steps on a request, not JSON, body > 32 KB | 400 `{error:"invalid", field?}` (413 for size) | none |
| Wrong origin | `Origin` missing or not the site's own | 403 `{error:"forbidden"}` | none |
| Paused | off switch or missing config | 503 `{error:"paused"}`; page explains and links to GitHub's issue forms | none |
| Rate limited | binding says no for this address hash | 429 `{error:"too-many"}` | binding absent or failing: skip |
| Duplicate | same address hash + same kind/title/text within 60 s | 409 `{error:"duplicate"}` | Cache API absent or failing: skip |
| Check failed | siteverify `success:false`, wrong action or hostname (production) | 403 `{error:"check-failed"}`; page keeps text, says the check didn't pass, shows a new check | none |
| Check unreachable | siteverify fails or times out (10 s) | 502 `{error:"check-unavailable"}`; same page handling | log status |
| Not sent | GitHub fails after the check passed | 502 `{error:"not-sent"}`; page keeps text, says it wasn't sent, asks for a new check | log status; no retry |
| Pre-filled link | `#kind=…&title=…&body=…&steps=…&version=…&name=…` | fields filled; over-cap values cut with a visible note; unknown `kind` ignored; nothing sent until Send | none |
| Double click | Send pressed twice | button disabled while sending | none |

## Decisions (Phill, 2026-12-08, relayed by the build lead)

- Off switch: a Worker secret `REPORTS_PAUSED` set in the dashboard; any non-empty value pauses, deleting it reopens.
- The production test report is deleted by Phill after the check.
- If the first deploy rejects the rate-limiting binding, drop the binding and ship with Turnstile plus the duplicate rule.
- The builder's caps and the site key as a dashboard secret stand. Phill has created the widget and set `TURNSTILE_SITE_KEY` and `TURNSTILE_SECRET` as Worker secrets.

- Amended 2026-12-08 (Phill, after the security review): user text goes into the issue body as fenced code blocks, not quoted lines, so GitHub turns nothing in it into a mention or a reference; the title gets a zero-width joiner after every @, & and #.

</frozen-after-approval>

## Code Map

- `worker/src/index.ts` -- router, `json()`, `token()`, `logFailure()` (status-only rule). Add `/api/form` (GET) and `/api/submit` (POST, 405 otherwise) before the `/api` 404 catch-all.
- `worker/src/env.ts` -- add `TURNSTILE_SECRET?`, `TURNSTILE_SITE_KEY?`, `REPORTS_PAUSED?`, `SUBMIT_DRY_RUN?`, `SUBMIT_LIMITER?: RateLimit`.
- `worker/src/reports.ts` -- reuse `writeReportRecord(kv, n)` as is; the format is entry 4's.
- `worker/src/github-app.ts` -- reuse `githubFetch`, `githubHeaders`, `GitHubError`, `GITHUB_API`; `issues.ts` `repoPath`. Do not change auth.
- `worker/src/cache.ts` -- `defaultCache()` for the duplicate rule's Cache API.
- `worker/wrangler.jsonc` -- add `ratelimits: [{name:"SUBMIT_LIMITER", namespace_id:"1001", simple:{limit:3, period:60}}]`; `previews.vars` gains `SUBMIT_DRY_RUN:"true"`, `TURNSTILE_SITE_KEY:"1x00000000000000000000AA"`, `TURNSTILE_SECRET:"1x0000000000000000000000000000000AA"` (Turnstile's published always-pass test pair).
- `worker/test/worker.test.ts` -- fetch mocked with `vi.stubGlobal`; follow its style in a new `submit.test.ts`.
- `site/src/content/docs/send-a-report.md` -- stub; becomes `.mdx` with the form and the privacy note. `bugs.mdx`/`report.mdx` are the models; components in `site/src/components/` (`ReportStatus.astro` for fetch + `textContent` style).
- `site/src/content/docs/for-agents.md:112` -- says "paste it in"; becomes the pre-filled link format.
- `.github/ISSUE_TEMPLATE/bug.yml`, `request.yml` -- field names and wording the form matches.
- `docs/site-setup.md` -- last line promises the Turnstile steps.
- Facts (Context7 and web, 2026-12-08): siteverify is `POST https://challenges.cloudflare.com/turnstile/v0/siteverify` with `secret`, `response`, `remoteip`; tokens ≤ 2048 chars, valid 300 s, single use; test keys only accept the dummy token. Rate limiting binding: `ratelimits` in config (wrangler ≥ 4.36), period 10 or 60 s, per-location and permissive; free-plan availability is stated only by community and third-party sources, so the first deploy settles it. Turnstile free plan: 20 widgets, 10 hostnames each, no verification cap (Cloudflare plans page, via search).

## Tasks & Acceptance

**Execution:**
- [x] `worker/src/submit.ts` -- field rules and caps (title 120, text 5,000, steps 3,000, version 40, name 60, token 2,048), `neutraliseMentions`, `issueBody` (a line saying it came from the site form, then each field as quoted lines under a heading), `verifyTurnstile`, address hash, duplicate key, `formState(env)`, `submit(request, env)` in the matrix's order: method, paused, origin, size, parse, validate, rate limit, duplicate, Turnstile, dry run or file, labels check, record, duplicate mark.
- [x] `worker/src/index.ts`, `worker/src/env.ts`, `worker/wrangler.jsonc` -- routes and config per Code Map.
- [x] `worker/test/submit.test.ts` -- every matrix row; dry run never calls `api.github.com`; logs and responses never contain the field text, the address or the secret.
- [x] `site/src/components/ReportForm.astro` -- kind choice (steps only for bugs), fields with counters, `#` pre-fill, Turnstile with `render=explicit` and action `report`, Send disabled until a token and while sending, every result and error state of the matrix, success showing the GitHub link and the `/report/<n>` link to bookmark, dry-run result showing title, labels and body.
- [x] `site/src/content/docs/send-a-report.mdx` (replaces `.md`) -- the form; "This report is public" up front; the "This site and your data" note (what goes public, that Cloudflare runs the check, that the address is used only hashed for a minute, that pre-filled values stay in the browser until Send).
- [x] `site/src/content/docs/for-agents.md` -- the pre-filled link: fields, URL-encoding, that values stay after `#`, that the person sends it, no note content.
- [x] `docs/site-setup.md` -- Turnstile widget and secret steps, the off switch, the rate limiter check.

**Acceptance Criteria:**
- Given `npm test` and `npx tsc --noEmit` in `worker/`, and `npm run build` in `site/`, then all pass and `dist/send-a-report/index.html` exists.
- Given `npx wrangler deploy --dry-run`, then the config is valid with the rate-limiting binding.
- Given the repo after the change, when grepped for secrets, account or namespace IDs and real names, then only Turnstile's published test keys match.

## Implementation Notes

- `submit()` takes the token getter from `index.ts` (`{ token: () => token(env) }`), so App auth stays in one place.
- The address hash is an HMAC-SHA-256 keyed with `TURNSTILE_SECRET`, so a hash can't be reversed by trying every IPv4 address. Requests without `CF-Connecting-IP` skip the rate limit and the duplicate rule.
- The duplicate mark is set only after a real filing (not in dry run, not on not-sent), so a failed send can be retried at once.
- Field lengths are counted in UTF-16 code units on both sides (what `maxlength` counts). Required: kind, title, body, token.
- Credit renders as `### Credit` then `> Credit: <name>`.
- Checked 2026-12-08 against a local `wrangler dev` with the preview vars: `/api/form` open in dry run, the real siteverify accepted the test pair, and the page (Playwright) pre-filled from `#`, cut a 130-char title with a note, dropped steps on a request, and showed the dry-run result.

- 2026-12-08, push security review (relayed by the build lead): (1) the body is read chunk by chunk and cancelled past 32 KB, since Content-Length can be absent or wrong; (2) every user field goes into the issue body as a fenced code block whose fence is longer than any backtick run in it, so mentions, entities and references (#123, owner/repo#123, SHAs, issue URLs) stay inert; the title gets a zero-width joiner after every @, & and #. This replaces "quoted lines" in the frozen Always rule; the frozen text is left for Phill to amend.

## Plan Change Log

## Review Triage Log

Quick lens, iteration 0 (2026-12-08). Verdicts checked against the code by the build lead. Counts: high 0, medium 1, low 4, false 0, maybe-false 0.

| # | Finding | Verdict | Evidence | Route |
|---|---------|---------|----------|-------|
| 1 | `submit.ts` `verifyTurnstile` sent the raw address to siteverify as `remoteip`, against "address used only as a hash" and the page's privacy note | medium | `form.set('remoteip', address)` ran on every send | patch: `remoteip` dropped (optional per siteverify docs); test asserts it is absent |
| 2 | A 2xx from GitHub with an unreadable body or no `number` is reported as `not-sent`, so a resend files twice; the create call has no timeout of its own | low | real only if GitHub answers 2xx with a bad body; the fix adds a branch and a new response shape | rejected (low, unlikely, fix adds a branch) |
| 3 | The page's pre-fill cut can split a surrogate pair | low | `slice` counts UTF-16 units; needs an astral character exactly at a cap | rejected (low, unlikely, fix adds a guard) |
| 4 | After a successful send the `#` pre-fill stays, so a reload refills the form | low | `location.hash` was never cleared | patch: `history.replaceState` clears it on success |
| 5 | A dry-run result stays on screen beside a later send's error | low | `result.hidden` was never reset | patch: the earlier result is hidden when a send starts |

Checks after the patches: `npx vitest run` 175/175, `npx tsc --noEmit` clean, `npm run build` in `site/` succeeds, `npx wrangler deploy --dry-run` valid with `SUBMIT_LIMITER (3 requests/60s)`.

## Design Notes

- **Why `/api/form`:** one site build serves production and previews, so the site key and the paused state come from the Worker, not the page. The form page works with the Worker down by showing the GitHub link.
- **Off switch:** a Worker secret, not a Text variable: `site.yml` deploys replace Text variables, secrets survive (`docs/site-setup.md` step 8). Any value pauses; deleting it reopens.
- **Site key as a secret too**, so no account-specific value is committed; it is public once on the page.
- **Duplicate rule on the Cache API:** no daily write limit (KV has 1,000 writes a day, shared with the lists' stored copies). It works per data centre and only on the custom domain, which fits "best effort"; the disabled Send button covers the common case.
- **Production checks** `action === "report"` and `hostname` equal to the request's; dry run skips both, since the test keys return neither.
- **Issue shape (example, made-up):** title "Search misses a page called Trip plan"; body starts "_Sent from the site's report form. Sender not verified by GitHub._", then `### What happened` and `> …` lines; name shown as "Credit: Robin Example".

## Verification

**Commands:**
- `npm test` and `npx tsc --noEmit` in `worker/` -- all green.
- `npm run build` in `site/` -- succeeds; `dist/send-a-report/index.html` exists.
- `npx wrangler deploy --dry-run --outdir .wrangler/dry` in `worker/` -- valid.
- Secret/name grep over `site/src`, `worker`, `docs/site-setup.md` -- clean apart from the test keys.

**Manual checks (if no CLI):**
- Phill, once: create the Turnstile widget (Managed, hostname `onenote-com-mcp.sentienceadjacent.com`); add Worker secrets `TURNSTILE_SITE_KEY` and `TURNSTILE_SECRET` (Type: Secret), then Deploy.
- Preview: the form shows the test check; a send returns the dry-run result with labels `from-site` and `bug` (or `request`); nothing appears on GitHub.
- Production after merge: one real test report arrives labelled `from-site` plus its kind, from the App's bot, and opens on its `/report/<n>` page; a second identical send within a minute is refused.
- A pre-filled link (made-up values) opens the form filled, with a note on any cut field, and sends nothing until Send.
- The first deploy shows whether the rate-limiting binding is accepted; if not, drop it (Decisions).

## Production check, 2026-12-08 (Phill)

- A real test report sent from the live form was filed as a GitHub issue with the labels `from-site` and `bug`.
- A second identical send right after was refused as a duplicate.
- Phill: "worked, looks good". The test issue was then deleted.
