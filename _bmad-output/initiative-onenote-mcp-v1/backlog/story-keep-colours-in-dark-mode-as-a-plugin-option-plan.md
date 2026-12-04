---
title: "keepColoursInDarkMode as a Claude Code plugin option"
type: 'feature'
ticket: '63'
created: '2026-12-03'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: 'e7d2c61e507a194d2069e4dca7dc3cdf357048c0'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `keepColoursInDarkMode` (ticket 59) lives only in `%APPDATA%\OneNoteMcp\settings.json`, which users edit by hand.

**Approach:** The Claude Code plugin declares a boolean `userConfig` option and passes it to the server in an environment variable; the server reads that variable into the settings snapshot, and `settings.json` keeps working for every client.

## Boundaries & Constraints

**Always:** the option has **no `default`** in `userConfig`, so an unset option reaches the server as an empty string and changes nothing (measured 2026-12-03 on Claude Code 2.1.334 with a throwaway plugin: an option with `default: true` arrived as `"true"`, one with no default and unset as `""`, and the server started); the server's own default stays on; a set option wins over settings.json (Q1); an invalid value never stops the server.

**Never:** other settings as plugin options; changing how `settings.json` is read; an option marked `required`.

## I/O & Edge-Case Matrix

| Scenario | Env `ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE` | settings.json | Effective |
|---|---|---|---|
| Neither | unset or `""` | no key | on |
| File only | `""` | `false` | off |
| Option off | `false` | no key | off |
| Option on, file off | `true` | `false` | the option's value |
| Option off, file on | `false` | `true` | the option's value |
| Invalid | `yes` | any | as if unset (file or default), logged once |
| Case and spaces | ` TRUE ` | any | `true` |

## Decisions (Phill, Inbox, 2026-12-03)

- Q1: when both are set, the plugin option wins; an unset option (empty) leaves settings.json in charge.

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Settings/SettingsStore.cs` -- env lookup already injectable (`FromEnvironment(Func<string,string?>)` :47); `ReadKeepColoursInDarkMode` :274-289; snapshot built :176. Apply the env value after the file is read, the option wins when set (Q1); read the variable on every `Read()` like the file (the gateway snapshots per call, `ComGateway.cs:90`).
- `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs` :182-243 -- unchanged shape.
- `plugin/.claude-plugin/plugin.json` -- add `userConfig.keep_colours_in_dark_mode`: `type: boolean`, title "Keep colours on a dark page background", a plain description, no default.
- `plugin/.mcp.json` -- add `env: { "ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE": "${user_config.keep_colours_in_dark_mode}" }`.
- `scripts/pack-plugin.ps1` :63-72 -- copies `.mcp.json` as is and rewrites `plugin.json` key order; check `userConfig` survives.
- Docs: `README.md` :365, :383; `plugin/skills/guide/SKILL.md` :63; `references/page-writes.md` :51 -- where to change it (`/plugin configure onenote`, or settings.json for other clients) and the precedence.
- Spine AD-10 (settings) -- one sentence: the variable, its precedence, and that it's the only setting with one (Fable review, Phill's approval).
- Tests: `tests/OneNoteMcp.Tests/SettingsStoreTests.cs` (`ReadWith` :16-20; keepColours cases :149-157, :342-344) with an injected lookup as in `DarkModeSwitchTests.cs:464`.

## Tasks & Acceptance

**Execution:**
- [x] `SettingsStore.cs` -- read and apply the variable per the matrix.
- [x] `plugin.json`, `.mcp.json` -- the option and its env entry.
- [x] README, `SKILL.md`, `page-writes.md`, spine AD-10.
- [x] Tests -- every matrix row.

**Acceptance Criteria:**
- Given the matrix, when the unit tests run, then each row behaves as listed.
- Given the packed plugin, when `claude plugin validate --strict dist/stage/onenote` runs, then it passes.
- Given Phill's Claude Code with the packed plugin, when he sets the option off in `/plugin configure` and a write runs in dark mode, then the switch isn't made (colours change as before 59), and with it on they're kept.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
- `pwsh -File scripts/pack-plugin.ps1` then `claude plugin validate --strict dist/stage/onenote` -- expected: passes


## Review Triage Log

### Pass 1 (quick lens, 2026-12-03): low 2, maybe-false 1, false 2

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | Conventions table and SettingsStore.cs:14 say env vars are test-only | low | patch + spine | Spine row sent to Phill with Fable's findings; the code comment patched. |
| 2 | Spine edit lacks its review record | false | reject | The Fable review ran (2026-12-03); Phill's approval is next. |
| 3 | Comments and tool descriptions say the file alone decides | low | patch | ComGateway.cs:381, ServerSetup.cs:83, the two tool descriptions. |
| 4 | Once set, the option may not return to unset | maybe-false | patch (docs) + live check | Unmeasured: the live check sees what /plugin configure offers. Docs say to change it there once set. |
| 5 | Live acceptance check not run | false | reject | It is the hitl step after review. |


## Live check (Phill, 2026-12-03)

Claude Code with `--plugin-dir` on the packed zip; Only page in a throwaway notebook; colour #538135; OneNote on a dark page background. Before each write, the stored option value (user settings) and the plugin server's start time were checked.
- Off: "Off check 3" stored #7BB955 (OneNote's conversion), `readBackDiffers` warned.
- On: "On check 4" stored #538135, no warning.
- Pressing Save in /plugin → Configure runs `/reload-plugins` by itself; the plugin's server restarted when the value changed (a save of an unchanged value left the same process running). Once opened, the option shows only false or true, with no unset choice.
- Earlier attempts first went through the user-scope dev server (onenote-dev), which the plugin session also loads; the check named the plugin's tools after that.
- Repeat (Phill's choice, 2026-12-03): 10 writes of #538135 through the dev server with the option on, 1.5 s apart: all 10 stored #538135, no warning. The one-off below most likely came from the restart racing the saved value; not proven.
- One unexplained result: "On check 2" lost its colour through a server started 1 s after Save (true), while a later line through the same process kept it. Either a restart before the new value landed, or one failure of the keep-colours switch (backlog 59). Not resolved here.
