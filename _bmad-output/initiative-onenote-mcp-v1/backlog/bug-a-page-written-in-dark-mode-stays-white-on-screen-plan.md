---
title: "Show the written page again after a dark-background write"
type: 'bugfix'
ticket: '62'
created: '2026-12-03'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '8e3142539ebc4edd4e0aac80083413c1fe6a35f4'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** After a page write in which backlog 59's page-background switch was done, OneNote draws the written page white while a window shows it (measured 2026-12-03, whole page). Showing another page and then the written page clears it.

**Approach:** Build spine AD-11 "The second: the redraw bounce" as approved (2026-12-03). The spine text and ticket 62's Acceptance are the contract; this plan maps them onto code.

## Boundaries & Constraints

**Always:** bounce only after `update_page_content` succeeds with the switch done (set and put back); after the write lock is released, inside the same tool call; every window whose current page is the written page; next page in hierarchy order (subpages counted), the one before for the last page; normal per-call timeouts, a 30 s cap on the whole bounce; once a window's first `NavigateTo` ran, its second is always attempted, even after cancel; every failure is one `pageNotRedrawn` warning naming page IDs and whether a window was left on the other page; the write's result always stands.

**Never:** a bounce from `restore_from_journal`; a bounce when the switch wasn't done (not needed, set failed, put-back failed, another process's marker); a bounce inside the lock or the write's deadline; `NavigateTo` without a window; a description promising focus.

## I/O & Edge-Case Matrix

