---
title: 'Live check: the .mcpb in the Claude desktop app'
type: 'chore'
ticket: '2'
created: '2026-12-04'
status: 'in-progress'
route: 'full'
route_source: 'auto'
baseline_revision: '4dd6a50dffd47d19a0c36ff8c83260522b953d9c'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/docs/superpowers/specs/2026-12-04-docs-site-design.md'
  - '{project-root}/README.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Entries 3, 8 and 9 need facts only a real install can give: whether `OneNoteMcp.exe` starts from a `.mcpb` in the Claude desktop app (installed here as an MSIX package, so its AppData writes may be redirected), whether the four dialogs appear, whether large results arrive whole, where the exe lands, what an unsigned bundle warns, and what is lost without the plugin's `guide` skill and settings guard.

**Approach:** Hand-build `onenote.mcpb` from the v0.12.0-rc.1 release's hash-checked exe with a pinned MCPB packer, have Phill install it and run a scripted check in the desktop app on a throwaway test notebook, then write the findings note with the manifest that worked.

## Boundaries & Constraints

**Always:** use the release's exe bytes unchanged (hash checked against its `.sha256`); pin the packer (`@anthropic-ai/mcpb@2.1.2`, latest on 2026-12-04); build only under `dist/` (gitignored); record what was seen, labelled seen / not tried; made-up names only (test notebook "MCP Test Desktop", section "Locked Box"); paths written with `%APPDATA%` / `%LOCALAPPDATA%` / `<version>` placeholders, never a user name or package hash.

**Never:** agents touch OneNote, the desktop app, `%APPDATA%\OneNoteMcp` or `%LOCALAPPDATA%\OneNoteMcp`, or run `grant` / `uninstall --purge`; no change to `release.yml`, `pack-plugin.ps1`, `plugin/`, the README or any `src/` file (entries 3, 8, 9 own those); no commit, push or upload of the `.mcpb`.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|---|---|---|---|
| Server starts | `.mcpb` installed, OneNote running | `get_hierarchy` lists notebooks | Not starting: record the desktop app's log lines (IDs/errors only) and stop |
| No dialog support | client lacks elicitation | `WriteNotGranted` with a `userAction` naming the exe path | Record the text; run the terminal `grant` route instead |
| Settings redirected | MSIX virtualises AppData | terminal grant invisible to the desktop server | Record both paths; that's a finding, not a fix |

## Decisions (owner, Inbox, 2026-12-05)

- **Test notebook:** a new local notebook "MCP Test Desktop" with no grants, so all three grant dialogs can appear.
- **Purge:** don't run `uninstall --purge` in the spike; record the paths only. Entry 3 writes the steps.
- **Manifest:** kept word for word in the findings note only, not as a repo file. Entry 3 creates the repo file.

</frozen-after-approval>

## Code Map

- `plugin/.mcp.json`, `plugin/.claude-plugin/plugin.json` -- source for the manifest's name, display name, description, author, links and the `keep_colours_in_dark_mode` option (env `ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE`).
- `plugin/hooks/hooks.json` -- the `guard-settings` PreToolUse hook; a `.mcpb` can't carry it (a "what is lost" line).
- `plugin/skills/guide/SKILL.md` -- the guide; the server sends no MCP `instructions` (rg found none in `src/`), so desktop users get none of it.
- `src/OneNoteMcp.Server/Grants/ElicitationGrantPrompt.cs` -- grant, permanent-delete dialogs over elicitation; `Unsupported` when the client declares none.
- `src/OneNoteMcp.Core/Access/FilePathDialog.cs` -- the file-attach (file-path) dialog and its no-dialog `userAction` text.
- `src/OneNoteMcp.Core/LargeResults/ResultDelivery.cs` -- results over `results.inlineMaxChars` (default 100,000) come back as `meta.result` plus `read_result` pages.
- README "Other MCP clients", "Where `OneNoteMcp` is", "Uninstall", "Files it uses" -- what entries 3/8/9 will rewrite from these findings.
- `.github/workflows/release.yml` -- read only: the asset/hash pattern entry 3 copies.

## Tasks & Acceptance

