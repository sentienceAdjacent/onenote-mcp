---
title: 'Pin the plugin catalog as soon as a release is published'
type: 'chore'
ticket: '338'
created: '2026-12-10'
status: 'built'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/plan-marketplace-repo-and-plugin-rename.md'
---

# Story #338: pin the plugin catalog as soon as a release is published

Phase 1 wrote this plan; Phill approved it on 2026-12-10 (via the team lead), with the decisions below. Phase 2 built it.

## Intent

**Problem.** After every release a person runs `gh workflow run sync -R sentienceAdjacent/plugins`. Until they do, the server's update notice (AD-22) tells Claude Code users about a release that `/plugin marketplace update sentienceadjacent` doesn't offer yet. The daily cron is the only backstop, and it is unreliable (below).

**Done when.** Tagging a release moves the catalog pin within 10 minutes with nobody running anything, and a broken or expired token turns the release run red with the manual command in its message, without blocking or undoing the published release.

## What exists today (read this session, 2026-12-10)

- **This repo's release flow** (`.github/workflows/release.yml`): runs on `push` of a `v*` tag. Job `build` (windows, `contents: read`) checks the tag against `<Version>`, checks the commit is on `main`, builds, tests, packs and validates. Job `publish` (ubuntu, `contents: write`) refuses an existing release, then `gh release create` with `--prerelease` when the version has a `-` suffix, else `--latest`, then downloads and re-hashes what GitHub serves. Releases are created published, never as drafts. Top-level `permissions: {}`. No secrets are used today.
- **Release run time:** the last five release runs took 4 min 46 s to 5 min 48 s from start to finish (`gh run list -w release`, rc.2 to 1.0.0).
- **The catalog's sync** (`sentienceAdjacent/plugins`, `.github/workflows/sync.yml` and `scripts/sync.sh`, read from GitHub with `gh api`; the local clone is stale and still shows the old `onenote` row): triggers `workflow_dispatch` and `schedule: '17 6 * * *'`; `permissions: contents: write`; `concurrency: sync`, no cancel. For each row of `.github/sources.json` it lists the repo's non-draft releases, takes the newest `v<semver>` by semver **prereleases included**, at or above the row's `since`, moves the pin forward only, checks the zip against its `.sha256` (archive rows) or the tag's `plugin.json` (git-subdir rows), validates the catalog and commits to `main` with its own `GITHUB_TOKEN`. Idempotent: a run with nothing new prints "Nothing new to pin." A sync run takes 18 to 30 s.
- **Rows today:** `onenote-com-mcp` (archive, since `0.13.0-rc.1`) and `onenote-com-mcp-guide` (git-subdir `guide-plugin`, since `0.13.0-rc.2`). The last five sync commits each pin both to the same tag.
- **The cron is late by hours.** The two most recent scheduled sync runs started at 2026-12-08 18:32 UTC and 2026-12-09 21:06 UTC, against a 06:17 UTC schedule (`gh run list -R sentienceAdjacent/plugins`). Every recent pin came from a manual `workflow_dispatch`, each 3 to 5 minutes after the release run ended.
- **The binding design** (spine AD-15) says this repo holds "no token that writes to another repo", lists "a token in one repo that can write to another" under Prevents, and says the pin moves when the maintainer runs the sync by hand, with the daily run as backstop. The pull model's rationale is in `plan-marketplace-repo-and-plugin-rename.md`, Design Notes: no secret here can write to another repo, and the catalog alone decides what is published. AD-22's plugin `userAction` (`src/OneNoteMcp.Core/Updates/UpdateCheck.cs:212`) tells users the catalog "can take up to a day". README line 521 documents the manual step.
- **Prereleases after 1.0:** spine Deferred table, "Stable-only catalog channel": "Open. The catalog pins prereleases until 1.0. At 1.0, decide whether it moves to stable releases only." `v1.0.0` was published 2026-12-10 and `sync.sh` has not changed, so today the next `v1.0.1-rc.1` would be pinned for every user, by the cron alone, whatever this story does.

## Options compared

