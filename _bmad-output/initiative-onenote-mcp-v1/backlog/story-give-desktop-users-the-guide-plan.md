---
title: 'Give desktop users the guide'
type: 'feature'
ticket: '68'
created: '2026-12-06'
status: 'built'
baseline_revision: '4f9574718f57f1b47d9ab41b095d65e85a8e71c3'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/story-the-server-serves-the-guide-as-a-skill-plan.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** A Claude desktop app user who installs `onenote.mcpb` gets no guide: the desktop chat doesn't load a skill served over MCP (spike findings, 2026-12-06), and the plugin zip (70 MB, plugin-prefixed tool names) is the wrong thing to hand them.

**Approach:** Each release attaches `onenote-com-mcp-guide.zip` (and its `.sha256`): the plugin's guide files, rewritten the same way the server serves them (#256: `mcp__plugin_onenote_desktop__` removed), with the skill folder at the ZIP's top level, built by a new pack script and checked by a unit test against `GuideSkill.Files()` so there is one source and no hand-kept copy.

## Boundaries & Constraints

**Always:**
- One source: `plugin/skills/guide/**`. The zip's text equals `GuideSkill.Files()` except the `name:` line (decision 1); a unit test enforces it.
- Decisions (Phill, via the team lead, 2026-12-06, plan approved):
  1. The skill's name and folder are `onenote-com-mcp-guide`; the zip is `onenote-com-mcp-guide.zip`. The name awaits Phill's read-back, so it lives in one place (the pack script's `$SkillName`); the workflow's `GUIDE_NAME`, the README line and the tests are checked against it.
  2. Ship the served text as is: no Claude Code passages removed, no markers.
  3. Add "link onenote-com-mcp-guide.zip" to the Install page entry's description (epic `tickets.toml`, entry 9), and one README line in the desktop install section, as its own small hunk (rebased after #240 merges).
- Fixed, version-less asset name `onenote-com-mcp-guide.zip`, with `onenote-com-mcp-guide.zip.sha256` in sha256sum format, verified in both publish verify steps like the other assets.
- Release-workflow change kept apart from #240 (`onenote.mcpb`): its own build steps; in `publish` only the two file names appended to the create command and the two `sha256sum -c` lines.
- Zip entries use `/` separators, folder at the top level, `SKILL.md` directly inside it.
- Frontmatter description stays within 1,024 characters.

**Never:**
- No README change beyond the one line; no change to the server, tools, `GuideSkill.cs` behaviour, the plugin zip or `pack-plugin.ps1`, the `.mcpb`, or the server's instructions.
- No hand-edited copy of the guide checked in; no second rewrite of tool names.
- No real notebook names, user paths or account IDs in any file.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Pack | `pwsh -File scripts/pack-guide.ps1` | `dist/onenote-com-mcp-guide.zip` holding `onenote-com-mcp-guide/SKILL.md` and `<folder>/references/*.md` (5 files), plus `.sha256`; prints path and hash | stale output removed first |
| Prefix | any guide file | no `mcp__plugin_onenote_desktop__` left; text equals `GuideSkill.Serve` of the source | — |
| Missing SKILL.md | source lacks it | script throws, no zip | non-zero exit |
| Release | tag pushed | release has both guide assets; both verify steps check them | verify fails the job |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Server/GuideSkill.cs` -- `PluginToolPrefix`, `Serve(text)`, `Files()` (embedded, rewritten): the reference the test compares against. Don't change it.
- `scripts/pack-plugin.ps1` -- pattern to copy (StrictMode, `$root`, clean start, `.sha256` written `"<hex>  <name>\n"` utf8NoBOM). Don't edit it (#240 territory).
- `.github/workflows/release.yml` -- build job: add steps after "Validate staged plugin" and after "Assemble release assets"; publish job: "Verify the assets…", "Create the GitHub Release", "Verify the published assets".
- `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- `ReadText`, `RepoPaths`, `ReleaseWorkflow` const, `GuideSkill_DescriptionFitsTheLimit` (1,024 cap) for patterns.
- `plugin/skills/guide/SKILL.md:10` -- says bare names appear "when this guide came from the server itself"; true of the upload too once reworded.
- Docs site: not in the repo yet (no site folder on origin/main); the Install page is entry 9 of the docs-site epic, after entry 1 (site tracer). Nothing to link from here.

## Tasks & Acceptance

**Execution:**
- [ ] `scripts/pack-guide.ps1` (new) -- copy `plugin/skills/guide` into `dist/guide-stage/<folder>`, apply the prefix removal (and the `name:` line, decision 1) to every `.md`, zip with `[System.IO.Compression.ZipFile]::CreateFromDirectory(..., includeBaseDirectory: $true)` to `dist/<name>.zip`, write the `.sha256`; `-OutputDirectory` parameter (default `dist`) for the test -- one build step, testable.
- [ ] `.github/workflows/release.yml` -- build: step "Pack the desktop guide" (runs the script) and step "Add the desktop guide to the release assets" (copies both files into `dist/release`, checks the hash); publish: add both files to `gh release create` and to both `sha256sum -c` lines -- ships it, separable from #240.
- [ ] `plugin/skills/guide/SKILL.md` -- line 10: bare names "in every copy outside the plugin" -- reads true in the upload.
- [ ] `tests/OneNoteMcp.Tests/GuideZipTests.cs` (new) -- runs the script into a temp folder; asserts top-level folder, `/` separators, the 5 files, each file equals `GuideSkill.Files()` after the name change, no plugin prefix, description <= 1,024, `.sha256` matches; release.yml's `GUIDE_NAME` equals the script's name and the asset is in create and both verify steps; the README line names the zip.

- [ ] `README.md` -- one line in the desktop install section linking the zip on the latest release -- decision 3.
- [ ] `_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/tickets.toml` -- entry 9's description gains "link onenote-com-mcp-guide.zip" -- decision 3.

**Acceptance Criteria:**
- Given `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`, when run, then both pass.
- Given a release-candidate tag (team lead's call), when the workflow runs, then the release carries `onenote-com-mcp-guide.zip` and its `.sha256` and both verify steps pass.
- Given the zip uploaded under Customize > Skills (code execution on) with the `.mcpb` installed, when the user asks a OneNote task in a desktop chat, then Claude loads the skill and follows it (hitl, Phill).

## Implementation Notes

- Implemented directly in the build session, not by a subagent, as entries 12–14 were (10-minute tool-call cap); the plan stayed the sole source of truth.
- The name lives in `$SkillName` in `scripts/pack-guide.ps1`; `GuideZipTests.SkillName()` reads it from there, and the tests check release.yml's `GUIDE_NAME` and the README line against it. To rename: the script, `GUIDE_NAME`, the README line and the tickets.toml entry 9 text.
- `GUIDE_NAME` sits after `VERSION_PATTERN` in the workflow's top `env`, so it is visible to both jobs without touching the build job's `outputs` block (which #240 is likely to edit).
- The README has no desktop install section yet (#240 adds it): the line went under "Other MCP clients", after the paragraph on the served guide, as its own hunk, to move into #240's section on rebase.
- Added a `-GuideDirectory` parameter to the script so the missing-SKILL.md matrix row is testable.
- Mutation check (2026-12-06, reversible, reverted): an extra text rewrite in the script made `Zip_HoldsTheServedGuide_WithOnlyTheNameChanged` fail, so drift from `GuideSkill.Files()` is caught.
- Follow-up (team lead, 2026-12-06): Phill confirmed the name `onenote-com-mcp-guide`. A later ticket renames the plugin, so the script no longer holds its own copy of the prefix: it reads `PluginToolPrefix` from `src/OneNoteMcp.Server/GuideSkill.cs` (exactly one match or it throws), and the rename touches that one constant. Re-verified: build 0 warnings, 0 errors; unit tests 6517 passed, 4 skipped, 0 failed; pack wrote the zip.
- Verification (2026-12-06, after the review patches): `dotnet build OneNoteMcp.slnx -warnaserror` 0 warnings, 0 errors; `dotnet test tests/OneNoteMcp.Tests` 6517 passed, 4 skipped, 0 failed (GuideZipTests 8 of them); `pwsh -NoProfile -File scripts/pack-guide.ps1` wrote `dist/onenote-com-mcp-guide.zip` and its `.sha256`.
- Not run: the release-candidate run and the hitl desktop live check. Commit step skipped, as the dispatch asked.
- Matrix audit: Pack (`Zip_HoldsTheSkillFolderAtItsTopLevel_WithEveryGuideFile`, `Sha256File_MatchesTheZip_InSha256sumFormat`, `PackScript_StartsClean_SoAStaleStageFileNeverShips`); Prefix (`Zip_HoldsTheServedGuide_WithOnlyTheNameChanged`); Missing SKILL.md (`PackScript_WithoutSkillMd_FailsAndWritesNoZip`); Release (`ReleaseWorkflow_PacksAndAttachesTheGuide_UnderTheScriptsName`; the real run is the release-candidate check). All 8 ran and passed.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, one reviewer): 0 high, 0 medium, 4 low, 1 false, 1 maybe-false. 3 patched, 1 raised with the team lead, 1 deferred, 1 rejected.

| # | Finding | Verdict | Route | Evidence / action |
|---|---|---|---|---|
| 1 | README "Cutting a release (maintainers)" still lists only the plugin zip, the exe and their .sha256 as release assets | low | raised (intent) | Real (README section on the release assets). The frozen Never allows only the one README line, so it isn't patched; handed to the team lead to decide whether to allow a second line there. No revert: it touches no code. |
| 2 | `RunPackScript`'s 2-minute timeout can't fire: synchronous `ReadToEnd` blocks until pwsh exits | low | patch | Real. stdout now read asynchronously like stderr, before `WaitForExit(timeout)`. |
| 3 | README line says "each release" carries the zip; older releases don't | low | patch | Real. Now "new releases" and "from the newest release on the releases page" (the latest-release link would skip prereleases, and every release so far is one). |
| 4 | The plugins repo's sync may pick the guide zip if it selects assets by pattern | maybe-false (high if true) | defer | Its workflow is outside this worktree and wasn't read. deferred-work.md entry: read its asset selection before the release-candidate run. |
| 5 | Release-candidate run and desktop live check have no recorded result | false | reject | Both are planned as later checks (team lead's release-candidate call, Phill's hitl check), not code defects. |
| 6 | The release log's asset table is printed before the guide files are copied in | low | patch | Real. The new step prints `dist/release` after copying; the existing step is untouched. |

## Design Notes

- The spike saw the desktop app accept the whole plugin zip under Settings > Plugins and load its guide in a normal chat (findings, 2026-12-05 step 8), but with plugin-prefixed names that don't match the `.mcpb`'s tools, and a 70 MB download. A small skill-only zip is still the better route.
- Why a PowerShell rewrite plus a parity test rather than reusing `GuideSkill` directly: the release has no safe way to run the exe (it checks OneNote and integrity level), and loading the net10.0-windows dll into pwsh ties the release to pwsh's runtime. The test makes the script's output equal the C# rewrite, so drift fails CI.
- The served text already covers both routes (dialogs and the in-chat form, #256), and has no Claude Code commands (`/skills`, `claude ...`), only conditional sentences about Claude Code's dialogs and the plugin's hook.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass.
- `pwsh -NoProfile -File scripts/pack-guide.ps1` -- expected: `dist/onenote-com-mcp-guide.zip` and `.sha256`; `[IO.Compression.ZipFile]::OpenRead` lists `onenote-com-mcp-guide/SKILL.md`.

**Manual checks (hitl, Phill):**
- In the Claude desktop app with the `.mcpb` installed and code execution on, upload the zip under Customize > Skills; in a new chat ask "list my OneNote notebooks" then "how do I undo a page change?": the skill shows as loaded, and Claude names `restore_from_journal` from the guide. Record the result, dated, here.

## Live check results (2026-12-06, Phill, Claude desktop app)

1. Uploaded onenote-com-mcp-guide.zip: the app lists "Onenote com mcp guide" holding the onenote-com-mcp-guide skill. Pass.
2. A read of a test page through the .mcpb extension worked and the answer was correct. Pass.
3. Asked what to do before a permanent delete: the answer came from the guide (ask in the chat first, read with get_page_content and pass meta.basis, the dialog or permission form, the journal's 30 days, bare tool names). Pass.
