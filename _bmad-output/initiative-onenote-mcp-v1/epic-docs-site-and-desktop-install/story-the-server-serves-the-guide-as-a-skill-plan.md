---
title: 'The server serves the guide as a skill'
type: 'feature'
ticket: '14'
created: '2026-12-06'
status: 'built'
baseline_revision: '7c83a8d558da58a47244af4eac11e11959b79828'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/story-the-form-for-deletes-file-paths-new-notebooks-and-removing-a-permission-plan.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** A Claude Code user who adds `OneNoteMcp.exe` without the plugin gets no guide, the server sends no `instructions`, and the guide's permission text still describes typed-name dialogs and terminal-only grants, not the in-chat form (#254, #255).

**Approach:** Serve the plugin's guide files (`plugin/skills/guide/**`, one source, embedded in the exe) as an MCP skill through `ModelContextProtocol.Extensions.Skills` 2.4.1, unless `ONENOTE_MCP_PLUGIN=1`, which the plugin's `.mcp.json` sets. Always send short server `instructions` with the guide's must-know rules. Update the guide's permission text for the form flow and one-click dialogs, true for both routes.

## Boundaries & Constraints

**Always:**
- Spine AD-15 (skill, `ONENOTE_MCP_PLUGIN`, instructions), AD-14 (tool snapshot unchanged: skills are not tools), AD-6 (form route words). Where this plan and the spine differ, the spine wins; record it in Implementation Notes.
- One source of guide text: the server embeds `plugin/skills/guide/SKILL.md` and `references/*.md` at build; no copy is checked in.
- Exactly `1` turns the skill off; unset, empty or any other value serves it. `instructions` are sent on every connection, plugin or not.
- The served skill keeps `name: guide` and the plugin's description; all five files are in its manifest.
- Package version in `Directory.Packages.props`; its `MCPEXP` diagnostics suppressed by name in the Server project only.
- Decisions (Phill, Inbox, 2026-12-06, plan approved as a whole, relayed by the team lead):
  1. Tool names: the served guide strips `mcp__plugin_onenote_desktop__` to bare tool names, one mechanical rewrite at load, tested; the plugin's files keep full names.
  2. Order: build only after #255 (story/255-form-remaining-kinds) merges, on top of it, so the guide describes #255's one-click delete and its delete, files, folder and revoke forms.
  3. Instructions are capped at 2,000 characters (unit test), and their arrival whole is measured in the live check.

