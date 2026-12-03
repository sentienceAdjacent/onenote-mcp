---
title: 'Keep colours a page write sends when OneNote's page background is dark'
type: 'bugfix'
ticket: '59'
created: '2026-12-03'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '8f9c92402f4643bd27b597b2b35cfa964412bc67'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** With OneNote's page background dark, `UpdatePageContent` stores palette colours as other colours for good (`#538135` → `#7BB955`), in page writes and restores (spike 53, measured 2026-12-03).

**Approach:** Build spine AD-7 "Colours kept on a dark page background" as approved (2026-12-03): the gateway sets `DarkModeCanvasLightsOn` to 1 around each `UpdatePageContent` call on the STA thread and puts it back, with a crash marker, the setting `keepColoursInDarkMode` (default on), two warnings, start-up recovery and purge. The spine text is the contract; this plan only maps it onto code.

## Boundaries & Constraints

**Always:** order inside the STA delegate exactly as AD-7 (record → marker → set 1 → COM call → put back in `finally` → delete marker → end record); every put-back only while the value is still 1 and the marker is under 10 minutes; a failed switch never fails the write; marker rules run with the setting off; logs and warnings name no colour or page content; registry, liveness and clock behind Com interfaces (AD-16).

**Never:** switching in Core; switching around `DeletePageContent`, hierarchy writes or reads; changing what is sent (no colour rewriting); `NavigateTo` or anything about the white box (backlog 62); a retry of a write.

## I/O & Edge-Case Matrix

