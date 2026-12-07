---
title: 'The server says when a newer version is out'
type: 'feature'
ticket: '279'
created: '2026-12-07'
status: 'built'
baseline_revision: 'f7aa7bf29d084de97a363a17fa0f7db346fd1abd'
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

**Problem:** Desktop-extension and manual users update by hand, so without a notice they stay on old versions (GitHub #279).

**Approach:** A background check asks GitHub's public releases API for the newest release of `sentienceAdjacent/onenote-mcp` (prereleases while the running version is below 1.0); when one is newer, the next successful tool result carries one AD-9 warning, at most once a day. A setting `updateCheck` turns it off. On by default (Phill, Inbox, 2026-12-07).

## Boundaries & Constraints

**Always:** the check runs off the tool-call path (a hosted background service), with a 10 s timeout, and any failure is silent (logged only, AD-13); a tool call only reads in-memory state. The request carries no notebook data, no ID and no user data: `GET https://api.github.com/repos/sentienceAdjacent/onenote-mcp/releases?per_page=20`, `User-Agent: OneNoteMcp`, `Accept: application/vnd.github+json`, no token. Setting off: no request at all. Tests make no real network call (a fake releases source and a fake HTTP handler). The setting follows `keepColoursInDarkMode`'s pattern: settings.json key, an environment variable that wins when `true`/`false`, a plugin `userConfig` option with no default, an `.mcpb` `user_config` switch with `default: true`.

**Never:** auto-update or download anything; retry a failed check before its next scheduled time; block, delay or fail a tool call; a new shared file; a new error code; a notice on an error envelope.

## I/O & Edge-Case Matrix

| Scenario | State | Expected |
|---|---|---|
| Newer release | running 0.13.0-rc.1, newest v0.14.0-rc.1 | first success carries `updateAvailable`; later ones that day don't; again after 24 h if still newer |
| Same or older | newest v0.12.0-rc.1 | no warning |
| Stable vs rc | running 0.13.0-rc.1, newest v0.13.0 | warning (0.13.0 > 0.13.0-rc.1) |
| Prerelease after 1.0 | running 1.0.0, newest v1.1.0-rc.1 (prerelease) | ignored; only non-prerelease counts |
| Draft or bad tag | `draft: true`, tag `latest` | skipped |
| Setting off | file `updateCheck: false` or env `false` | the source is never called; no warning |
| Network down / hang | source throws or never answers | check ends at 10 s, logged; tool calls unaffected |
| Rate limited / HTTP error | 403, 429, 5xx | failure, logged with status code; next try next day |
| Plugin | `ONENOTE_MCP_PLUGIN=1` | userAction names `/plugin marketplace update sentienceadjacent` |
| Other clients | no plugin variable | userAction gives the release page `https://github.com/sentienceAdjacent/onenote-mcp/releases/tag/<tag>` |
| Invalid env value | `ONENOTE_MCP_UPDATE_CHECK=yes` | ignored (file or default), startup log names the variable |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Settings/SettingsStore.cs` -- `ReadKeepColoursInDarkMode` :398 and `ApplyEnvironment` :161 are the pattern; add `ReadUpdateCheck`, `UpdateCheckVariable = "ONENOTE_MCP_UPDATE_CHECK"`; `EnvironmentWarning` must report either variable (join both). Fix comment :14 (two env exceptions now). Snapshot built :264, :281.
- `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs` -- ctor :172 gets `bool updateCheck = true` (last, optional); property `UpdateCheck { get; internal set; }`.
- New `src/OneNoteMcp.Core/Updates/` -- `IReleaseSource` (`Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken)`), `ReleaseInfo(string Tag, bool Prerelease, bool Draft)`, `ReleaseVersion` (parse `v?MAJOR.MINOR.PATCH[-pre]`, semver precedence), `GitHubReleases.Parse(string json)` (pure), `UpdateCheck` (CheckAsync with timeout, TakeNotice with the 24 h gate; TimeProvider; thread-safe).
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- add `UpdateAvailable = "updateAvailable"`.
- New `src/OneNoteMcp.Server/Updates/GitHubReleaseSource.cs` (HttpClient over an injectable handler; response capped at 1 MB) and `UpdateCheckService` (BackgroundService: check at start, then every 24 h; never throws).
- `src/OneNoteMcp.Server/ToolRunner.cs` -- optional `UpdateCheck?` ctor arg; after the asker rewrite and before `delivery.Deliver`, append `TakeNotice()` to a success's warnings.
- `src/OneNoteMcp.Server/ServerSetup.cs` -- register `UpdateCheck` (current `Version`, plugin flag via `GuideSkill.PluginVariable`, `SettingsStore.Read`) and pass it to ToolRunner; new `AddUpdateCheck()` registers the hosted service. `Program.cs` calls `AddUpdateCheck()` beside `AddJournalPruning()`, so test hosts never call out.
- `src/OneNoteMcp.Server/Logging/StartupLog.cs` :19 -- unchanged if the warning string carries both.
- `plugin/.claude-plugin/plugin.json`, `plugin/.mcp.json`, `mcpb/manifest.json` -- `update_check` option and env entry.
- Tests: `SettingsStoreTests.cs` (keepColours cases ~:149-206), `PluginPackagingTests.cs` :90-110 (env name list), `McpbPackagingTests.cs` :54-66 (env name list), new `UpdateCheckTests.cs`, `GitHubReleaseSourceTests.cs`, a ToolRunner test.
- Docs: `README.md` settings table :431 and a "Checking for updates" paragraph near :452 (what is sent, how to turn off); `plugin/skills/guide/SKILL.md` Errors and warnings :235 (`updateAvailable`: tell the user once).
- Spine: new AD-22 Network use; AD-9 warning; AD-10 shape and env variable; AD-14 addition in 0.13; Conventions Config row; Structural Seed edge. Memlog entry. Memlog's first constraint says "offline, no auth".

## Tasks & Acceptance

**Execution:**
- [x] Settings -- `updateCheck` key + env variable + tests (matrix rows "Setting off", "Invalid env").
- [x] Core `Updates/` -- version compare, parse, `UpdateCheck` + tests for every matrix row with a fake source and a fake TimeProvider.
- [x] Server -- `GitHubReleaseSource` (fake handler test: URL, headers, no Authorization, status → failure), `UpdateCheckService`, ToolRunner hook (test: a hanging source leaves RunAsync fast; the warning shows once).
- [x] Manifests + packaging tests.
- [x] README, SKILL.md.
- [x] Spine amendment + memlog.

**Acceptance Criteria:**
- Given a fake newer release, when two tool calls succeed the same day, then only the first carries `updateAvailable`.
- Given the setting off, when the check runs, then the fake source records zero calls.
- Given a source that never answers, when a tool runs, then it returns without waiting on the check.

## Design Notes

Phill's decisions (Inbox, 2026-12-07, after the Fable review of AD-22); first made as provisional choices in the non-hitl build:
1. "Once a day" is per server process, kept in memory: each process checks once at start and every 24 h, and shows the notice once per 24 h. No shared file, so nothing new for AD-10 or `uninstall --purge`. Cost: every new session makes one request (60 unauthenticated requests an hour per IP is GitHub's limit, recalled).
2. A failure waits for that process's next scheduled check (24 h), which also respects the rate limit; no special Retry-After handling. The wait lasts only within one process: a newly started process checks at its start.
3. `User-Agent: OneNoteMcp` without the version: GitHub needs a User-Agent, and the version adds nothing the check needs.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Review Triage Log

### Pass 1 (quick lens, 2026-12-07): medium 3, low 4, false 0

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | An invalid or newer-schema settings.json turns the check back on, even with `updateCheck: false` in it | medium | patch | `SettingsStore` returns defaults for an unusable file, so `UpdateCheck` is true (test `UpdateCheck_NotABoolean_MakesTheFileInvalid` asserts it); breaks the matrix row "Setting off". Fix: an unusable file reads as off (fail closed); the variable still wins. |
| 2 | Turning the setting off mid-session doesn't stop a notice already found | medium | patch | `TakeNotice` never reads `enabled()`; the found tag stays until the next `CheckAsync` (up to 24 h). Fix: `TakeNotice` re-reads the setting when a notice is pending. |
| 3 | A running 1.0.0-rc.N ignores newer 1.0.0 candidates | medium | patch | `Newest` uses `current.Major < 1`; 1.0.0-rc.1 is below 1.0.0 by semver, and v1.0.0 is the next line. Fix: compare against 1.0.0. |
| 4 | Leading zeros make `Equals` and `GetHashCode` disagree | low | patch | `TryNumber` accepts `01`; `rc.01` equals `rc.1` but hashes differently. Fix: reject leading zeros as semver does. |
| 5 | Plugin notice can arrive before the catalog pins the release | low | patch | AD-15: the pin moves by a manual sync or a daily run. Fix: the userAction says the catalog can take up to a day; AD-22 notes it. |
| 6 | Spine amendment has no Fable review record | low | patch | The main session runs the Fable review (task); the memlog gets the "pending (main session)" line #275 had. |
| 7 | `using` out of order in ServerSetup.cs | low | patch | Line 27, after the OneNoteMcp usings. |