**Execution:**
- [x] `dist/mcpb-spike/` -- `gh release download v0.12.0-rc.1 -p OneNoteMcp.exe -p OneNoteMcp.exe.sha256`, check the hash, stage `server/OneNoteMcp.exe` and `manifest.json` (manifest_version from `mcpb init`'s output of the pinned packer; `server.type: binary`; `mcp_config.command: ${__dirname}/server/OneNoteMcp.exe`; the boolean user option mapped to the env var; `compatibility.platforms: [win32]`), run `npx @anthropic-ai/mcpb@2.1.2 validate` then `pack` to `dist/mcpb-spike/onenote.mcpb`, and check the packed exe's hash still matches -- proves "same exe bytes" before Phill installs it.
- [x] `spikes/mcp-apps-probe/` + `dist/mcp-apps-probe/onenote-probe.mcpb` -- the in-chat form probe (Plan Change Log, 2026-12-05); a stdio smoke test shows the capability log line and the app-only tool's `_meta.ui.visibility` in `tools/list`.
- [ ] Owner probe check -- Phill installs the probe bundle and runs the probe steps; the findings note records what each client declared, whether the form showed, and whether Claude could call the app-only tool.
- [ ] Owner live check -- Phill runs the Owner steps below and sends back what each one showed.
- [ ] `_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md` -- create: one section per live-check question (start / MSIX paths, four dialogs, large results, exe location, unsigned warning, what is lost), each with what was seen, the manifest that worked verbatim, the packer version, and consequences for entries 3, 8, 9 -- the ticket's deliverable.

**Acceptance Criteria:**
- Given the staged bundle, when it is packed, then the exe inside `onenote.mcpb` hashes to the release's `OneNoteMcp.exe.sha256`.
- Given Phill's answers, when the findings note is written, then every question in the design's live-check list has a "seen" answer or an explicit "not tried, because", and Phill confirms the dialog results.
- Given the finished note, when grepped, then it holds no user name, real notebook name, package hash or account ID.

## Owner steps (Phill)

1. **Close other writers.** Where: Claude Code. Don't ask any Claude Code session to write to OneNote during the check.
2. **Make the test notebook.** Where: OneNote desktop. Create a local notebook "MCP Test Desktop" with section "Pages" (two pages, one with a few lines of text) and section "Locked Box" password-protected and unlocked; put one small picture file in a folder you choose.
3. **Install.** Where: File Explorer, then the Claude desktop app. Double-click `dist\mcpb-spike\onenote.mcpb` in the worktree; write down the exact warning text for the unsigned bundle, then install and restart the app.
4. **Start check.** Where: desktop app chat. Ask "list my OneNote notebooks". Note whether tools load and the call works.
5. **Exe location.** Where: PowerShell (not elevated). `Get-Process OneNoteMcp | Select-Object Path` while the app runs; send the path with your user name replaced by `<you>`.
6. **Write dialog.** Where: desktop app. Ask Claude to add a page titled "Dialog test" to "Pages" in MCP Test Desktop. Note whether a dialog asks you to type the notebook name, or what error text comes back.
7. **If no dialog:** Where: PowerShell. Run the `grant --write "MCP Test Desktop"` command from the error's `userAction` (the exe path), retry step 6, and note whether the grant is seen.
8. **Settings location.** Where: File Explorer. Say whether `%APPDATA%\OneNoteMcp\settings.json` changed after step 6/7, and whether a `OneNoteMcp` folder now exists under `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming` or `...\Local`.
9. **Read-protected dialog.** Where: desktop app. Ask Claude to read a page in "Locked Box"; note the dialog or error.
10. **File-attach dialog.** Where: desktop app. Ask Claude to add your picture file (by its full path) to "Dialog test"; note the dialog or error.
11. **Permanent-delete dialog.** Where: desktop app. Ask Claude to permanently delete "Dialog test"; note the dialog or error.
12. **Large results.** Where: desktop app. Ask for the full content of the longest page you have in a test notebook, and for `get_hierarchy` with pages for MCP Test Desktop; note whether the reply says it was cut, saved to a file, or came as an index (`meta.result`).
13. **Guide check.** Where: desktop app. Ask "which OneNote page am I on?"; note whether Claude calls `get_windows` or asks first.
14. **Remove.** Where: PowerShell, then desktop app Settings > Extensions. Revoke the test grant with the exe's `grant --revoke --write "MCP Test Desktop"`, remove the extension, then note whether the step-5 folder is gone. Delete the test notebook if you like.
15. **Confirm.** Where: the findings note. Read the dialog rows and say they match what you saw.

## Implementation Notes

- 2026-12-05, agent part done, implemented directly (not by a subagent) because the rest of the plan is owner steps. The release files were downloaded to `dist/mcpb-release-v0.12.0-rc.1/` rather than into `dist/mcpb-spike/`, so packing `dist/mcpb-spike` takes only `manifest.json` and `server/`. Hashes, validate, pack, unpack and `info` results are in the findings note.
- The findings note is created now as a draft holding the agent-side facts and the manifest word for word; each live-check row says "waiting on the live check" until the owner run.
- The manifest has no `license` field (the repo's licence is a custom text, not an SPDX id); entry 3 decides.

- 2026-12-05, probe built by a subagent: `spikes/mcp-apps-probe/` (SDK `ModelContextProtocol` + `ModelContextProtocol.Extensions.Apps` 2.3.1, server `onenote-probe`, four tools, form built into the exe), packed with mcpb@2.1.2 to `dist/mcp-apps-probe/onenote-probe.mcpb`. The stdio smoke test showed the `PROBE client=... caps=...` line, `_meta.ui.resourceUri` on `probe_ask_permission`, `visibility: ["app"]` on `probe_record_answer`, and the resource's `text/html;profile=mcp-app` type. The form's handshake (`ui/initialize`, protocol 2026-01-26) is untested in a real host; its status line shows a timeout or error if the host differs. Under protocol 2026-07-28 there's no `initialize`, so the probe also logs per-request client capabilities (`PROBE meta-client=...`).

## Plan Change Log

- 2026-12-05, owner (Inbox): steps 7-15 paused after step 6 showed no dialog; owner wants permission given inside the desktop app and picked an interactive in-chat form (an MCP App). Added a probe to this spike, not a new ticket (owner pick): a throwaway server `spikes/mcp-apps-probe/`, packed as its own `.mcpb` under `dist/mcp-apps-probe/`, that (a) logs each client's declared capabilities, (b) shows a small permission form as an MCP App, (c) has an app-only tool the form calls, to see whether Claude can call it itself. The probe never touches OneNote. Its result goes in the findings note and the Anthropic issue draft; the issue is posted by the owner after the probe. Owner's goals for the permission design (Inbox, 2026-12-05): installing one way (terminal or desktop) works in the other; no permission trouble for users; as simple as possible.

## Review Triage Log

Quick lens, iteration 0 (2026-12-05). No implementer subagent was used, so patches were applied directly.

| # | Finding | Verdict | Evidence | Route |
|---|---|---|---|---|
| 1 | Owner step 12 may never reach the large-results path (needs a result over `results.inlineMaxChars`, default 100,000) | medium | `SettingsSnapshot.cs:60` default; step 2's notebook is small | rejected here (fix edits this plan's owner steps); handed to the owner: use a page/hierarchy over 100k chars or lower `inlineMaxChars` in his own `settings.json` |
| 2 | Findings row 9 drops the design's second half ("or should the `.mcpb` set a lower `results.inlineMaxChars`") | low | design spec's `.mcpb` section asks both | patch: row 9 now asks both and states the threshold |
| 3 | Manifest `"default": true` makes the bundle's option always beat `settings.json`, unlike the plugin | medium | `SettingsStore.ApplyEnvironment` lines 92-108; README "left unset, `settings.json` decides"; plugin `userConfig` has no default | patch: default removed, repacked, exe hash re-checked (matches), note explains |
| 4 | Plan's privacy grep `@` alternative hits the packer spec `@anthropic-ai/mcpb@2.1.2` | low | ran it: one hit, line 10, the package spec | rejected (fix edits this plan); a tighter email/user-path/package-hash grep found nothing |
| 5 | `Claude_[0-9]` misses MSIX package hashes starting with a letter | low | pattern reading | rejected (fix edits this plan); `Claude_[a-z0-9]{6,}` run instead, no hits; rerun after owner step 8 |
| 6 | AC2 not met yet (rows waiting on the live check) | false | expected: owner steps remain, plan stays in-progress | rejected |
| 7 | Row 10 labelled "Known before the check", neither seen nor not tried | low | note text | patch: relabelled "Not seen yet; from reading the code" |
| 8 | Decision says "three grant dialogs" but intent says four dialogs | false | three of the four are grants (write, read-protected, permanent-delete); file-attach is a file-path dialog | rejected |

## Design Notes

The desktop app on this PC is an MSIX package (`Get-AppxPackage *Claude*`, 2026-12-04), so the redirect risk is live, not hypothetical. Redirect matters beyond start-up: if the bundled server's `%APPDATA%`/`%LOCALAPPDATA%` differ from a terminal's, the terminal `grant` route, purge, and the cross-process `pending-writes` guard all split between the two apps. Step 8 is the one that settles it. `tools` is left out of the manifest for the spike (`tools_generated` default); entry 3 can add it.

## Verification

**Commands:**
- `npx @anthropic-ai/mcpb@2.1.2 validate dist/mcpb-spike/manifest.json` -- expected: valid.
- `npx @anthropic-ai/mcpb@2.1.2 unpack` to a temp folder, then `Get-FileHash` the exe -- expected: equals the release `.sha256`.
- `rg -n -i "users\\\\[a-z]|Claude_[0-9]|@" <findings note>` -- expected: no user path, package hash or account.

**Manual checks:**
- Phill confirms the dialog rows of the findings note (owner step 15).