| Scenario | State | Expected |
|---|---|---|
| Dark, theme 4 | Theme 4, canvas value missing | set 1, call, value deleted again; no warning |
| Dark, theme 6 | Theme 6, AppsUseLightTheme 0, canvas 0 | set 1, call, back to 0 |
| Light | Theme 7; or 6 + Windows light; or 4 with canvas 1; or 0/3/5/missing/unreadable | no registry write |
| Setting off | `keepColoursInDarkMode: false` | no registry access except marker recovery |
| COM call throws | dark | value put back, marker deleted, original error returned |
| Set fails | access denied | write goes ahead, `coloursMayChange` |
| Put-back fails | after a successful call | success + `pageBackgroundLeftLight`; marker kept; retried before the next call within 10 min |
| Value changed meanwhile | value no longer 1 at put-back | left alone, marker deleted |
| Busy retry | first try busy | each try switches and puts back on its own |
| Live foreign marker | another live process's marker | no switch, `coloursMayChange` |
| Dead owner's marker | owner gone, < 10 min, value 1 | put back, marker deleted |
| Stale marker | ≥ 10 min, future, unreadable | deleted, value untouched |
| Settings | `keepColoursInDarkMode: "yes"` | file is SettingsInvalid, as `allowSilentActivation` |
| Restore | both calls warn | each code reported once |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Com/ComGateway.Writes.cs:289-307` -- `UpdatePageContentAsync`; its STA delegate is where the switch goes.
- `src/OneNoteMcp.Com/ComGateway.cs` -- `RunAsync` (249), `AttemptAsync` (282; `pendingWrites?.Begin()` at ~293, busy re-enqueue 320-330), `GatewaySettings` (365-369), built at :84, internal test constructor (:96).
- `src/OneNoteMcp.Core/IOneNoteGateway.cs:221` -- returns bare `Task`; ~27 implementers (unit fakes incl. `FakeGateway.cs:576` and wrappers; integration fakes).
- `src/OneNoteMcp.Core/Writes/PendingWrites.cs:71-88` -- `DefaultFolder` resolution to copy for the marker folder; `SettingsWriter.cs:423-474` -- atomic temp + replace pattern for writing the marker.
- `src/OneNoteMcp.Com/IProcessProbe.cs` -- seam style to follow; no registry code in Com yet.
- `src/OneNoteMcp.Core/Writes/WriteLock.cs` -- `AcquireAsync(id, TimeSpan.Zero, ct)` is the "only if free at once" try (throws `ComBusy`).
- `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs` (ctor :166, `Defaults` :295), `SettingsStore.cs` (`Validate` 130-176, `ReadAllowSilentActivation` 258-271 to mirror).
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- warning code constants.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs:794-801` -- `UpdatePageContentWrite.CallAsync`, where warnings are added.
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs:349,363` -- restore's two calls.
- `src/OneNoteMcp.Server/Program.cs` -- after `host.Build()`, beside `StartupLog.Integrity`: the start-up recovery call.
- `src/OneNoteMcp.Server/Cli/UninstallCommand.cs` -- `UninstallPaths` (24), `Plan()` (319+), exit codes 0/1/2.
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs:27`, `RestoreFromJournalTool.cs:27` -- descriptions; `plugin/skills/guide/SKILL.md` (~64-70, ~280), `plugin/skills/guide/references/page-writes.md:51`.
- Tests: `FakeApplication.cs:109`, `ComGatewayLifecycleTests.cs` (helpers :2800/:2803, :1840), `PendingWritesEndToEndTests.cs:128`, `SettingsStoreTests.cs`, `UninstallCommandTests.cs`, `UpdatePageContentToolTests.cs`, `RestoreFromJournalToolTests.cs`, `Contract/tool-contract.json` (snapshot of descriptions).

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/IOneNoteGateway.cs` + new `Core/Writes/ColourSwitchOutcome.cs` -- `UpdatePageContentAsync` returns `Task<ColourSwitchOutcome>` (flags: `ColoursMayChange`, `PageBackgroundLeftLight`); update every implementer -- the spine says the call returns what the switch did; a side channel would race between callers.
- [x] new `src/OneNoteMcp.Com/DarkMode/` -- `IDarkModeRegistry` (read UI Theme, AppsUseLightTheme, canvas value; set 1; write back or delete), `IProcessLiveness` (alive by pid + start time; own pid + start time), `DarkModeMarker` (JSON: schemaVersion, pid, processStart, writtenUtc, valueBefore or `missing`; folder: `ONENOTE_MCP_DARK_MODE_DIR` else `%LOCALAPPDATA%\OneNoteMcp`; atomic write), `DarkModeSwitch` (dark rule, `Recover()`, `Around(call)`) using `TimeProvider`; real implementations via `Microsoft.Win32.Registry` and `Process`.
- [x] `ComGateway.Writes.cs`, `ComGateway.cs` -- wrap the STA delegate per AD-7 order (pending record stays outermost); `GatewaySettings` gains `KeepColoursInDarkMode`; new `RecoverDarkModeMarkerAsync()` that takes the write lock with zero wait and runs `Recover()`; on timeout/error, a failed put-back is logged only.
- [x] `SettingsSnapshot.cs`, `SettingsStore.cs` -- `keepColoursInDarkMode`, boolean, true when missing, non-boolean → SettingsInvalid.
- [x] `ToolWarnings.cs`, `PageWrite.cs`, `RestoreFromJournalUseCase.cs` -- map the outcome to `coloursMayChange` / `pageBackgroundLeftLight` with a userAction (View › Switch Background); restore merges both calls' outcomes once.
- [x] `Program.cs` -- call the recovery once at start-up; never fails start-up.
- [x] `UninstallCommand.cs` -- `--purge` takes the write lock with a short wait; puts the value back where allowed and deletes the marker; with a live owner or a busy lock, leaves it, says so and exits 1.
- [x] Tool descriptions, `SKILL.md`, `page-writes.md`, contract snapshot -- the wording the ticket's Docs bullet gives, plus the two codes.
- [x] Tests -- new `DarkModeSwitchTests.cs` with fake registry, liveness and clock covering every matrix row; gateway tests for order, busy retry and throw; settings, warnings, restore-once and purge tests.

**Acceptance Criteria:**
- Given the matrix rows, when the unit tests run, then each behaves as listed.
- Given a dark background with the setting on, when the live check writes `#538135` and `#C00000` and restores an entry holding `#538135`, then they read back as sent and the registry value ends as it started.
- Given the setting off, when the same write runs live, then colours change as today and the value is never touched.

## Design Notes

The switch outcome is per call, so the return type is the honest carrier; most test fakes are one-line `return Task.FromResult(ColourSwitchOutcome.None)` changes. Considered a gateway property for "last outcome"; rejected because two tool calls share one gateway.

