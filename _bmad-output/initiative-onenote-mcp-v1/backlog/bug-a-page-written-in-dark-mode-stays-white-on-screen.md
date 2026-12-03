---
id: 62
type: bug
title: "A page written in dark mode stays white on screen"
parent: none
covers: [R4]
after: [59]
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# A page written in dark mode stays white on screen

## Description

Ticket 59 switches OneNote's page background to light for a write call and back. When the written page is on screen, the box OneNote rewrote while the page was light stays drawn white after the switch back; the rest of the page stays dark (2026-12-03, measured, watched by Phill, `MCP Test Throwaway Content`).

What was tried, each about 2.5 s after a light write (measured):

- `RedrawWindow` on OneNote's window: didn't clear it.
- Three Windows messages to that window (`WM_THEMECHANGED`, `WM_SETTINGCHANGE` "ImmersiveColorSet", `WM_SYSCOLORCHANGE`): none cleared it.
- `NavigateTo` the same page: didn't clear it.
- Showing another page and coming back (two `NavigateTo` calls about 0.8 s apart): cleared it.

Phill's decision (Inbox, 2026-12-03): when the written page is on screen, the server bounces it: it shows another page in that window and the written page again.

## Prerequisite: spine change, reviewed by Phill before the build

- **AD-11** says `NavigateTo` is called only when the user asks. The bounce is an exception the spine must record, with its limits.
- **CLAUDE.md**, "Calls the user sees", says the same. It needs the same exception.

## Acceptance Criteria

Expected: after a page write or restore in which ticket 59 switched the background, when the written page is the current page of a OneNote window (`Window.CurrentPageId`), the server shows another page in that window and then the written page again. When the page isn't on screen, nothing is shown. A failed bounce warns; it never fails the write, which has already succeeded.

Verify: unit tests with a fake gateway: bounce only when the page is on screen and the switch ran; nothing when the setting is off; a failed first or second `NavigateTo` gives a warning and the write's result stands. Live, with Phill watching in dark mode: after a write to the page on screen, no white box is left, and the written page is the one shown.

## Open questions (for the plan, each to settle or carry into criteria)

- **Which other page:** a sibling, the section, or something else? What if the section has one page?
- **Second `NavigateTo` fails:** the user is left on another page. Say so in the warning, with the page's ID.
- **Failure handling:** a warning, not a failure (above); the plan names the warning code (a new code changes the result envelope, AD-9, AD-14).
- **Lock and deadline:** inside the write lock and the write's deadline, or after it?
- **Timing:** only "about 2.5 s after the write, two calls 0.8 s apart" was measured. Whether it works sooner, or with no gap, is unmeasured.
- **Focus:** AD-11 makes no promise about keyboard focus or which window is in front. The bounce must not either.
- **Other OneNote windows** showing the same page: unmeasured.
- **Scroll position** after the bounce: unmeasured.
- **A page not on screen** shows no white box: inferred, not measured.

## Boundaries

- Only after a write in which ticket 59's switch ran.
- No change to the write itself or to the colours.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Com/Interop/IWindow.cs`, `IWindows.cs` (`CurrentPageId`, `NavigateTo`)
- `src/OneNoteMcp.Core/Writes/WritePipeline.cs` (the lock and deadline)
- Spine: AD-9, AD-11, AD-14; CLAUDE.md "Calls the user sees"
- Ticket 59 (the switch)

## Notes

- Filed 2026-12-03, split from ticket 59 after the final review of spike 53's tickets. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`). Phill's screenshots of the white box aren't committed: they show private notebook names.
