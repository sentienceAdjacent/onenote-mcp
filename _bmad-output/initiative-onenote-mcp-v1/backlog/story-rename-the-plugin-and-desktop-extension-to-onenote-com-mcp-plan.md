---
title: 'Rename the plugin and desktop extension to onenote-com-mcp'
type: 'refactor'
ticket: '74'
created: '2026-12-06'
status: 'built'
baseline_revision: '21ddd1445f639de75591d3224fb604d02e164e5e'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/plan-marketplace-repo-and-plugin-rename.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The plugin and the desktop extension are both named `onenote`, which can clash with other OneNote plugins, skills and tools (Phill, Inbox, 2026-12-06; GitHub #275).

**Approach:** Before 1.0, rename both to `onenote-com-mcp`, keep the server key `desktop` (tools become `mcp__plugin_onenote-com-mcp_desktop__<tool>`), and rename `permanently_delete_hierarchy_object` to `permanently_delete_object` so every prefixed tool name fits 64 characters. A test derives the prefix from the manifests and checks every tool against the limit.

## Boundaries & Constraints

**Always:**
- One rename, everywhere current: manifests, guide, server prose, tests, scripts, workflows, README, spine. Planning history (plans, findings, epics, memlog entries before this one) stays as written.
- The prefix is derived, not hand-kept: tests build it from `plugin.json`'s `name` and `.mcp.json`'s single server key, and check `GuideSkill.PluginToolPrefix` and the packaging test's own literal against it.
- Every tool in the contract snapshot (all roles), prefixed, matches `^[A-Za-z0-9_-]{1,64}$`. `get_web_hyperlink_to_object` lands on exactly 64.
- Server data (settings, grants, approvals, journal, logs) isn't keyed on the name and carries over; no migration code.
- README "Moving from onenote": uninstall the old plugin or extension first, never with `uninstall --purge`, then install the new one; the plugin option, Claude Code's tool-permission rules and the extension's Configure switch reset.
- Spine AD-15 (and AD-14's tool list) amended in this build; the main session runs its Fable review before it is final.
- No real notebook names, employer names, user paths or account IDs in any file.
- Decisions (Phill, Inbox, 2026-12-06, plan approved):
  1. The release zip is `onenote-com-mcp-<ver>-win-x64.zip`.
  2. The desktop extension file is `onenote-com-mcp.mcpb`. This build also updates the docs-site epic's `tickets.toml` and story files that name `onenote.mcpb`, and release.yml and the tests.
  3. The old `onenote` marketplace entry is removed in the same marketplace PR. This build doesn't touch sentienceAdjacent/plugins: it writes the exact `marketplace.json` and `sources.json` changes to a scratch note for the main session.
  4. Only the tool's public name changes: `PermanentlyDeleteHierarchyObjectTool` and its methods keep their names.
  5. The plan stays one ticket (about 2,700 tokens, over the 1,600 guideline).

**Never:**
- No change to the server key `desktop`, `displayName`/`display_name` ("OneNote MCP"), the exe name, log prefixes, settings paths, or the guide zip name (`onenote-com-mcp-guide`).
- No rewrite of journal entries already on disk: their `operation` keeps the old tool name (informational only; nothing matches on it for permanent deletes).
- No edit to the marketplace repo or CLAUDE.md from this build: those go back to the main session (Design Notes, Hand-offs). Ticket files change only where decision 2 says.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Name limit | contract tools + derived prefix | every name <= 64, longest 64 | test fails naming the tool and its length |
| Prefix drift | `plugin.json` name or server key changed alone | `GuideSkill`/packaging/guide tests fail | — |
| Old tool name | `tools/call permanently_delete_hierarchy_object` | unknown tool (JSON-RPC error, AD-14) | — |
| Old journal entry | entry with `operation: permanently_delete_hierarchy_object` | listed and restorable as before | — |
| Pack | `pack-plugin.ps1`, `pack-mcpb.ps1` | `onenote-com-mcp-<ver>-win-x64.zip` and `onenote-com-mcp.mcpb`, `validate --strict` passes | — |

</frozen-after-approval>

## Code Map

- `plugin/.claude-plugin/plugin.json`, `mcpb/manifest.json` -- `name` → `onenote-com-mcp` (extension ID becomes `local.mcpb.sentienceadjacent.onenote-com-mcp`, inferred from author+name).
- `src/OneNoteMcp.Server/GuideSkill.cs:18` -- `PluginToolPrefix`; `scripts/pack-guide.ps1` reads it, no edit there.
- `src/OneNoteMcp.Server/Tools/PermanentlyDeleteHierarchyObjectTool.cs:17` `Name`, `src/OneNoteMcp.Core/UseCases/PermanentDeleteUseCase.cs:12,109` `OperationName` -- the rename. Other tools' descriptions don't name it (grep).
- `src/OneNoteMcp.Server/ServerInstructions.cs:14`, `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs:350` -- "the onenote plugin".
- `plugin/skills/guide/SKILL.md` + `references/*.md` -- 221 prefix hits, 10 old-tool-name hits, SKILL.md:8 "the `onenote` plugin's".
- `tests/OneNoteMcp.Tests/Contract/tool-contract.json` (roles at 31/70/112/152, tool at 2141; re-sort by name), `ToolContractTests.cs:128`, `FormKindsTests.cs:77,123`, `FormRouteTests.cs:415-430`, `PermanentDeleteToolTests.cs:20`, `RestoreFromJournalToolTests.cs:2115`.
- `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- 21,35,61,125-126,136,150-152,231,269 (names, asset pattern, stage dir, `ToolPrefix`); `McpbPackagingTests.cs:9,39,101,106`.
- `scripts/pack-plugin.ps1:3,8,15,29,46`, `scripts/pack-mcpb.ps1:4-11,24,28`, `.github/workflows/ci.yml:48`, `release.yml:98-129,177-207` -- zip, stage dir, `.mcpb` names.
- `scripts/clean-install-check.ps1:16,43` -- plugin cache path.
- `tests/OneNoteMcp.Integration/ClaudeTasks/run-claude-tasks.ps1:14,19,42,77,121,160-164` -- prefix, `plugin:onenote` match, disabled plugin.
- `spikes/stress-harness/Calls.cs:92`, `spikes/stress-harness/README.md:23` -- write-tool refusal list: must name the new tool or the harness would no longer refuse it.
- `README.md` -- 59,137,167-172,197 (tool), 161,250,258,259-268,281-289,360-370,394-415,467 (names, paths, assets).
- Spine `architecture-onenote-mcp.md` -- AD-15 (816-836), AD-14 (796), tool mentions 518, 606, 1056, 1082, 1092, layout 1162; `.memlog.md` new decision entry.
- Version: `<Version>` is `0.13.0-rc.1` and the newest tag is `v0.12.0-rc.1` (gh release list, 2026-12-06), so the rename rides in 0.13 (AD-14: first contract change after a tag takes the next minor, already taken). Re-check before release.

## Tasks & Acceptance

**Execution:**
- [ ] manifests, `GuideSkill.cs`, tool `Name`, `OperationName`, server prose -- the rename itself.
- [ ] guide files -- replace prefix and tool name; SKILL.md:8 wording.
- [ ] contract snapshot and the five unit-test files above -- new name, roles re-sorted.
- [ ] `PluginPackagingTests.cs` -- new literals; add `PluginToolNames_FitTheSixtyFourCharacterLimit` (derived prefix × every contract tool, charset + length) and `PluginToolPrefix_IsDerivedFromTheManifests` (`GuideSkill.PluginToolPrefix` and `ToolPrefix`); `McpbPackagingTests.cs` names.
- [ ] pack scripts, ci.yml, release.yml -- zip `onenote-com-mcp-<ver>-win-x64.zip`, stage `dist/stage/onenote-com-mcp`, `.mcpb` `onenote-com-mcp.mcpb` (decision 2).
- [ ] `clean-install-check.ps1`, `run-claude-tasks.ps1` (`$DisablePlugin` becomes `string[]` defaulting to both old and new ids; exactly one server matching `^plugin:onenote(-com-mcp)?:`, and it is `plugin:onenote-com-mcp:desktop`), stress harness.
- [ ] `README.md` -- all of the above plus "Moving from onenote" under Install, and "Your own marketplace" floor = first renamed release.
- [ ] spine + memlog -- AD-15: plugin `onenote-com-mcp`, skill `/onenote-com-mcp:guide`, prefix, "renamed once before 1.0 (Phill, 2026-12-06, #275), frozen again", asset name, `since` floor for the new entry; AD-14: the tool rename and why.

**Acceptance Criteria:**
- Given the build, when `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests` run, then both pass.
- Given the repo, when `git grep` runs for `mcp__plugin_onenote_desktop__`, `onenote@sentienceadjacent` (except the README move step and the runner's old-id default), `sentienceadjacent.onenote\b` and `permanently_delete_hierarchy_object`, then only planning history matches.
- Given the packed plugin, when `claude plugin validate --strict dist/stage/onenote-com-mcp` runs, then it passes.
- Given Claude Code with `--plugin-dir` on the new zip (hitl), when tools load, then every tool is under `mcp__plugin_onenote-com-mcp_desktop__` and `/skills` shows `onenote-com-mcp:guide`; the desktop app installs the renamed `.mcpb` and calls a tool.

## Design Notes

- Hyphens survive in the prefix: story 1.10's headless run called `mcp__plugin_onenote-mcp_onenote__get_hierarchy` (plugin-packaging plan, evidence line). The live check confirms the new form.
- Renaming the zip asset protects the catalog: the old `sources.json` row (`onenote-{version}-…`) can never pin a zip whose plugin is named `onenote-com-mcp` (the AD-15 "Prevents" case); it just finds no asset.
- Hand-offs (main session): **marketplace PR** in sentienceAdjacent/plugins, merged right after the first renamed release publishes: entry `onenote` → `onenote-com-mcp` with that release's url and sha, and the `sources.json` row → `{plugin: onenote-com-mcp, asset: onenote-com-mcp-{version}-win-x64.zip, since: <that version>}`, then validate. Until it merges, the daily sync fails on the old row (missing asset). **CLAUDE.md:17** names the old zip and stage dir. **Fable review** of the spine amendment.

## Implementation Notes

- Implemented directly in the build session, as entries 12–14 and 68 were (10-minute tool-call cap); the plan stayed the only source.
- Mechanical replace of the prefix and the tool name over `plugin/`, `src/`, `tests/`, `spikes/stress-harness/` and `README.md`; then the names by hand. The contract snapshot's order didn't change (`permanently_delete_object` still sorts between `open_package` and `publish`).
- New tests: `PluginPackagingTests.ToolPrefix_IsTheOneTheManifestsGive`, `PluginPackagingTests.PluginToolNames_FitTheSixtyFourCharacterLimit`, `ListJournalToolTests.AnEntryUnderThePermanentDeleteToolsOldName_IsListedAsWritten`, `RestoreFromJournalToolTests.APermanentDeletesPageEntry_UnderTheToolsOldName_StillRestores`.
- Mutation check (2026-12-06, reversible, reverted and confirmed byte-equal): plugin name `onenote-com-mcpx` failed both prefix tests, the limit test naming `…get_web_hyperlink_to_object (65)`.
- `run-claude-tasks.ps1`: `-DisablePlugin` is now `string[]`, defaulting to the new and the old plugin ids, and any `plugin:onenote:` or `plugin:onenote-com-mcp:` server counts toward the "exactly one" check.
- Decision 2 ticket files: entry 9 in the docs-site `tickets.toml` and its story file (published as #246, so its GitHub body now lags), and the epic's D6 and success criteria 2 and 5. Entry 3 (#240, built) and plans and findings stay as history.
- Old names left on purpose: the README move step (`onenote@sentienceadjacent`), the runner's old-id default and comment, the two legacy-entry tests, the spine's AD-14 note and the "until #275" asides, the memlog. `CLAUDE.md:17` still names the old zip and stage folder (main session). `docs/superpowers/specs/2026-12-04-docs-site-design.md` names `onenote.mcpb` (lines 159, 210, 214), left as a dated design spec.
- Marketplace changes for the main session: the scratch note `marketplace-275.md` in the session scratchpad.
- Verification (2026-12-06): `dotnet build OneNoteMcp.slnx -warnaserror` 0 warnings, 0 errors; `dotnet test tests/OneNoteMcp.Tests` 6528 passed, 4 skipped, 0 failed (6532); `pack-plugin.ps1` wrote `onenote-com-mcp-0.13.0-rc.1-win-x64.zip`; `pack-mcpb.ps1` wrote `onenote-com-mcp.mcpb` (manifest name `onenote-com-mcp`, 2 files); `pack-guide.ps1` wrote the guide zip; `claude plugin validate --strict dist/stage/onenote-com-mcp` passed.
- Matrix audit: Name limit and Prefix drift (the two new packaging tests, plus `GuideSkillServingTests` and `GuideZipTests`); Old tool name (`ToolContractTests.Server_ListsTheReadTools_TheAppStateTools_ListGrants_AndTheWriteTools` lists the exact names and `Tools_MatchTheContractSnapshot`; an unlisted tool is the SDK's JSON-RPC error, AD-14); Old journal entry (the two legacy tests); Pack (the pack runs above and `McpbPackagingTests`/`PluginPackagingTests`). All ran and passed.
- The docs-site design spec (`docs/superpowers/specs/2026-12-04-docs-site-design.md`) was updated after review (finding 8); the note above that it was left is superseded.
- Not run: the hitl live checks (Claude Code tool list and `/skills`, desktop install); no OneNote, no exe started. No commit.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, one reviewer): 0 high, 2 medium, 4 low, 2 rejected (the fix is to this plan). 5 patched, 1 raised with the main session, 2 rejected.

| # | Finding | Verdict | Route | Evidence / action |
|---|---|---|---|---|
| 1 | `SKILL.md:45` still named the server `plugin_onenote_desktop`, without `mcp__`, so the bulk replace missed it, and it reached the served guide and the guide zip | medium | patch | Real (read the line). Now `plugin_onenote-com-mcp_desktop`. `ToolPrefix_IsTheOneTheManifestsGive` now also checks every `plugin_<name>_desktop` in the guide against the manifests (mutation: the old text fails it, reverted). |
| 2 | The criteria grep `sentienceadjacent\.onenote\b` matches the new `…onenote-com-mcp` (hyphen is a word boundary) | low | reject | Real, but the fix is to this plan's criterion. Checked with `sentienceadjacent\.onenote([^-]|$)`: only the spine's "inferred from the earlier" aside matches. |
| 3 | The old tool name remains in the two legacy-entry tests and the spine's AD-14 note, beyond the criterion's "planning history" | low | reject | Deliberate (Implementation Notes): the tests prove old entries still list and restore; the spine records the rename. The fix would edit this plan. |
| 4 | `run-claude-tasks.ps1` usage example named `dist/onenote-0.11.0-rc.1-win-x64.zip`, which the new preflight would refuse | low | patch | Real. Now `dist/onenote-com-mcp-0.13.0-rc.1-win-x64.zip`. |
| 5 | README on main names `onenote-com-mcp@sentienceadjacent` and `onenote-com-mcp.mcpb` before any release or catalog entry has them | medium | raised (sequencing) | Real for the window between merge and the first renamed release plus the marketplace PR. Not a code defect: the main session keeps the window short (merge, release, marketplace PR in one go), as the 0.4.0-rc.4 rename did. |
| 6 | "For agents installing this" had no step for an existing `onenote` install, so an agent leaves both installed | medium | patch | Real (read README step 3). One line added there, linking the move section by absolute URL (epic D3). |
| 7 | The move note said the plugin's colour option "goes back to on"; it is unset after the rename, so `settings.json` applies | low | patch | Real (`plugin.json` has no default; its description says the option wins once set). Reworded; the extension's switch does default to on (`manifest.json` `default: true`). |
| 8 | Entry 9's text said the release carrying `onenote-com-mcp.mcpb` is "cut after entry 3"; the docs-site design spec still names `onenote.mcpb` | low | patch | Real. Now "cut after #275" in `tickets.toml` and the story file; the spec's three lines name the new file, with the old name noted once. |

After the patches (2026-12-06): build 0 warnings, 0 errors; unit tests 6528 passed, 4 skipped, 0 failed; pack-plugin, pack-mcpb, pack-guide ran; `claude plugin validate --strict dist/stage/onenote-com-mcp` passed.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass, including the two new packaging tests.
- `pwsh -File scripts/pack-plugin.ps1`, `pwsh -File scripts/pack-mcpb.ps1`, `pwsh -File scripts/pack-guide.ps1` -- expected: the renamed files in `dist/`; `claude plugin validate --strict dist/stage/onenote-com-mcp` exits 0.
- the `git grep` in the acceptance criteria -- expected: planning history only.

**Manual checks (hitl, Phill):**
- Claude Code with the new zip: tool list and `/skills` as in the criteria; desktop app: install the renamed `.mcpb` and call `get_hierarchy`. Record the result, dated, here.

## Live check results (2026-12-07, Phill)

- **Claude Code with the renamed plugin zip (`--plugin-dir`).**
  - Pass: `/skills` listed `onenote-com-mcp:guide` (locked by plugin).
  - Pass: the tool list showed 37 tools with the prefix `mcp__plugin_onenote-com-mcp_desktop__`. The longest, `mcp__plugin_onenote-com-mcp_desktop__get_web_hyperlink_to_object`, is 64 characters.
  - Pass: calling that 64-character tool on a local test page succeeded and returned the expected `webLinkUnavailable` warning. So Claude Code accepts a 64-character name.
- **Claude desktop app with `onenote-com-mcp.mcpb`.**
  - Pass: listing the notebooks called Get hierarchy and returned the notebook list.
  - Pass: the extension folder is `local.mcpb.sentienceadjacent.onenote-com-mcp`, which matches the inferred ID and the README's purge paths.
