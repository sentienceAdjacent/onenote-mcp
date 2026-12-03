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

With OneNote showing pages dark, OneNote changes many colours that `update_page_content` or `restore_from_journal` sends, and stores the changed colour for good (2026-12-03, measured, `MCP Test Throwaway Content`, OneNote 16.0.20625.20174). For example, `#538135` is stored as `#7BB955` and `#C00000` as `#9C0000`; some colours are kept. An unchanged resend changes them too, and a box is always sent whole, so editing one line in a box changes every coloured line in it. OneNote decides by its page background: dark when Office's theme (`HKCU\Software\Microsoft\Office\16.0\Common\UI Theme`) is 4 (Black), or 6 (Use system setting) with Windows `AppsUseLightTheme` 0, and `HKCU\Software\Microsoft\Office\16.0\OneNote\General\DarkModeCanvasLightsOn` isn't 1. OneNote reads that last value at each write: set to 1 by the server, a write kept every colour (measured, three times). Compensating can't work, and colours in span HTML are changed too (measured).

Phill's decisions (Inbox, 2026-12-03): exact colours come first; the fix is automatic and on by default, with a setting to turn it off. When the page being written is on screen, OneNote leaves the rewritten box drawn white after the switch back. Of a window repaint, three Windows messages, `NavigateTo` the same page, and showing another page and coming back, only the last cleared it (watched by Phill), so the server bounces the page then.

## Acceptance Criteria

Expected: before step 7 of a page write, and before `restore_from_journal`'s `UpdatePageContent`, when OneNote's page background is dark (the rule above), the server sets `DarkModeCanvasLightsOn` to 1 for the COM write call only, then restores the value it read, under the write lock. A marker file written before the change and removed after lets the next start put a value left changed back. When the written page is the current page of any OneNote window (`Window.CurrentPageId`), the server then shows another page in that window and the written page again. That's an exception to AD-11's "NavigateTo only when the user asks", recorded in the spine. A setting turns all of this off. Colours the write sends come back as sent.

Verify: unit tests with a fake registry and gateway cover the dark rule (4; 6 with Windows dark; 4 with the value already 1; 3, 5, 7; a missing value), the value restored after a write that throws, the marker recovery at start, the bounce only when the page is on screen, and the setting off. Live, with Phill watching in dark mode: `#538135` and `#C00000` written to a page not on screen and to the page on screen both come back as sent; the on-screen page shows no white box afterwards; the registry value ends as it started.

## Boundaries

- Only page writes and restore; hierarchy writes, reads and exports send no page text.
- No change to what is sent: no compensation, no colour rewriting.
- Never leaves the user's value changed: restore in a `finally`, plus the start-up marker.
- Not measured, for the plan: Dark Gray (3) and White (5), a policy key, high contrast, other OneNote windows, the scroll position after a bounce.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` (`UpdatePageContentWrite.CallAsync`), `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs` (its `UpdatePageContentAsync`), `src/OneNoteMcp.Core/Writes/WritePipeline.cs` (the lock)
- `src/OneNoteMcp.Com/Interop/IWindow*.cs` (`CurrentPageId`, `NavigateTo`)
- Settings: the server's settings store (`SettingsWriter`)
- AD-3 (STA thread), AD-7 (write pipeline), AD-11 (NavigateTo), the settings ADs in the spine
- OneMore `Helpers/Office/Office.cs` `IsBlackThemeEnabled` (same dark rule; read, not copied)

## Notes

- Filed 2026-12-03 from spike 53; Phill chose the design in the Inbox. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`).
- Measured: the colour change, the dark rule's values 4, 6 and 7, `DarkModeCanvasLightsOn` read live, the white box and what clears it. Inferred: a page not on screen shows no white box.
