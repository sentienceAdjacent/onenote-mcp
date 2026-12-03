---
id: 62
type: bug
title: "A page written in dark mode stays white on screen"
parent: none
covers: [R4]
after: [59]
assignee: ""
refined: true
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

Expected (spine AD-11, the redraw bounce; Phill's choices, Inbox, 2026-12-03):

- After `update_page_content` succeeds and the gateway reports 59's switch done, the use case reads the windows after the write lock is released. For every window whose current page is the written page, it calls `Window.NavigateTo` with the next page in the section (hierarchy order, subpages counted; the one before when the written page is last), then the written page.
- No bounce: setting off, switch not done (not needed, set failed, put-back failed, another live process's marker), write failed or `outcomeUnknown`, no window showing the page, and `restore_from_journal` (its page is always new).
- With no other page in the section, it calls `Window.NavigateTo` with a neighbour section's ID (found through the section's parent, then one section-scope read of that parent; among the sections directly in it that aren't passed over, the nearest after the page's own, else the nearest before; recycle-bin, password-protected and locked sections passed over; section groups not entered), then the written page. With no such section, the window gets no bounce, and the result warns `pageNotRedrawn`.
- Any failure in the bounce gives one `pageNotRedrawn`, naming the page IDs (none without a read grant), the neighbour section's ID when one was used, and whether a window was left on the other page or section. The other windows are still tried, and the second `NavigateTo` of a window is always attempted after its first, even on cancel. Each call has the normal per-call timeout, and the whole bounce has a 30 s cap. The write's result stands.
- The `update_page_content` description, the guide skill and `page-writes.md` say that when OneNote's page background is dark and the page is on screen, the server shows the next page (for the only page of a section, a neighbouring section) and then the written page again.

Verify: unit tests with a fake gateway, covering:
- bounce only when the switch was done and a window shows the page;
- every window showing it bounced;
- next page, and the one before for the last page;
- a one-page section bounces through the neighbour section; with none (or only passed-over ones) it warns;
- the setting off, and each switch outcome other than done, gives no bounce;
- restore never bounces;
- a failed windows read, section read, parent read or section-scope read, first or second `NavigateTo`, and the cap each give one warning, the write standing, and the second call attempted after a first;
- cancel between the two calls still attempts the second.

Live, with Phill watching in dark mode:
- after a write to the page on screen, no white is left, and the written page is the one shown;
- the bounce is tried at once with no gap; if white remains, the live check sets the delay after the write and the gap between calls (fallback 2.5 s and 0.8 s), and the spine records it.

## Still open (measured in the live check, or when a user meets them)

- Timing: settled, the bounce clears the page at once with no gap (live check, 2026-12-03).
- Scroll position after the bounce; a second window showing the page; the cursor while typing on the page; the neighbour page, or the neighbour section's last-viewed page, marked read; the section tabs scrolling; a cloud neighbour page or section not yet downloaded; a neighbour section with no pages; a notebook whose other sections are all in section groups; a write by another process during the bounce (spine Deferred).

## Boundaries

- Only after an `update_page_content` write whose switch was done.
- No change to the write itself or to the colours.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Com/Interop/IWindow.cs`, `IWindows.cs` (`CurrentPageId`, `NavigateTo`)
- `src/OneNoteMcp.Core/Writes/WritePipeline.cs` (the lock and deadline)
- Spine: AD-9, AD-11, AD-14; CLAUDE.md "Calls the user sees"
- Ticket 59 (the switch)

## Notes

- 2026-12-03, after 59's live check (measured, watched by Phill): with 59's switch lasting only the call, three writes to the page on screen turned the whole page canvas white, not one box; Phill's own switch away and back cleared it. Phill's choices (Inbox): next page in the section (the one above if last; one page: no bounce, warning); after the lock, own timeout; every window showing the page; warning `pageNotRedrawn` naming both page IDs. The spine change records them.
- 2026-12-03, 62's live check (measured, watched by Phill): the bounce cleared the page at once with no gap; the only page of a section stayed white, and neither `NavigateTo` of the same page nor a click cleared it, while showing another section did, also by `NavigateTo` of the section's ID alone. Phill chose the neighbour-section bounce (Inbox); the spine records it.
- Filed 2026-12-03, split from ticket 59 after the final review of spike 53's tickets. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside this ticket). Phill's screenshots of the white box aren't committed: they show private notebook names.