| Scenario | State | Expected |
|---|---|---|
| Page on screen | switch done, one window shows the page, section has a next page | NavigateTo(next, window), NavigateTo(page, window); no warning |
| Last page | page is last in section | NavigateTo(previous), then page |
| Two windows | both show the page; a third shows another page | both bounced, third untouched |
| One-page section | window shows the page; parent has another section not passed over | NavigateTo(neighbour section, window), NavigateTo(page, window); no warning |
| One-page section, no neighbour | only passed-over sections or groups | no NavigateTo; `pageNotRedrawn` |
| Not on screen | no window shows the page | only the windows read; no warning |
| Switch not done | outcome without "done" (each other case) | no windows read |
| Setting off | `keepColoursInDarkMode: false` | no windows read |
| Write failed | pipeline error | error as today; no bounce |
| Windows read fails | GetWindows throws | write ok + `pageNotRedrawn` |
| Section read fails | GetHierarchy throws | `pageNotRedrawn`, no NavigateTo |
| First NavigateTo fails | | `pageNotRedrawn` (left on the page); other windows still tried |
| Second NavigateTo fails | | `pageNotRedrawn` says the window was left on the next page, naming both IDs |
| Cancel between the two | ct cancelled after first | second still attempted; warning if it failed |
| Cap reached | hangs past 30 s | remaining calls not made; `pageNotRedrawn` |
| Restore | restore with switch done | no bounce |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Writes/ColourSwitchOutcome.cs:12` -- `[Flags]` enum; `None` today means both "not needed" and "done". Add a flag (e.g. `SwitchDone = 4`); `ColourSwitchWarnings.For` (:44) maps no warning for it.
- `src/OneNoteMcp.Com/DarkMode/DarkModeSwitch.cs` -- `Around` (:95): set the new flag only when `ours` was set and `PutBack` succeeded after a call that returned (the `finally`, ~132-150). Busy retries rerun the delegate (`ComGateway.Writes.cs:291-319`): the last attempt's outcome wins.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `UpdatePageContentWrite.CallAsync` (792-803) gets the outcome; expose it, and the owning section (`section`, :70, set at :109), as properties like `JournalEntryId`.
- `src/OneNoteMcp.Core/UseCases/UpdatePageContentUseCase.cs:33-35` -- the bounce goes between `pipeline.RunAsync` and `new ToolSuccess`; merge its warning after the write's.
- `src/OneNoteMcp.Core/UseCases/NavigateToUrlUseCase.cs:90-131` -- post-pipeline pattern (`LandingAsync`, catch `OneNoteException`/`OperationCanceledException`, never throw).
- `IOneNoteGateway.cs` -- `GetWindowsAsync` (:95, `OneNoteWindow` with `PageId`, `Handle`; `OneNoteWindow.HandleOf`), `NavigateToAsync(pageId, "", window, ct)` (:60), `GetHierarchyAsync(sectionId, HierarchyScope.Pages, ct)` (:18; pages in order with `pageLevel`).
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- add `PageNotRedrawn`.
- `CancellationToken.None` pattern: `LockAndDeadline.cs:44`, `QuickFilingUseCase.cs:242`.
- Docs: `UpdatePageContentTool.cs:38`, `plugin/skills/guide/SKILL.md` (:63, warnings ~284), `references/page-writes.md:51`.
- Tests: `FakeGateway.cs` (Windows, WindowsFailure, NavigateCalls, NavigateFailure, OnNavigateCall, HierarchyXml, UpdateOutcomes), `UpdatePageContentToolTests.cs` (fixture ~1850, helpers 1914-1930, colour test 129-145), `NavigateToUrlToolTests.cs` (model), `RestoreFromJournalToolTests.cs` (~996), `DarkModeSwitchTests.cs` and `ComGatewayDarkModeTests.cs` (asserts of `None` where the switch was done).

## Tasks & Acceptance

**Execution:**
- [x] `ColourSwitchOutcome.cs`, `DarkModeSwitch.cs` -- add the "done" flag; update the switch tests that expect `None` for a done switch -- the bounce needs to tell done from not needed.
- [x] `PageWrite.cs` -- expose the outcome and the section ID from `UpdatePageContentWrite` -- the use case reads them after the pipeline.
- [x] new `src/OneNoteMcp.Core/UseCases/RedrawBounce.cs` -- the bounce per AD-11 and the matrix; a 30 s cap token not linked to the client's; the second call of a window on that cap token only; delay-after-write and gap as internal constants (both 0) so the live check can set them -- one place for the rule.
- [x] `UpdatePageContentUseCase.cs` -- run it after `RunAsync` when the flag is set; append its warning.
- [x] `ToolWarnings.cs` -- `PageNotRedrawn` with message and userAction ("switch to another page and back").
- [x] `UpdatePageContentTool.cs`, `SKILL.md`, `page-writes.md` -- the spine's description sentence and the warning row; no "user-visible" label.
- [x] Tests -- new `RedrawBounceTests.cs` covering every matrix row; a restore test that never bounces; updated switch tests.

**Acceptance Criteria:**
- Given the matrix rows, when the unit tests run, then each behaves as listed.
- Given dark mode and the written page on screen, when the live check writes to it, then no white is left and the written page is the one shown; if white remains, the live check sets the delay and gap (fallback 2.5 s and 0.8 s) and the spine records it.

## Design Notes

The bounce lives in Core (a use-case step), not the gateway: it is several gateway calls with its own failure rule, like `navigate_to_url`'s landing check. Considered reporting "done" by a separate gateway property; rejected for the same reason as in 59 (calls share one gateway).

Live check (hitl, Phill watching, theme 4): write to the page on screen; then the last page of a section; then a one-page section (warning); then the page open in two windows if Phill wants. Ask before each.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Implementation Notes

- 2026-12-03: `ColourSwitchOutcome.SwitchDone = 4`, set by `DarkModeSwitch.Around` when its own switch was set and `PutBack` returned true after a call that returned (this includes a value the user changed during the call and a call over 10 minutes, where `PutBack` leaves the value but reports success; the bounce is harmless there). `UpdatePageContentWrite` exposes `ColourSwitch` and `SectionId` (the owning section from step 3).
- `RedrawBounce` (Core/UseCases): windows read and section read on the client token linked to the 30 s cap; a window's first `NavigateTo` on the linked token, its second on the cap token alone. A first call that OneNote refused (an error that isn't a timeout, cancel or `outcomeUnknown`) skips that window's second call (the window didn't move); a first call that timed out, was cancelled or hit the cap still gets its second call, unless the cap has run out. A client cancel before a window's first call stops the remaining windows. `DelayAfterWrite` and `Gap` are `internal static readonly TimeSpan.Zero` (static readonly rather than const, so the `> Zero` checks don't trip unreachable-code warnings).
- The cap is a constructor argument (tests use 100-200 ms); `UpdatePageContentUseCase` takes an optional `RedrawBounce` (DI leaves it null and the use case builds one on the write's gateway).
- `pageNotRedrawn`'s message names page IDs (none without a read grant) and, after a neighbour-section bounce, that section's ID, named either way (section IDs only, AD-9); never a window handle, a name or page content. It always ends with whether a window was (or may have been) left on the other page or section; both userActions say "another page or section".
- Neighbour section (added after the live check): for the only page of its section, `RedrawBounce` calls `GetHierarchyParentAsync(sectionId)`, then `GetHierarchyAsync(parent, Sections)`, both on the linked token; `HierarchyTarget.NeighbourSection` (Xml) picks, among the parent's direct `one:Section` children not `isInRecycleBin`/`isDeletedPages`, `encrypted` or `locked`, the nearest after the page's own, else the nearest before (section groups, the recycle bin among them, aren't entered). An empty parent ID, a failed or unparsable read, or no such section gives `pageNotRedrawn` with no `NavigateTo`. Each window then gets `NavigateTo(sectionId)` then the page, under the same first/second-call rules. `FakeGateway` gained `ParentCalls` and `OnGetHierarchyParent`.
- Rows decided by the use case (switch not done, setting off, write failed, restore) are tested in `UpdatePageContentToolTests` and `RestoreFromJournalToolTests`; the rest in `RedrawBounceTests`.
- Live check, 2026-12-03, Office theme Black (4), Phill watching, dev build of 550e756:
  - Page on screen, last page of its section: one green line written; the bounce showed the page before it, then the page. 1.4 s for the whole call. No `pageNotRedrawn`; the window ended on the written page; registry back to 0. Phill: dark, no white left. So `DelayAfterWrite` and `Gap` stay 0.
  - Only page of a new section: `pageNotRedrawn` (no other page to show first; no window left elsewhere); the window stayed on the page; registry back to 0. Phill: the page stayed white, as the warning says.
  - Same page again (Phill's note that clicking the page cleared check 2's white): wrote check 3 to Only page (`pageNotRedrawn`), waited 5 s, `navigate_to` Only page itself: still white; clicking the page also didn't clear it this time. Showing a page in another section and then Only page did (Phill). So a one-page section's only cure is another section.
  - Neighbour section (Phill chose the other-section bounce for a one-page section): wrote check 4 to Only page (`pageNotRedrawn`), waited 3 s, `navigate_to` with the Run section's ID (OneNote opened Run on its last-viewed page, the second Backlog 59 check), then at once `navigate_to` Only page. Phill: dark, no white. So a section ID is enough; the server needn't read the other section's pages.
  - Neighbour-section bounce, built (870c805's spine, code after it), 2026-12-03 22:06: wrote check 5 to Only page (the last section, so the bounce went to the section before it, Probe 56). 1.2 s, no `pageNotRedrawn`, window ended on Only page, registry 0. Phill: dark, no white, and Probe 56 flashed. (A first try was refused `StaleWrite`: the page changed while Phill opened it; retried with a fresh read.)
  - Two windows: skipped by Phill (unit tests cover the per-window loop).
  - Every write also warned `readBackDiffers` on the style (OneNote adds font defaults; the side finding from 59, for ticket 60).
  - Spine AD-11 Timing and the Deferred row record the result.

## Plan Change Log

- 2026-12-03, after the live check (Phill, Inbox): the only page of a section bounces through a neighbour section (spine AD-11 Neighbour section, approved with Fable's 11 fixes). Matrix rows for the one-page section replaced; tasks below added.

**Added tasks:**
- [x] `RedrawBounce.cs` -- neighbour section: `GetHierarchyParentAsync(sectionId)`, then `GetHierarchyAsync(parent, Sections)`; among direct `one:Section` children not in the recycle bin, not `encrypted`, not `locked`, the nearest after, else before; `NavigateToAsync(sectionId, "", window)` then the page; failures per AD-11, the warning naming the section ID even without a read grant; messages and userAction say "another page or section".
- [x] Tests -- neighbour after, before, passed-over (recycle bin, encrypted, locked, group), none, parent read fails, section read fails, first/second NavigateTo fails, no read grant names the section ID only.
- [x] Docs -- tool description, SKILL.md, page-writes.md: "(for the only page of a section, a neighbouring section)".
- [x] Implementation Notes -- replace "no section ID" in the `pageNotRedrawn` note.

## Review Triage Log

### Pass 1 (quick lens, 2026-12-03): medium 1, low 3, false 1

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | `pageNotRedrawn` names the neighbour page's ID after a write without a read grant | medium | patch | PageWrite.NamesIds (PageWrite.cs:98,118) withholds IDs without a read grant (AD-21); RedrawBounce's messages name `other`. |
| 2 | Live-check AC unmet | false | reject | The live check is the hitl step after review. |
| 3 | SKILL.md row omits the windows-read-failure case | low | patch | RedrawBounce warns when GetWindows fails; direct wording fix. |
| 4 | `<param name="bounce">` doc line after the attribute | low | patch | Detached doc comment; move it. |
| 5 | Warning reasons wrong after a client cancel or a closed window | low | patch | Stopped() reports only the cap; InvalidArgument from a closed window reads as "stayed on the page". Message-only fix. |
