---
title: 'Pin the plugin catalog as soon as a release is published'
type: 'chore'
ticket: '338'
created: '2026-12-10'
status: 'draft'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/plan-marketplace-repo-and-plugin-rename.md'
---

# Story #338: pin the plugin catalog as soon as a release is published

Phase 1: plan only. No workflow is changed by this commit.

## Intent

**Problem.** After every release a person runs `gh workflow run sync -R sentienceAdjacent/plugins`. Until they do, the server's update notice (AD-17) tells Claude Code users about a release that `/plugin marketplace update sentienceadjacent` doesn't offer yet. The daily cron is the only backstop, and it is unreliable (below).

**Done when.** Tagging a release moves the catalog pin within 10 minutes with nobody running anything, and a broken or expired token turns the release run red with the manual command in its message, without blocking or undoing the published release.

## What exists today (read this session, 2026-12-10)

- **This repo's release flow** (`.github/workflows/release.yml`): runs on `push` of a `v*` tag. Job `build` (windows, `contents: read`) checks the tag against `<Version>`, checks the commit is on `main`, builds, tests, packs and validates. Job `publish` (ubuntu, `contents: write`) refuses an existing release, then `gh release create` with `--prerelease` when the version has a `-` suffix, else `--latest`, then downloads and re-hashes what GitHub serves. Releases are created published, never as drafts. Top-level `permissions: {}`. No secrets are used today.
- **Release run time:** the last five release runs took 4 min 46 s to 5 min 48 s from start to finish (`gh run list -w release`, rc.2 to 1.0.0).
- **The catalog's sync** (`sentienceAdjacent/plugins`, `.github/workflows/sync.yml` and `scripts/sync.sh`, read from GitHub with `gh api`; the local clone is stale and still shows the old `onenote` row): triggers `workflow_dispatch` and `schedule: '17 6 * * *'`; `permissions: contents: write`; `concurrency: sync`, no cancel. For each row of `.github/sources.json` it lists the repo's non-draft releases, takes the newest `v<semver>` by semver **prereleases included**, at or above the row's `since`, moves the pin forward only, checks the zip against its `.sha256` (archive rows) or the tag's `plugin.json` (git-subdir rows), validates the catalog and commits to `main` with its own `GITHUB_TOKEN`. Idempotent: a run with nothing new prints "Nothing new to pin." A sync run takes 18 to 30 s.
- **Rows today:** `onenote-com-mcp` (archive, since `0.13.0-rc.1`) and `onenote-com-mcp-guide` (git-subdir `guide-plugin`, since `0.13.0-rc.2`). The last five sync commits each pin both to the same tag.
- **The cron is late by hours.** The two most recent scheduled sync runs started at 2026-12-08 18:32 UTC and 2026-12-09 21:06 UTC, against a 06:17 UTC schedule (`gh run list -R sentienceAdjacent/plugins`). Every recent pin came from a manual `workflow_dispatch`, each 3 to 5 minutes after the release run ended.
- **The binding design** (spine AD-15) says this repo holds "no token that writes to another repo", lists "a token in one repo that can write to another" under Prevents, and says the pin moves when the maintainer runs the sync by hand, with the daily run as backstop. The pull model's rationale is in `plan-marketplace-repo-and-plugin-rename.md`, Design Notes: no secret here can write to another repo, and the catalog alone decides what is published. AD-17's plugin `userAction` (`src/OneNoteMcp.Core/Updates/UpdateCheck.cs:212`) tells users the catalog "can take up to a day". README line 521 documents the manual step.
- **Prereleases after 1.0:** spine Deferred table, "Stable-only catalog channel": "Open. The catalog pins prereleases until 1.0. At 1.0, decide whether it moves to stable releases only." `v1.0.0` was published 2026-12-10 and `sync.sh` has not changed, so today the next `v1.0.1-rc.1` would be pinned for every user, by the cron alone, whatever this story does.

## Options compared

| | (a) `workflow_dispatch`, fine-grained PAT | (b) `repository_dispatch` | (c) GitHub App token | (d) catalog polls on a schedule |
|---|---|---|---|---|
| Secret here | one PAT | one PAT | App ID + private key | none |
| Permission it needs on the catalog | Actions: write (+ Metadata: read) | Contents: write (recalled, GitHub REST docs for `POST /repos/{owner}/{repo}/dispatches`) | Actions: write, via 1-hour installation tokens | n/a |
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
   - Step **Confirm the pin moved**: with the job's own `github.token` (the catalog is public, so no secret is needed to read it), poll `repos/$CATALOG/contents/.claude-plugin/marketplace.json` every 20 s for up to 8 minutes until `onenote-com-mcp`'s `source.url` contains `/releases/download/$TAG/` and `onenote-com-mcp-guide`'s `source.ref` equals `$TAG`. On timeout: `::error::` with a link to the catalog's Actions page. This is what makes the ticket's Verify line observable on every release rather than once. Known false alarm: two tags pushed within minutes of each other can finish out of order, and the older one's confirm step then times out because the pin is already newer; the error text says so. Accepted, since releases are minutes apart only by accident.
