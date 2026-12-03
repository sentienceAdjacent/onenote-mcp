---
id: 59
type: bug
title: "Dark mode changes colours a page write sends"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# Dark mode changes colours a page write sends

## Description

When OneNote shows pages on a dark background, it changes many colours that `update_page_content` or `restore_from_journal` sends, and stores the changed colour for good (2026-12-03, measured, `MCP Test Throwaway Content`, OneNote 16.0.20625.20174). For example, `#538135` is stored as `#7BB955` and `#C00000` as `#9C0000`. Some colours are kept. An unchanged resend changes them too. A box is always sent whole, so editing one line in a box changes every coloured line in it. Colours in span HTML change too (measured).

OneNote's page background decides it, not the page's own colour (measured). The background is dark when both hold:

- Office's theme (`HKCU\Software\Microsoft\Office\16.0\Common\UI Theme`) is 4 (Black), or 6 (Use system setting) with Windows `AppsUseLightTheme` 0;
- and `HKCU\Software\Microsoft\Office\16.0\OneNote\General\DarkModeCanvasLightsOn` isn't 1.

In short: "(4, or 6 with Windows dark) and `DarkModeCanvasLightsOn` isn't 1". Measured values: 4, 6 with Windows dark, and 7 (Colorful, light). Other values are open (see Open questions).

OneNote reads `DarkModeCanvasLightsOn` at each write (measured). When the server set it to 1 around a write, `#538135` was kept every time (measured: one write after a server-side set, then the three tests in the follow-up, three cycles each, plus four redraw tries). Those server-set runs wrote only `#538135`. Three colours (`#538135`, `#00B050`, `#C00000`) were kept with Phill's own switch of the page background (measured). Compensating, sending a colour that OneNote would turn into the wanted one, looks unworkable (inferred from 13 samples: each stored colour is kept on resend, so nothing comes back as `#538135`).

Phill's decisions (Inbox, 2026-12-03): exact colours come first. The fix is automatic and on by default, with a setting to turn it off. Making the page look right afterwards when it is on screen is a separate ticket, 62.

This ticket covers only the switch, the crash marker and the setting.

## Prerequisite: spine change, reviewed by Phill before the build

The fix changes these spine decisions. The spine edit gets its own review before `bmad-build` starts:

- **AD-7** (write pipeline): step 7 of a page write and of a restore now sets and restores an OneNote registry value around the COM call.
- **AD-10** (settings): `settings.json` gains a key (below), and the crash marker is a new file in `%LOCALAPPDATA%\OneNoteMcp`, shared by every server process.
- **AD-9**: two new warning codes; **AD-18**: the marker and the write lock.
- **AD-19** (uninstall): `uninstall --purge` removes the marker file.
- **AD-3 / AD-18**: name the switch as part of the STA call, so a timed-out write keeps the value set until OneNote's call returns.

The server will write one of OneNote's own registry settings. That is new: until now it changed nothing outside OneNote's COM API and its own files.

## Acceptance Criteria

Expected:

- **Where the switch runs.** Inside `ComGateway.UpdatePageContentAsync` (`src/OneNoteMcp.Com/ComGateway.Writes.cs`), in the delegate that runs on the STA thread: read the value, set it to 1, call `UpdatePageContent`, restore the value in a `finally`. Not in Core. A write that times out keeps running in OneNote (AD-3's abandoned worker, AD-18), so a `finally` in Core could switch back in the middle of the write. On the STA thread, the restore runs only when OneNote's call returns. This one place covers `UpdatePageContentWrite.CallAsync` (`src/OneNoteMcp.Core/Writes/PageWrite.cs`) and both of restore's calls (`RestoreFromJournalUseCase`, the first write and the retry without files).
- **When.** Only when the background is dark by the rule the plan settles (see Open questions), and only when the setting is on.
- **Restore exactly.** The value read before is put back. If it was missing, restoring means deleting it.
- **Registry write fails.** The plan decides between proceeding with a warning (recommended: the write is no worse than today) and refusing the write. A new warning code changes the result envelope (AD-9, AD-14), so the plan names it.
- **Crash marker.** Before the set, the server writes a marker file in `%LOCALAPPDATA%\OneNoteMcp` (per PC, beside the pending-write records; moved from beside `settings.json` in the spine review, 2026-12-03, because a process ID means something only on the PC that wrote it) with: the owning process ID and its start time, the time written, and the value read before (or "missing"). It deletes the marker after the restore. At start, a server that finds a marker:
  - takes the write lock first (`WriteLock`, the machine-wide mutex), so it never resets the value under another process's running write (several servers may run at once, AD-10);
  - leaves the marker alone while its owner process is still alive (process ID plus start time, so a reused ID doesn't count);
  - restores the value only if the marker is younger than an age limit the plan sets, and only if the value is still 1. After a crash the value is 1; if the user later chose a light background themselves, it is 1 too and can't be told apart. The age limit keeps an old marker from flipping the user's own choice back;
  - otherwise deletes the marker without touching the value.
- **The setting.** A boolean key in `settings.json`, read through `SettingsStore` into `SettingsSnapshot` and on to the gateway (`GatewaySettings`), as `allowSilentActivation` is. Proposed name `keepColoursInDarkMode`; the plan may rename it. Default when missing: `true` (on). `SettingsWriter` is the grant writer and isn't involved.
- **Docs.** The guide skill (`plugin/skills/guide/SKILL.md`, `references/page-writes.md`) and the descriptions of `update_page_content` and `restore_from_journal` say: with a dark page background, the server briefly switches OneNote's page background to light for the write call, so colours are kept; with the setting off, OneNote changes some colours a write sends, a restore included, and the read-back reports it.
- Colours the write sends come back as sent.

Verify:

- Unit tests with a fake registry and a fake COM call: the dark rule for the measured values (4; 6 with Windows dark; 7; 4 with `DarkModeCanvasLightsOn` already 1), with expected results for the open values set by the plan, not by this ticket; the value restored after a call that throws; a missing value deleted again; the marker's start-up rules (owner alive, owner gone, too old, value no longer 1, lock held by another process); the setting off (no registry access).
- Live, with Phill watching:
  - theme Black (4), background dark: `#538135` and `#C00000` written to a page come back as sent; the registry value ends as it started;
  - theme "Use system setting" (6) with Windows dark: the same (never measured with the switch);
  - a `restore_from_journal` of an entry holding `#538135` comes back as sent;
  - setting off: the colour changes as today, and the registry value is never touched;
  - the switch lasts only the COM call (milliseconds); the measured windows were 2 to 2.5 s. This run shows whether OneNote still picks it up.

## Open questions (for the plan)

- **Unmeasured theme values:** 3 (Dark Gray), 5 (White), 0, a missing `UI Theme` (OneMore falls back to `Theme`), a policy key, high contrast. OneMore's comments list Colorful as 0; we measured Colorful as 7 on this machine. The plan decides how each is treated.
- **Alternative to theme detection:** set the value to 1 whenever it isn't 1, without reading the theme. Simpler, but its effect under a light theme is unmeasured.
- **OneMore's rule for 6** (`Office.cs`, `IsBlackThemeEnabled`): 6 also needs `DarkModeCanvasLightsOn` not 1, as our rule says.
- **Not measured under the switch:** span colours, `QuickStyleDef fontColor`, highlight colours, table shading, cloud notebooks.

## Boundaries

- Only `UpdatePageContent` calls: page writes and restore. Hierarchy writes, reads and exports send no page text. `create_page` makes no `UpdatePageContent` call (`CreatePageUseCase`).
- `delete_page_content` is a page write too (`ComGateway.DeletePageContentAsync`), but it sends no colours. Whether it changes the colours left on the page in dark mode is unmeasured. Out of scope unless the plan's live run shows it does.
- No change to what is sent: no compensation, no colour rewriting.
- Never leaves the user's value changed: restore in a `finally` on the STA thread, plus the start-up marker.
- No `NavigateTo` and nothing about the white box on screen: that is ticket 62.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Com/ComGateway.Writes.cs` (`UpdatePageContentAsync`, `DeletePageContentAsync`), `src/OneNoteMcp.Com/ComGateway.cs` (`GatewaySettings`, abandoned workers)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` (`UpdatePageContentWrite.CallAsync`), `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs`, `src/OneNoteMcp.Core/Writes/WriteLock.cs`, `src/OneNoteMcp.Core/Writes/WritePipeline.cs`
- `src/OneNoteMcp.Core/Settings/SettingsStore.cs`, `SettingsSnapshot.cs`; `src/OneNoteMcp.Server/Cli/UninstallCommand.cs`
- Spine: AD-3, AD-7, AD-9, AD-10, AD-14, AD-18, AD-19
- OneMore `Helpers/Office/Office.cs` `IsBlackThemeEnabled` (same dark rule; read, not copied)

## Notes

- Filed 2026-12-03 from spike 53; Phill chose the design in the Inbox. Split on 2026-12-03 after the final review: the on-screen bounce moved to ticket 62. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`).
- Measured: the colour change, the dark rule's values 4, 6 (with Windows dark) and 7, `DarkModeCanvasLightsOn` read live by OneNote, `#538135` kept with the server's switch. Inferred: compensating can't work.