Live check (hitl, after the build, with Phill watching and his OK at the time for the theme switches): theme 4; theme 6 with Windows dark; restore; setting off; then themes 3 and 5 measured, read the registry before and after each. A dark result for 3 or 5 amends the spine rule.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Implementation Notes

- 2026-12-03, implemented in the worktree; unit tests only (no OneNote, no real registry). The live check ran later the same day with Phill (table below).
- `DarkModeMarkerFile.DefaultFolder` follows `PendingWrites.DefaultFolder`'s rule: `ONENOTE_MCP_DARK_MODE_DIR`, else the folder of the settings file `ONENOTE_MCP_SETTINGS_PATH` names when set (so tests and the purge's settings-only override never reach the real `%LOCALAPPDATA%`), else `%LOCALAPPDATA%\OneNoteMcp`.
- Only the server's gateway gets a `DarkModeSwitch`; the grant CLI's and purge's gateways have none, so they never touch the registry value.
- A marker this process still can't put back (or a dead owner's that fails) means no new switch over it: the write runs with the value still 1 and warns `pageBackgroundLeftLight`. A stale (≥ 10 min) marker is deleted before the live-owner check, since no put-back may touch it anyway.
- Docs: the ticket's wording "and the read-back reports it" was left out. The read-back compares attributes, not the HTML inside text, so a span colour OneNote changes isn't reported (inferred from `PageWriteCheck`, not measured).
- The contract snapshot strips descriptions, so it needed no change.

### Live check (2026-12-03, with Phill, onenote-dev at ed450e8, MCP Test Throwaway Content › Run › "Backlog 59 check")

| Step | Registry before → after | Sent | Read back |
|---|---|---|---|
| Theme 4, setting on | UI Theme 4, canvas 0 → 0 | `#538135`, `#C00000` (OE style), `#538135` (span), twice | as sent, no warnings |
| Restore of the entry holding them | 0 → 0 | — | new page with `#538135`, `#C00000` |
| Setting off (theme 4) | 0 → 0 | same | `#7BB955`, `#9C0000`, span `#7BB955` (as before the fix) |
| Theme 6, Windows dark, setting on | UI Theme 6, AppsUseLightTheme 0, canvas 0 → 0 | same | as sent |
| Theme 3 (Dark Gray) | 0 → 0, nothing switched | same | as sent: light background |
| Theme 5 (White) | 0 → 0, nothing switched | same | as sent: light background |

The spine's "When" bullet now records 3 and 5 as light.

## Plan Change Log

## Review Triage Log

### Pass 1 (quick lens, 2026-12-03): high 0, medium 1, low 2, false 3, rejected-low 2

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | ACs 2-3 (live) unmet | false | reject | Live check is the hitl step after review (Design Notes); not a code defect. |
| 2 | Transiently unreadable marker deleted under a live owner | low | reject | Needs an I/O error on a FileShare.ReadWrite/Delete read during overlap; the owner's put-back doesn't need the marker (PutBack reads the registry), so the value is still restored. Fix adds a new read state. |
| 3 | Catch-all in HandleMarker reported as live owner, purge message misleads | low | reject | Only on an unexpected exception from liveness/registry; fix adds an enum value. |
| 4 | Purge prints "put back" when the marker had vanished (NoMarker) | low | patch | UninstallCommand.PurgeDarkModeMarker default branch covers NoMarker; direct message correction. |
| 5 | README not updated: purge list, files table, settings row, registry write | medium | patch | README.md 320-339, 362-369 untouched; spine says README documents purge and settings. |
| 6 | Docs drop "and the read-back reports it" | low | patch | Spike 53 findings (measured): read-back flags an OE `style` colour as `readBackDiffers`, not span colours; a restore warns nothing. Docs get that measured wording, not the ticket's or the agent's. |
| 7 | Invalid settings fall back to keepColoursInDarkMode on | false | reject | Every key falls back to its default on an invalid file (SettingsSnapshot.Defaults); on is Phill's default (Q1). |
| 8 | Purge marker path and recovery path not tied | false | reject | Both come from DarkModeMarkerFile.DefaultFolder(env) in production; no caller builds them differently. |