2. **Release workflow tests.** `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` already reads `release.yml`. Add tests that: `pin-catalog` needs `publish`; `secrets.CATALOG_SYNC_TOKEN` appears only inside `pin-catalog`; `pin-catalog` has `permissions: {}`; the dispatch target is `sentienceAdjacent/plugins` workflow `sync`.
3. **Update notice wording** (`src/OneNoteMcp.Core/Updates/UpdateCheck.cs:212` and the tests that pin its text): "The plugin catalog can take up to a day to list a new release, so if the update finds nothing yet, try again tomorrow" becomes "The plugin catalog usually lists a new release within a few minutes; if the update finds nothing yet, try again later." Check whether the contract snapshot or the guide quote this text, and update them with it.
4. **README** (release steps, line 521): replace "Then pin the catalog: run …" with: the release run's `pin-catalog` job starts the catalog's sync and checks the pin; if that job is red, read its message, run `gh workflow run sync -R sentienceAdjacent/plugins` by hand, and renew the token if it expired. Add the token renewal steps (the setup below) under the release section.
5. **Spine** (`architecture-onenote-mcp.md`):
   - AD-15 Prevents: "a token in one repo that can write to another" becomes "a token in one repo that can change another repo's content".
   - AD-15 Rule: "This repo holds no marketplace, and no token that writes to another repo" becomes "… and one cross-repo token, `CATALOG_SYNC_TOKEN`, that can only start the catalog's workflows (Actions: write on `sentienceAdjacent/plugins`), used only by the release workflow's `pin-catalog` job". "The pin moves when the maintainer runs …" becomes "The release workflow starts the catalog's sync after publishing and checks the pin moved; the manual `gh workflow run sync` is the fallback, the daily run a backstop."
   - AD-17 "Where to update": drop "up to a day … only by a manual sync or the daily run".
   - Deferred "Stable-only catalog channel": record open question 1's decision.
   - A spine change is a planning doc going final, so it gets the Fable final review (effort low, per the standing override) before merge.

## Changes in the plugins repo (not made by this lane; the main session or a ticket there)

- **Required:** none for the trigger itself. `sync.yml` already accepts `workflow_dispatch`, serialises runs, and is idempotent.
- **Recommended:** update `sync.yml`'s header comment ("This repo pulls: no other repo holds a token that can write here. Run it by hand after a release …") and the README's "How pins are updated" paragraph to say onenote-mcp's release workflow starts the sync with a token that can only start workflows here, and that the manual command is the fallback.
- **If open question 1 goes stable-only:** `sync.sh` skips releases with a pre-release part once a row's current pin is at or above `1.0.0` (or a `channel: "stable"` field per row in `sources.json`). This is needed whatever this story decides, because the cron would otherwise pin the next rc anyway. Separate ticket in that repo.

## Owner's one-time setup (fine-grained token)

1. On GitHub, open your avatar menu, **Settings**, **Developer settings**, **Personal access tokens**, **Fine-grained tokens**, then **Generate new token**.
2. **Token name:** `onenote-mcp release starts catalog sync`. **Resource owner:** `sentienceAdjacent` (the organisation, not your own account).
3. **Expiration:** a custom date one year out (the longest the form offers; recalled). Add a calendar reminder two weeks before that date.
4. **Repository access:** **Only select repositories**, then pick `sentienceAdjacent/plugins` and nothing else.
5. **Permissions**, under Repository permissions: **Actions: Read and write**. **Metadata: Read-only** is added by itself. Leave everything else at **No access**.
6. **Generate token** and copy it. If the organisation requires approval for fine-grained tokens, approve it under the organisation's **Settings**, **Personal access tokens**, **Pending requests**.
7. In a terminal: `gh secret set CATALOG_SYNC_TOKEN -R sentienceAdjacent/onenote-mcp`, paste the token when asked, press Enter. (A repository secret, not an environment one.)

**Renewing it:** open the token on the same page, choose **Regenerate token**, pick a new date, then repeat step 7. The release run warns 30 days ahead.

**Optional check after step 7:** `gh secret list -R sentienceAdjacent/onenote-mcp` shows `CATALOG_SYNC_TOKEN`. Nothing else needs to run until the next release.

## Verification

- **Unit:** `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`: green, including the new release.yml tests and the changed notice text.
- **Live (the ticket's Verify):** on the next release, push the tag and touch nothing else. Expect the release run green with `pin-catalog` green, and a `chore(sync): pin onenote-com-mcp vX, onenote-com-mcp-guide vX` commit in the catalog whose time is within 10 minutes of the tag push (compare `gh run list -w release` createdAt with `gh api repos/sentienceAdjacent/plugins/commits`). Expected about 6 minutes.
- **Failure path, before that release:** none can be triggered without a release, because the job runs only on a tag. The missing-secret and bad-token branches are checked by reading the step script in review, and once live if the token is ever absent. Open question 3 offers a way to test them without a release.

## Open questions

1. **Should an rc release pin the catalog?** `sync.sh` pins prereleases, and the spine's Deferred row says to decide at 1.0, which shipped today. If every user should get only stable releases from now on, the fix belongs in `sync.sh` (plugins repo), and `pin-catalog` should then run only when `needs.build.outputs.prerelease == 'false'`. Recommended: stable-only from 1.0 on; rc testers install from the release zip with `--plugin-dir`. Until decided, the plan runs `pin-catalog` for every release, matching `sync.sh`.
2. **Approve the AD-15 change** from "no cross-repo token" to "one token that can only start the catalog's workflows"? This reverses a recorded decision (pull model, rename plan Design Notes). Recommended: approve.
3. **Add a `workflow_dispatch` trigger with a `tag` input to a small separate workflow** (`pin-catalog.yml`, the same steps, reusable from `release.yml` via `workflow_call`) so the owner can test the token and the failure messages without a release, and re-run the pin by hand from this repo? Costs one extra file. Recommended: yes, as `workflow_call` + `workflow_dispatch` in one file.
4. **PAT or GitHub App?** The plan assumes a PAT tied to the owner's account. If the owner would rather not renew yearly, or expects more plugin repos, choose (c); only the token step of the job changes (`actions/create-github-app-token`, version to be checked at build time).
5. **The "release ends with the catalog sync" habit** (the main session's memory) retires once this ships; the main session updates it then.