**Never:**
- No new tool, no change to tool names, schemas, descriptions or the role snapshots. No change to the form, approvals or dialogs.
- No uploadable guide ZIP (#251), no README or site pages beyond one sentence in the manual-config section, no `.mcpb` manifest change.
- Instructions never name a notebook, path or account; no real notebook names, user paths or account IDs in any file.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| No plugin | `ONENOTE_MCP_PLUGIN` unset | `initialize` declares `io.modelcontextprotocol/skills`; `skills/list` has one skill `guide` with 5 files; each `resources/read` verifies against the manifest | — |
| Plugin | `ONENOTE_MCP_PLUGIN=1` | no skills extension; `resources/list` holds only the form | `skills/list` is the SDK's method-not-found |
| Other value | `0`, `true`, ` 1 ` | skill served | — |
| Instructions | any role, either env | `initialize` carries the same `instructions` text | — |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Server/ServerSetup.cs` -- `AddMcpServer(o => o.ServerInfo = ...)` (near the end of `AddOneNoteMcp`): set `o.ServerInstructions`; append `.WithSkillPackages([GuideSkill.Package()])` when the plugin variable isn't `1`. Add an optional `Func<string, string?>? environment` parameter (default `Environment.GetEnvironmentVariable`), as `PendingWrites.DefaultFolder` takes one, so tests pick either case. #255 also edits this file (`FolderCheck`): rebase, don't overwrite.
- `spikes/mcp-apps-probe/Program.cs` `SkillSource` -- the working pattern: `McpServerSkillPackage.Create(files, new McpServerSkillPackageCreateOptions())`, `McpServerSkillFile.FromText(path, text, "text/markdown")`; default URI `skill://<name>/SKILL.md`.
- `src/OneNoteMcp.Server/OneNoteMcp.Server.csproj` -- `PackageReference` for Skills; `EmbeddedResource` of `..\..\plugin\skills\guide\**\*.md` with a `LogicalName` under a `guide/` prefix (pattern: `permission-form.html`); MCPEXP codes the build reports.
- `Directory.Packages.props` -- `ModelContextProtocol.Extensions.Skills` 2.4.1.
- `plugin/.mcp.json` -- `env` gains `"ONENOTE_MCP_PLUGIN": "1"`.
- `plugin/skills/guide/SKILL.md` -- line 8 (names "the `onenote` plugin's `desktop` server"), line 32 (Grants rule: form flow, typed-name and CLI-only text), the journal-folder rule ("The plugin blocks…", true only with the plugin), line 20 (file paths confirmed "in a dialog").
- `plugin/skills/guide/references/page-writes.md:8`, `hierarchy-writes.md:8, :34, :93` -- typed-name dialogs, `NotSupported` for `create_notebook` without a dialog, typed-name permanent delete: all superseded by #254/#255.
- `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- `KeepColoursOption_…` asserts a single `env` entry: change to look up its variable by name. `GuideSkill_*` tests read the plugin files with `ToolPrefix` `mcp__plugin_onenote_desktop__`; reuse `ContractToolNames()`.
- `tests/OneNoteMcp.Tests/FormRouteTests.cs:300` -- the pipe-host pattern for wire tests; `FormClients` for each role.

## Tasks & Acceptance

**Execution:**
- [x] `Directory.Packages.props`, `src/OneNoteMcp.Server/OneNoteMcp.Server.csproj` -- add the package and embed the guide files -- one source.
- [x] new `src/OneNoteMcp.Server/GuideSkill.cs` -- read the embedded files, apply the tool-name rewrite (decision 1), build the package; `PluginVariable = "ONENOTE_MCP_PLUGIN"`.
- [x] new `src/OneNoteMcp.Server/ServerInstructions.cs` -- the text (Design Notes), a `const`.
- [x] `src/OneNoteMcp.Server/ServerSetup.cs` -- instructions always; skill unless the variable is `1`.
- [x] `plugin/.mcp.json` -- set the variable.
- [x] `plugin/skills/guide/SKILL.md`, `references/page-writes.md`, `references/hierarchy-writes.md` -- form flow for all six asks (write, read, delete, files, folder, revoke via `request_permission` with `kind: revoke`), one-click dialogs, plugin-only sentences made true for both routes, one line on tool names.
- [x] `README.md` -- one sentence in manual config: Claude Code gets the guide from the server (Skills over MCP, beta).
- [x] `tests/OneNoteMcp.Tests/GuideSkillServingTests.cs` -- wire tests for every matrix row; served bytes equal the source after the rewrite; no `mcp__plugin_onenote_desktop__` left (if rewriting); `ReadSkillResourceAsync` verifies every file.
- [x] `tests/OneNoteMcp.Tests/ServerInstructionsTests.cs` -- length within the cap; names only contract tools and includes `request_permission`; says never call `get_permission_request`/`answer_permission`; no settings or user path.
- [x] `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- `.mcp.json` sets `ONENOTE_MCP_PLUGIN` to `1`; keep-colours test by name; a guide test that no typed-name wording remains.

**Acceptance Criteria:**
- Given `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`, when run, then both pass and the role snapshots are unchanged.
- Given Claude Code without the plugin, when `/skills` runs, then it lists the server's `guide`; with the plugin, only `onenote:guide` (live check).

## Implementation Notes

- Implemented directly in the build session, not by a subagent, as entries 12 and 13 were (10-minute tool-call cap); the plan stayed the sole source of truth. Built after #255 merged: branch rebased onto origin/main 7c83a8d (PR #264), which is `baseline_revision`.
- Decision: `AddOneNoteMcp` takes an optional environment reader (default `Environment.GetEnvironmentVariable`); tests pass their own, so a developer's own `ONENOTE_MCP_PLUGIN` can't change them.
- Decision: the guide files are embedded with `LogicalName` `OneNoteMcp.Server.Guide/<path>`; `GuideSkill.Files()` maps `\\` to `/` and fails start-up if `SKILL.md` is missing. Skill URI is the SDK default from the name (`skill://guide/SKILL.md`).
- Instructions: 1,252 characters after review (cap 2,000), in `ServerInstructions.Text`; they also name `request_permission` with `kind: revoke`, from #255.
- Guide text: one central passage in SKILL.md (Writing, "Grants are the user's alone") now gives both routes, the form's six asks and their buttons, the 5-minute one-call approvals, and revoke through `request_permission`; every per-file mention of a typed name, a dialog-only folder choice, and "the plugin blocks" was updated (SKILL.md lines 8, 10, 20, 27, 32, 33, 69, 73, 123, 245, 254; page-writes.md 8, 83, 85; hierarchy-writes.md 8, 32, 34, 35, 93, 99, 105). Line 10 gained the tool-name sentence, written so it reads right after the prefix is stripped.
- Tests: the Skills client API is MCPEXP005; suppressed with a `#pragma` in `GuideSkillServingTests.cs` only (the spine's project-level suppression is for the Server project).
- Verification (2026-12-06): `dotnet build OneNoteMcp.slnx -warnaserror` 0 warnings, 0 errors; `dotnet test tests/OneNoteMcp.Tests` 6468 passed, 4 skipped, 0 failed; `scripts/pack-plugin.ps1` built `dist/onenote-0.13.0-rc.1-win-x64.zip` (staged `.mcp.json` carries `ONENOTE_MCP_PLUGIN: "1"`); `claude plugin validate --strict dist/stage/onenote` passed.
- Matrix audit: No plugin and Other value rows: `WithoutThePluginVariableSetTo1_…` (unset, "", 0, true, " 1 ") and `Serves_OnlyExactly1TurnsItOff`; Plugin row: `WithThePluginVariableSetTo1_…` (no extension, only the form resource, `skills/list` MethodNotFound); Instructions row: `EveryConnection_GetsTheInstructions` (4 roles x both values). All ran and passed.
- Review (quick lens, run as two reviewers split by area, code and tests, guide and docs, to fit the tool time limit): 7 patched, 1 rejected (Review Triage Log). After the patches: build with `-warnaserror` clean; unit suite 6468 passed, 4 skipped, 0 failed; pack and `claude plugin validate --strict` passed (2026-12-06).
- Not run: the hitl live checks (Verification, manual checks 1–5). Left uncommitted, as the dispatch asked; bmad-build's commit step was skipped.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, two reviewers: A code and tests, B guide and docs): 2 medium, 5 low patched; 1 low rejected. Both reviewers filed finding 1.

| # | Finding | Verdict | Route | Evidence / action |
|---|---|---|---|---|
| 1 | SKILL.md:45 "shows each tool as `<prefix>` followed by its bare name" is served as an empty code span (A, B) | medium | patch | Real: the only bare occurrence of the prefix. Reworded so no contiguous prefix appears (`mcp__`, the server's name, `__`, bare name); test added that served text has no empty code span. |
| 2 | Served Tool map reads `x` (`x`) for every row (B) | low | reject | Cosmetic, nothing misleads; a second rewrite would break decision 1's "one mechanical rewrite". |
| 3 | SKILL.md:10 "call the tool whose name ends in that bare name" matches `permanently_delete_hierarchy_object` for `delete_hierarchy_object` (B) | medium | patch | Real: the only clashing pair, and it is irreversible. Now: prefix followed by exactly that bare name, never one that merely ends the same way. |
| 4 | Guide gives Claude Code's dialog buttons as Allow/Deny; they are Accept/Decline (B) | low | patch | Real (`PermissionWords.Write`/`Files`/`PermanentDelete` defaults, `ElicitationGrantPrompt.cs:149`). Fixed in SKILL.md, page-writes.md:8, hierarchy-writes.md:8. |
| 5 | Claude Code bullet: a declined folder is `Cancelled`, not `NotSupported`; file-path `userAction`s hold no grant command (B) | low | patch | Real (`CreateNotebookTool` description; `FilePathDialog` user actions). Bullet now separates decline from no-dialog and says what `userAction` holds per kind. |
| 6 | #255's missing-folder question not described (B) | low | patch | Real (`PermissionWords.MissingFolder`, `PermissionRequests.cs:759`). Added to SKILL.md's form list and Claude Code bullet, and hierarchy-writes.md's notebook paragraph. |
| 7 | Instructions tell every client to revoke with `request_permission`, which only desktop-chat roles list, and the desktop chat ignores instructions (B) | low | patch | Real (`FormRoute.Lists`, AD-15). Now conditional on the tool being listed, else the user's grant command. |
| 8 | README paragraph is three sentences against the plan's "one sentence"; says every client gets the instructions and states the `/skills` result as fact (B) | low | patch | Real (frozen Never; AD-15 says the desktop chat ignores instructions). One sentence now, naming the desktop chat's limit and that `/skills` was seen in the spike. |
| 9 | `AddOneNoteMcp`'s `environment` doc says it reads "the server's environment"; other reads still use the process environment (A) | low | patch | Real; doc corrected to "reads ONENOTE_MCP_PLUGIN only". |

## Design Notes

- Instructions draft (cap 2,000 characters, decision 3; bare tool names): "OneNote MCP drives the OneNote desktop app on this PC. If a `guide` skill from this server or the onenote plugin is available, load it before using these tools. Change notebooks, export, or change what OneNote shows only when the user asks for that change. Permissions are the user's: never run `OneNoteMcp grant` or edit its settings.json. When a call fails with a `permissionRequestId`, call `request_permission` with it, wait for the user's answer in the form, then retry the same call once; never call `get_permission_request` or `answer_permission`. Otherwise relay the error's `userAction`. Ask in the chat before any permanent delete. Pass a read's `meta.basis` unchanged as `basis`. On `outcomeUnknown: true`, re-read before anything else; never retry a write blindly. Read a `resultId` with `read_result`. Search can miss new pages."
- Instructions go to every client: Claude Code shows them even with the plugin; a few duplicated rules cost little, and the spine doesn't gate them.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass.
- `pwsh -File scripts/pack-plugin.ps1` then `claude plugin validate --strict dist/stage/onenote` -- expected: passes.

**Manual checks (live, Phill, hitl; no OneNote write: step 3 uses a test notebook's page and ends with Cancel):**
1. Without the plugin: register this build's exe under its own name (`claude mcp add --scope user onenote-dev -- "<path>\OneNoteMcp.exe"`), start an interactive Claude Code session (not `-p`); `/skills` lists `onenote-dev:guide` as an MCP skill; ask "how do I permanently delete a OneNote page?": Claude loads the skill and names bare tools that resolve.
2. Same session: ask Claude to quote the OneNote server's instructions word for word: whole, not cut.
3. Without the plugin, same session: ask Claude to permanently delete a test page (then Cancel in the dialog): Claude calls `permanently_delete_hierarchy_object` under the server's own prefix, found from the bare name in the guide, and asks in the chat first.
4. With the plugin: `claude --plugin-dir dist/onenote-<ver>-win-x64.zip`, with onenote-dev removed; `/skills` lists only `onenote:guide`.
5. Stop the old OneNoteMcp.exe after each re-point; record results, dated, in Implementation Notes.

## Live check results (2026-12-06, Phill)

1. Without the plugin (onenote-dev on this build, interactive Claude Code): `/skills` listed `onenote-dev:guide` as an MCP skill. Asked "how do I permanently delete a OneNote page?", Claude answered with OneNote's own menus from memory (the wording reads as a UI question); check 3 shows the skill loading for OneNote work. Pass.
2. Instructions quoted word for word: whole text arrived, none cut. Pass.
3. Asked to permanently delete a test page: Claude loaded `onenote-dev:guide` itself, read `skill://guide/references/hierarchy-writes.md` from the server, asked in the chat first, then the server's one-click dialog appeared in the terminal; Decline gave `PermanentDeleteNotGranted` and nothing was deleted. Pass. Minor: after the refusal Claude guessed the confirmation "may open behind other windows", wording not in the server or guide.
4. With the plugin (`claude --plugin-dir` on this build's zip, onenote-dev removed): `/skills` listed only `onenote:guide`; the process list showed the zip's 0.13.0-rc.1 OneNoteMcp.exe running under that session, so the plugin's server held back its own copy. Pass.
5. onenote-dev re-pointed back after the checks.