| | (a) `workflow_dispatch`, fine-grained PAT | (b) `repository_dispatch` | (c) GitHub App token | (d) catalog polls on a schedule |
|---|---|---|---|---|
| Secret here | one PAT | one PAT | App ID + private key | none |
| Permission it needs on the catalog | Actions: write (+ Metadata: read) (verified by Fable review, https://docs.github.com/en/rest/authentication/permissions-required-for-fine-grained-personal-access-tokens) | Contents: write (verified, same page, `POST /repos/{owner}/{repo}/dispatches`) | Actions: write, via 1-hour installation tokens | n/a |
| Can it change catalog content? | No. It can start, re-run, cancel and delete workflow runs, and enable or disable workflows (recalled). The sync still decides the pin from releases and hashes | Yes: Contents: write can push to `main` | No | No |
| Expiry and rotation | Expires (up to a year, or none if the org allows; recalled). Regenerate yearly, one `gh secret set` | same as (a) | The key never expires; rotate by hand if leaked | none |
| Owner setup | 7 short steps | same as (a) | ~10 steps: create an org app, set permissions, install it on one repo, generate a key, two secrets | one cron line |
| Meets 10 minutes | Yes: ~6 min (5 min release + ~30 s sync) | Yes | Yes | No: cron runs were 12 to 15 hours late here; GitHub also pauses public-repo crons after 60 days without activity |
| Failure visibility | the dispatch step's HTTP status shows in the release run | same | same, plus a key or install failure | a late or paused cron fails silently |

**Recommendation: (a).** It is what the ticket asks for, it keeps the catalog in charge of what is pinned (the token can only start a run that re-derives the pin from public releases and their hashes), and it is the simplest for one owner. (b) is rejected outright: its token could write the catalog, which is exactly what AD-15 prevents. (c) is the better choice if more repos start publishing to this catalog or if a yearly renewal is unwelcome; the job below is written so switching to it later changes only how `GH_TOKEN` is obtained. (d) cannot meet the 10-minute target on the evidence above; the daily cron stays as a backstop only.

**The strongest case against (a):** it reverses a deliberate design decision (pull-only, no cross-repo secret), and it adds a secret that expires on a date nobody will remember. The answers: the token grants no write to catalog content, so AD-15's Prevents bullet still holds in substance once it is reworded from "a token that can write" to "a token that can change the catalog"; and the release run warns 30 days before expiry and fails red after it, with the manual fallback printed, so expiry is loud, never silent. A leaked token lets someone start, cancel or disable the sync and delete its run logs: a nuisance that stalls pins, not a way to ship a bad pin.

## Changes in this repo (Phase 2)

1. **`.github/workflows/release.yml`: a third job, `pin-catalog`.**
   - `needs: [build, publish]`, `runs-on: ubuntu-latest`, `permissions: {}` plus `contents: read` only if a step reads this repo (none does). `timeout-minutes: 15`.
   - Runs only after `publish` succeeded, so a failure here never blocks or rolls back the release: the release already exists. The run as a whole turns red, which GitHub reports to whoever pushed the tag (default Actions notifications; recalled).
   - Condition: see open question 1. The default plan runs it for every release, prereleases included, matching what `sync.sh` pins today.
   - Env: `TAG` from `github.ref_name`; `CATALOG` = `sentienceAdjacent/plugins`. The secret is read only in this job, as `GH_TOKEN: ${{ secrets.CATALOG_SYNC_TOKEN }}` on the dispatch steps only, never in `build` or `publish`.
   - Step **Check the token is set**: if `CATALOG_SYNC_TOKEN` is empty, print `::error::` "CATALOG_SYNC_TOKEN is not set: the catalog was not pinned. Run gh workflow run sync -R sentienceAdjacent/plugins" and the same to `$GITHUB_STEP_SUMMARY`, then exit 1.
   - Step **Warn before the token expires**: `gh api -i repos/$CATALOG` and read the `github-authentication-token-expiration` response header (recalled header name: confirm it during the build with a real token, and drop the step if GitHub doesn't send it for fine-grained tokens). Under 30 days left: `::warning::` with the date and "renew it (see the release steps in the README)". Never fails the job.
   - Step **Start the catalog's sync**: `gh workflow run sync -R "$CATALOG" --ref main`. On a non-zero exit: `::error::` naming the likely cause (401: expired or revoked; 403: missing Actions: write; 404: wrong repo or not granted to this token) plus the manual command, and the same to the step summary; exit 1. No retry (one attempt; the manual command is the retry).
   - Step **Confirm the pin moved**: with the job's own `github.token` (the catalog is public, so no secret is needed to read it), poll `repos/$CATALOG/contents/.claude-plugin/marketplace.json` every 20 s for up to 8 minutes until both pins are at or above `$TAG` (superseded by Fable finding 2, which also removes the out-of-order false alarm the first draft accepted). On timeout: `::error::` with a link to the catalog's Actions page. This is what makes the ticket's Verify line observable on every release rather than once.
2. **Release workflow tests.** `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` already reads `release.yml`. Add tests that: `pin-catalog` needs `publish`; `secrets.CATALOG_SYNC_TOKEN` appears only inside `pin-catalog`; `pin-catalog` has `permissions: {}`; the dispatch target is `sentienceAdjacent/plugins` workflow `sync`.
3. **Update notice wording** (`src/OneNoteMcp.Core/Updates/UpdateCheck.cs:212` and the tests that pin its text): "The plugin catalog can take up to a day to list a new release, so if the update finds nothing yet, try again tomorrow" becomes "The plugin catalog usually lists a new release within a few minutes; if the update finds nothing yet, try again later." Check whether the contract snapshot or the guide quote this text, and update them with it.
4. **README** (release steps, line 521): replace "Then pin the catalog: run …" with: the release run's `pin-catalog` job starts the catalog's sync and checks the pin; if that job is red, read its message, run `gh workflow run sync -R sentienceAdjacent/plugins` by hand, and renew the token if it expired. Add the token renewal steps (the setup below) under the release section.
5. **Spine** (`architecture-onenote-mcp.md`):
   - AD-15 Prevents: "a token in one repo that can write to another" becomes "a token in one repo that can change another repo's content".
   - AD-15 Rule: "This repo holds no marketplace, and no token that writes to another repo" becomes "… and one cross-repo token, `CATALOG_SYNC_TOKEN`, that can only start the catalog's workflows (Actions: write on `sentienceAdjacent/plugins`), used only by the release workflow's `pin-catalog` job". "The pin moves when the maintainer runs …" becomes "The release workflow starts the catalog's sync after publishing and checks the pin moved; the manual `gh workflow run sync` is the fallback, the daily run a backstop."
   - AD-22 "Where to update": drop "up to a day … only by a manual sync or the daily run".
   - Deferred "Stable-only catalog channel": record open question 1's decision.
   - A spine change is a planning doc going final, so it gets the Fable final review (effort low, per the standing override) before merge.

## Changes in the plugins repo (not made by this lane; the main session or a ticket there)

- **Required:** none for the trigger itself. `sync.yml` already accepts `workflow_dispatch`, serialises runs, and is idempotent.
- **Recommended:** update `sync.yml`'s header comment ("This repo pulls: no other repo holds a token that can write here. Run it by hand after a release …") and the README's "How pins are updated" paragraph to say onenote-mcp's release workflow starts the sync with a token that can only start workflows here, and that the manual command is the fallback.
- **If open question 1 goes stable-only:** `sync.sh` skips releases with a pre-release part once a row's current pin is at or above `1.0.0` (or a `channel: "stable"` field per row in `sources.json`). This is needed whatever this story decides, because the cron would otherwise pin the next rc anyway. Separate ticket in that repo.

## Owner's one-time setup (fine-grained token)

As built, the steps are in the README, section "Catalog token", in GitHub's field order (Fable finding 5). In short: a fine-grained token named `onenote-mcp release starts catalog sync`, one year's expiry with a calendar reminder, resource owner `sentienceAdjacent`, only `sentienceAdjacent/plugins`, Actions: read and write (Metadata: read-only comes by itself), then `gh secret set CATALOG_SYNC_TOKEN -R sentienceAdjacent/onenote-mcp`, then `gh workflow run pin-catalog -R sentienceAdjacent/onenote-mcp -f tag=v1.0.0` to try it. Renew with **Regenerate token** and the same `gh secret set`.

## Verification

- **Unit:** `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`: green, including the new release.yml tests and the changed notice text.
- **Live (the ticket's Verify):** on the next release, push the tag and touch nothing else. Expect the release run green with `pin-catalog` green, and a `chore(sync): pin onenote-com-mcp vX, onenote-com-mcp-guide vX` commit in the catalog whose time is within 10 minutes of the tag push (compare `gh run list -w release` createdAt with `gh api repos/sentienceAdjacent/plugins/commits`). Expected about 6 minutes.
- **Failure paths, without a release:** run `gh workflow run pin-catalog -R sentienceAdjacent/onenote-mcp -f tag=v1.0.0` before the secret is set (expect red: "CATALOG_SYNC_TOKEN is not set"), with a stable tag that has no release such as `v9.9.9` (expect the 8-minute timeout error), and after setting it with `v1.0.0` (expect green). An rc tag is refused at once.

## Open questions

1. **Should an rc release pin the catalog?** `sync.sh` pins prereleases, and the spine's Deferred row says to decide at 1.0, which shipped today. If every user should get only stable releases from now on, the fix belongs in `sync.sh` (plugins repo), and `pin-catalog` should then run only when `needs.build.outputs.prerelease == 'false'`. Recommended: stable-only from 1.0 on; rc testers install from the release zip with `--plugin-dir`. Until decided, the plan runs `pin-catalog` for every release, matching `sync.sh`.
2. **Approve the AD-15 change** from "no cross-repo token" to "one token that can only start the catalog's workflows"? This reverses a recorded decision (pull model, rename plan Design Notes). Recommended: approve.
3. **Add a `workflow_dispatch` trigger with a `tag` input to a small separate workflow** (`pin-catalog.yml`, the same steps, reusable from `release.yml` via `workflow_call`) so the owner can test the token and the failure messages without a release, and re-run the pin by hand from this repo? Costs one extra file. Recommended: yes, as `workflow_call` + `workflow_dispatch` in one file.
4. **PAT or GitHub App?** The plan assumes a PAT tied to the owner's account. If the owner would rather not renew yearly, or expects more plugin repos, choose (c); only the token step of the job changes (`actions/create-github-app-token`, version to be checked at build time).
5. **The "release ends with the catalog sync" habit** (the main session's memory) retires once this ships; the main session updates it then.


## Decisions (Phill, 2026-12-10, via the team lead)

- **Option (a)**, a fine-grained personal access token, not a GitHub App.
- **Stable releases only.** `pin-catalog` runs only when `needs.build.outputs.prerelease == 'false'`, and the catalog's `sync.sh` stops pinning prereleases (plugins repo, branch `chore/stable-only-pins`). This settles the spine's Deferred row "Stable-only catalog channel" (open question 1).
- **Spine amendment approved** (open question 2), worded per Fable finding 3.
- **Reusable `pin-catalog.yml`** (`workflow_call` + `workflow_dispatch`) is part of the build (open question 3, Fable finding 7).

## Fable review findings, all accepted and folded in

1. The expiry warning never fails the job: it runs after the dispatch, with `continue-on-error: true`, and treats a 401, a missing header or an unreadable date as a notice at most.
2. The confirm step passes once both pins are **at or above** the tag by semver, not only equal, since `sync.sh` only moves a pin forward. This also removes the out-of-order false alarm noted in the first draft. A pin that isn't `v<semver>` (a hand pin such as a branch) never counts as reached.
3. AD-15 says what Actions: write allows: start, cancel, re-run, enable and disable the catalog's workflows, and delete run logs. It no longer says "can only start".
4. The stable-only decision is recorded at AD-15's pin rule ("It included prereleases until 1.0; from 1.0 it pins stable releases only") and in the Deferred row.
5. Owner setup steps follow GitHub's field order (Token name, Expiration, Description, Resource owner, Repository access, Permissions). GitHub allows a longer expiry or none unless the organisation's policy limits it (an organisation's default maximum is 366 days); we still recommend one year. A request from an organisation owner is approved by itself.
6. The confirm step reads the public catalog with the job's own token (`permissions: {}`), and falls back to an anonymous read if that fails. Verified 2026-12-10: an anonymous `curl -H "Accept: application/vnd.github.raw" https://api.github.com/repos/sentienceAdjacent/plugins/contents/.claude-plugin/marketplace.json` returns the catalog. Inferred, not run: that a `permissions: {}` GITHUB_TOKEN may read another public repo; the anonymous fallback covers it if not (60 requests an hour per IP; the step makes at most 24).
7. `pin-catalog.yml` is reusable and runnable by hand, so the token and the failure messages can be tried without a release.
8. `release.yml`'s header comments (which said the catalog pins from its own sync alone) are rewritten.
9. The two permission cells in the options table are marked verified, with GitHub's page as source.

## As built (Phase 2)

- `.github/workflows/pin-catalog.yml` (new): `workflow_call` (input `tag`, optional secret `CATALOG_SYNC_TOKEN`) and `workflow_dispatch` (input `tag`); `permissions: {}` at workflow and job level; the tag reaches the shell only through `env`. Steps: check the tag is `v<major>.<minor>.<patch>` (stable only); check the token is set; start the sync (`gh workflow run sync -R "$CATALOG" --ref main`, one attempt, the error names 401/403/404 causes and the manual command, also in the step summary); warn before the token expires (`github-authentication-token-expiration` header, recalled name; never fails); confirm both pins at or above the tag, every 20 s for 8 minutes.
- `.github/workflows/release.yml`: header comments; job `pin-catalog` (`needs: [build, publish]`, `if: needs.build.outputs.prerelease == 'false'`, `permissions: {}`, `uses: ./.github/workflows/pin-catalog.yml`, the secret passed explicitly).
- `tests/OneNoteMcp.Tests/PluginPackagingTests.cs`: three tests (the job runs after publish for stable releases only; the secret appears only in `pin-catalog`; `pin-catalog.yml` has both triggers, no permissions, the tag via env only, the dispatch command, the step order, and a never-failing expiry step).
- `UpdateCheck.cs` notice: "usually lists a new release within a few minutes … try again later"; `UpdateCheckTests` updated. No contract snapshot, guide or site page quoted the old text (grep).
- README: release steps and a "Catalog token" section with the setup and renewal steps.
- Spine AD-15, AD-22 Where to update, Deferred; `.memlog.md` entry.
- Checked locally (2026-12-10, read-only): the confirm step's script against the live catalog (v1.0.0 and v0.14.0 pass at once; v1.0.1 and v2.0.0 time out with the error) and its semver check (rc below its release, `v1.10.0` above `v1.9.3`, an empty or `main` pin never reached); the tag check refuses `v1.0.1-rc.1`, `1.0.0`, `v01.0.0` and `v1.0.0;rm`; the expiry step exits 0 with no token and with a bogus one. Not checked locally: the workflow YAML with a linter (actionlint wasn't installed and installing it was declined), and the real dispatch, which needs the token.

## Review fixes (Fable review of the build; Phill picked 1-6, 2026-12-10)

1. A refused dispatch reads the catalog sync workflow's `state` with the same token (failure tolerated); `disabled_inactivity` or `disabled_manually` gives "the catalog's sync workflow is disabled: re-enable it (Actions tab > sync > Enable workflow), then run the manual command" instead of blaming the token.
2. gh's errors are matched as `HTTP 401`, `HTTP 403`, `HTTP 404`, not bare digits. Verified 2026-12-10: gh prints `HTTP 401: Bad credentials` for a bad token and `Not Found (HTTP 404)` for a missing repo. The dispatch step's classification was run locally with a stub `gh` for 401, 403, 404, both disabled states, an active workflow with a 403, and an unknown error.
3. The spine and README say the expiry warning comes from any release or manual run within 30 days of expiry; the calendar reminder is the real guard.
4. Under the plugin the update notice counts stable releases only at any version (`UpdateCheck.Newest`: `allowPrerelease = !plugin && current < 1.0.0`), with tests; AD-22 and the README's update-check paragraph updated.
5. "Stable-only from 1.0" now reads "from 2026-12-10, when the pin was at 1.0.0; `sync.sh` skips prereleases regardless of version" (spine AD-15 and Deferred, `pin-catalog.yml` header).
6. Plugins `scripts/sync.sh`: the older-release log line says "newest stable release".
