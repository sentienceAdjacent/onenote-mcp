---
title: 'Release workflow ships onenote.mcpb, and the README gains it'
type: 'feature'
ticket: '3'
created: '2026-12-06'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: []
baseline_revision: '4f9574718f57f1b47d9ab41b095d65e85a8e71c3'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Desktop-app users have no one-click install: no release carries a `.mcpb`, and the README's install, uninstall and agent sections know only Claude Code and manual configs.

**Approach:** A checked-in `.mcpb` manifest (entry 2's, which installed and ran in the desktop app) and a pack script that wraps the release's exact `OneNoteMcp.exe` bytes with a pinned packer into `onenote.mcpb` plus `onenote.mcpb.sha256`; the release workflow runs it, attaches both and checks them in both verify steps. The README gains the desktop-app install and purge steps and a self-contained agent section, and Claude Code loses "recommended".

## Boundaries & Constraints

**Always:** same exe bytes as the release's `OneNoteMcp.exe` (checked after packing); packer pinned to `@anthropic-ai/mcpb@2.1.2` (latest on npm, verified 2026-12-06); fixed name `onenote.mcpb`; version from `Directory.Build.props`; `.sha256` in sha256sum format; made-up names and `%APPDATA%`-style placeholders only.

**Never:** no server (`src/`) change; no change to the plugin (`plugin/`, `pack-plugin.ps1`); no plugin wrapping the `.mcpb` (spine AD-15, Q3); no guide zip (#251 adds its own step); no site pages (entry 8).

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Pack | staged exe from pack-plugin.ps1 | `dist/onenote.mcpb` with exactly `manifest.json` + `server/OneNoteMcp.exe`, version = props, exe hash = staged exe hash; `.sha256` beside it | No error expected |
| No staged exe | pack-plugin.ps1 not run | script throws naming the missing exe | fail the release |
| Packer/validate fails | bad manifest | non-zero exit, output shown | fail the release |
| Bytes differ | packed exe hash != staged exe | script throws | fail the release |
| Publish verify | downloaded assets | `sha256sum -c` passes for zip, exe and mcpb | any mismatch fails before/after publishing |

</frozen-after-approval>

## Code Map

- `.github/workflows/release.yml` -- build job: add a pack step after "Validate staged plugin"; "Assemble release assets" copies both mcpb files and re-checks the hash (output `mcpb-sha256`); publish job: add `onenote.mcpb.sha256` to both `sha256sum -c` lines, a hash cross-check like `ZIP_SHA256`, and the two files to `gh release create`. Node 22 is already set up there.
- `scripts/pack-plugin.ps1` -- reference only: `Invoke-Native`, version pattern, sha256 line format. Its `dist/stage/onenote/OneNoteMcp.exe` is the exe to wrap (the release's bare exe is copied from the same file).
- `spike-mcpb-live-check-findings.md` -- the manifest that installed and ran (verbatim), the extension's exe path `%APPDATA%\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote\server\OneNoteMcp.exe`, the in-app install route (Settings > Desktop app > Extensions, drag the file; double-click has no file association), the unsigned warning text, and the keep-colours env warning.
- `src/OneNoteMcp.Core/Settings/SettingsStore.cs:160` -- `ApplyEnvironment`: empty = unset; any non-bool value logs a warning. Not changed.
- `tests/OneNoteMcp.Tests/PluginPackagingTests.cs` -- pattern for workflow/manifest consistency tests (`ReadText`, `ReadJson`, `WorkflowVersionPattern`).
- `README.md` -- intro line 3, Requirements line 79, Install 242-332 (heading "Claude Code plugin (recommended)"), Where `OneNoteMcp` is 159, Uninstall 334-362, For agents 364-376, Cutting a release 413-432.

## Tasks & Acceptance

**Execution:**
- [x] `mcpb/manifest.json` -- create from entry 2's manifest, without `version` (the pack script writes it, as for plugin.json), with `"default": true` on `keep_colours_in_dark_mode` -- removes the startup warning and shows the toggle's real state (see Design Notes).
- [x] `scripts/pack-mcpb.ps1` -- create: read `<Version>` from the props and check it against the shared pattern; clean `dist/mcpb`, `dist/mcpb-check`, `dist/onenote.mcpb[.sha256]`; stage the manifest with `version` after `name` and `server/OneNoteMcp.exe` from `dist/stage/onenote`; `npx -y @anthropic-ai/mcpb@2.1.2 validate` then `pack`; extract the archive with .NET's ZipFile, require exactly the two entries, the exe's hash equal to the staged exe and the manifest bytes equal to the staged manifest; write `onenote.mcpb.sha256`.
- [x] `.github/workflows/release.yml` -- the steps in the Code Map.
- [x] `tests/OneNoteMcp.Tests/McpbPackagingTests.cs` -- manifest: name `onenote`, no version, binary entry point `server/OneNoteMcp.exe`, command under `${__dirname}`, keep-colours env mapping, `win32` only, no `ONENOTE_MCP_PLUGIN`; script: version pattern equals the workflow's, packer pinned to an exact version; workflow: runs the script after the plugin pack, attaches `onenote.mcpb` and `onenote.mcpb.sha256`, and both verify steps check `onenote.mcpb.sha256`.
- [x] `README.md` -- intro and Requirements name the Claude desktop app; new "Claude desktop app" install subsection (download, check hash, drag onto Extensions, unsigned warning, toggle, form for permissions, no guide in chat); drop "(recommended)"; "Where `OneNoteMcp` is" gains the extension path; Uninstall gains the desktop-app order (turn off, quit, purge by full path, remove); For agents gains the `.mcpb` route and uses only absolute links and inline commands; Cutting a release lists the new assets.

**Acceptance Criteria:**
- Given a clean `dist/`, when `pack-plugin.ps1` then `pack-mcpb.ps1` run, then `dist/onenote.mcpb` holds the staged exe's bytes and `sha256sum -c onenote.mcpb.sha256` passes.
- Given the README, when "For agents installing this" is read alone, then every link is absolute and every command it needs is in it.

## Design Notes

- Keep-colours default: the desktop app passes a value that is neither true nor false when the option is unset (findings, server log), so the server warns at every start and the toggle shows "off" while the server keeps colours. `"default": true` makes the app pass `true`: no warning, the toggle shows what happens; the cost is that `settings.json`'s `keepColoursInDarkMode: false` is ignored for the desktop extension, where the toggle is the setting. Provisional; handed back.
- Separate script, not inside pack-plugin.ps1: keeps the plugin pack unchanged and leaves #251's own step room.
- No `license` field: LICENSE.md isn't an SPDX id (entry 2).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- 0 warnings.
- `dotnet test tests/OneNoteMcp.Tests` -- all pass.
- `pwsh -NoProfile -File scripts/pack-plugin.ps1; pwsh -NoProfile -File scripts/pack-mcpb.ps1` -- succeeds; then `sha256sum -c onenote.mcpb.sha256` in `dist/`.
- actionlint, if installable via `go run` or npx -- no findings.

**Manual checks (if no CLI):**
- Only a release-candidate run proves the attach and both verify steps; only the desktop app proves the default-true toggle.

- 2026-12-06, Phill (Inbox): keep_colours_in_dark_mode defaults to true in the .mcpb manifest, so the switch shows its real state and the server gives no start-up warning. In the desktop app the switch decides and settings.json's keepColoursInDarkMode is ignored (README says so).
