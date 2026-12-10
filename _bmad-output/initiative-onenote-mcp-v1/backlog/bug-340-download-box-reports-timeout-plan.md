---
title: 'A move that hits OneNote''s "hasn''t finished downloading" box reports a timeout'
type: 'bugfix'
ticket: '340'
created: '2026-12-10'
status: 'built'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-round-2-external-and-structural/spike-write-probes-part-3-exports-move-merge-and-recycle-bin-restore-findings.md'
---

# Bug #340: a move that hits OneNote's "hasn't finished downloading" box reports a timeout

Phase 1 only: this is the plan. No product code is written yet.

## Problem

In the 2026-12-10 integration run, `MoveHierarchyObjectIntegrationTests.OtherNotebook_ASectionIntoAGroupInTheThrowaway_…` moved a freshly made section from MCP Test into a section group of the local throwaway notebook. OneNote showed a modal box: "The following section hasn't finished downloading. If you continue, some of its contents may not be copied to the new location." (Continue / Cancel). The tool returned `Timeout`. The next test (soft delete L9, a new gateway in the same run) failed with `0x80042030` while the box was still up.

A `Timeout` tells the user nothing: they don't know a box is waiting for them. The ticket asks for `ModalDialogOpen`, whose `userAction` tells them to answer the box in OneNote.

Verify (ticket): a live move with that box up returns `ModalDialogOpen`, not `Timeout`.

## What the code does today (verified by reading, 2026-12-10, branch base `113be3f`)

1. **The move sends one blocking call.** `MoveContainerWrite.CallAsync` (`src/OneNoteMcp.Core/Writes/MoveContainerWrite.cs`) sends one `UpdateHierarchy` of the new parent's XML through `ComGateway.UpdateHierarchyAsync` (`src/OneNoteMcp.Com/ComGateway.Writes.cs`), a `CallKind.Write`. Page moves (`MovePageWrite`), restores (`RestoreFromRecycleBinWrite`), merges (`MergeSectionsAsync`) and exports (`PublishAsync`) go through the same `RunAsync`.
2. **The box doesn't return an error; it blocks the call.** OneNote raises the box from inside `UpdateHierarchy` and doesn't return until someone answers it. Nothing in our code sees the box.
3. **The gateway's deadline ends the wait.** `ComGateway.AttemptAsync` (`ComGateway.cs`) gives each attempt `timeouts.callSeconds` (30 s; 300 s for `Publish`, `SettingsSnapshot.cs` `Timeouts.Default`). `AwaitAsync` (`ComGateway.Activation.cs`, about line 146) sees a started call still running at the deadline, tracks it as an abandoned write (`TrackAbandonedWrite`), poisons the worker, and throws `OneNoteException(ErrorCode.Timeout, "… did not return within 30 s; the connection to OneNote was reset.")`. It never looks at why.
4. **The pipeline makes it outcomeUnknown.** `WritePipeline` step 7 treats `Timeout`, `ComUnavailable`, `Cancelled` and `0x800706BE` as ambiguous (`WritePipeline.IsAmbiguous`) and rethrows with `outcomeUnknown: true`; `ToolErrors.From` then forces `retryable: false` and the generic "Re-read, then retry if the change is absent." The write lock is kept (in the background) until the abandoned call returns or the pipeline deadline (120 s) runs out.
5. **`0x80042030` is already `ModalDialogOpen`** (`HResultMap.cs`, row `0x80042030`), retryable by default (`ToolErrors.IsRetryable`), `userAction` "Close the open dialog in OneNote, then retry." That only fires when OneNote *returns* the code, which it does for some calls made while a box is up, not for the call that raised the box.
6. **While the abandoned write is outstanding, the next write in the same server process is `ComBusy`**, before it reaches COM (`ThrowIfWriteOutstanding`, `LockAndDeadline.ThrowIfAbandonedWriteOutstanding`), with "Wait for OneNote to finish what it is doing, then retry." So in the real server the user would see `ComBusy`, not `0x80042030`, on the next write. The integration run saw `0x80042030` because each test builds its own gateway (`MoveHierarchyObjectIntegrationTests.StartAsync`).

## Root cause

- **The spine says Timeout on purpose** (verified, spine AD-3 "Modal dialogs"): "A move can raise OneNote's own dialog and block (spike 3.1 Implications 5 and 16): a local section moved to another notebook's root raised 'hasn't finished downloading' first … A move keeps the 30 s call limit; a blocked one is `Timeout` with `outcomeUnknown`." And: "Two dialogs block the call instead of returning an error … Each surfaces as `Timeout`." So the code matches the spine; the ticket changes the spine's rule.
- **Why OneNote shows the box for a local section isn't known** (verified, spike 3.1 findings, "The M3 dialog on a local notebook": "The cause wasn't found"). Spike 3.1 M3 saw it once, moving a local section to another local notebook's *root*; today it showed for a move into a *group*, which in M3 had run clean in 173 ms. Both sections were made by the run seconds before the move (inferred from the test code: `CreateSectionAsync` + `CreatePageAsync`, then a 2 s delay). That a section just made through COM isn't "fully loaded" yet is a guess, not measured.
- **What the user's answer does** (verified, spike 3.1 M3, one run): Phill clicked Continue; the call returned `0x80042004` after 55,339 ms, and **a copy of the section with a new ID was left in the target**, while the original stayed where it was. Cancel was never tried. So after a timeout the outcome is truly unknown: nothing, a full move, or a stray copy. `outcomeUnknown: true` must stay.

## What a follow-up COM probe could and couldn't tell us (verified from the spine, AD-3 "Modal dialogs")

The ticket suggests: after a timeout, send a cheap COM call; `0x80042030` means a box is up. The evidence says that's unreliable:

- Under File > Options, `GetHierarchy`, `GetPageContent`, `FindPages`, `DeletePageContent`, `CreateNewPage`, `OpenHierarchy`, `DeleteHierarchy`, `Publish`, `MergeSections`, `SyncHierarchy` and `CloseNotebook` all went through. Only `UpdatePageContent` and `UpdateHierarchy` returned `0x80042030` (spikes 2.2, 5.1, 3.1, 4.1).
- Under this box, `DeleteHierarchy` returned `0x80042030` (today's run). Whether a read does is unknown.
- The only calls known to return `0x80042030` are writes. A write can't be a probe: it would change something, and AD-3 refuses every write while the abandoned one is outstanding.

So a read probe may say "no box" while one is up. **Recommended instead: look at OneNote's windows, not COM** (Option B below).

## Design options

**A. Keep `Timeout`, improve its words.** Add "OneNote may be showing a box that waits for an answer" to every write `Timeout`. Cheap and no new detection, but it's a guess on every timeout, and the ticket asks for `ModalDialogOpen`.

**B. At the deadline, check OneNote's windows for a modal box (recommended).** When a started call outlives its deadline (the hang branch of `AwaitAsync`), before throwing, ask the process probe whether an `ONENOTE.EXE` in this session is showing a modal box. Yes: throw `ModalDialogOpen` instead of `Timeout`; everything else in the hang path stays (worker poisoned, write tracked as abandoned, lock kept until it returns). No, or can't tell: `Timeout` as today.
- *How to tell* (inferred from how Win32 modal boxes work, to be confirmed live): a modal box is a visible top-level window owned by another OneNote window, and that owner is disabled while the box is up. The check uses `EnumWindows`, `GetWindowThreadProcessId`, `IsWindowVisible`, `GetWindow(GW_OWNER)` and `IsWindowEnabled` only. It never reads window text (the box names the section, and AD-9 messages carry IDs only), never changes focus or a window, and never touches COM. (Correction, Fable F7: `ProcessProbe` didn't enumerate OneNote's windows before; it read `Process.MainWindowHandle` and only asked `EnumWindows` whether any window was visible at all. The per-window walk and its `user32` imports are new.)
- *Fails safe*: any doubt (a window that can't be read, no windows visible from this desktop) is "can't tell", which keeps today's `Timeout`. Nothing gets worse.
- *Covers every blocking call*, not just the move: `UpdateHierarchy` (moves, restores, renames), `MergeSections`, `Publish` (run 012's "can't be saved as .onepkg" box timed out after 300 s; spine AD-11), `CloseNotebook`'s "syncing changes" box, `NavigateToUrl`'s Security Notice, and dialogs nobody has met yet.

**C. Also check early, while the call runs.** Poll the window check every second or two while a call runs, and give up with `ModalDialogOpen` once a box has been up for a few seconds, instead of waiting 30 s (300 s for `Publish`). Faster for the user, but it abandons calls that would have finished: the cloud close's "syncing changes" box closed by itself and the call returned ok in 7.1 s (spike 4.1 C2 C). Not taken (Phill, Q1).

**D. Refuse before COM.** As `publish` refuses a notebook holding a section with `areAllPagesAvailable="false"` (AD-11), refuse a cross-notebook move of such a section. Not recommended now: nothing shows today's section had that flag, and the cause isn't known (Root cause). The live check records the flag so this can be decided on evidence.

**E. Keep waiting while the box is up.** At the deadline, if a box is up, keep waiting for the user's answer, so the call's real result comes back. Rejected: the model is blocked meanwhile and can't tell the user that a box is waiting, and the user may never look at OneNote.

## Recommended design (Option B)

### The error the caller gets

- `code: ModalDialogOpen`, no `hresult` (OneNote never returned one).
- For a write: `outcomeUnknown: true`, so `retryable: false` (`ToolErrors.From`). For a read or a connect: `outcomeUnknown` absent, retryable as today's `ModalDialogOpen`. For an app-state call: left to its pipeline (Fable F3, below).
- `message`: "{method} did not return within {n} s; a box is open in OneNote, which may be why. The connection to OneNote was reset." (Fable F5: a box being open doesn't prove it blocked the call) plus the operation's journal note where it adds one (`MoveContainerWrite.FailureNote`). IDs only, never a name.
- `userAction` (covers the unknown outcome, so `UserActionCoversUnknownOutcome` is set): "OneNote is showing a box that waits for an answer, and this change waited on it. Ask the user to answer the box in OneNote. Then re-read before anything else: the change may have been made, partly made (a move answered with Continue has left a copy with a new ID in the new place while the original stayed put), or not made. Retry only if the re-read shows it absent." Built wording (Phill, Q4 a; Fable F10): `ModalBox.WriteUserAction` in `src/OneNoteMcp.Core/ModalBox.cs`; it says what Continue left in M3 and never mentions Cancel.

### Where outcomeUnknown comes from

As built (Fable F3): the gateway sets `outcomeUnknown: true` itself only for a hung **write**, the one kind it tracks as abandoned (`ComGateway.Activation.cs`, the hang branch). For an app-state call it leaves the decision to `AppStatePipeline`, which marks a state change unknown only when `OutcomeMayBeUnknown`. Every hung call carries `OneNoteException.CallHung`, and `IsAmbiguous` finds it through the inner-exception chain, so a rewrap can't hide it. It can't rely on the pipelines: they mark only `Timeout`, `ComUnavailable`, `Cancelled` and `0x800706BE` as ambiguous, and the operations' own catch blocks (`MoveContainerWrite`, `MovePageWrite`, `MergeSectionsWrite`, `RestoreFromRecycleBinWrite`, `HierarchyWrite`, …) rewrap the error copying `ex.OutcomeUnknown` before the pipeline sees it (verified: every `new OneNoteException(ex.Code, …)` in `src/` passes `ex.OutcomeUnknown` or sets it true). `WritePipeline.IsAmbiguous` also gains `|| exception.OutcomeUnknown`, so every caller of it (`AppStatePipeline`, `CloseNotebookUseCase`, `CreatePageUseCase`, `CreateHierarchyUseCase`, `CreateCloudNotebookWrite`, `MergeSectionsWrite`, `RestoreFromJournalUseCase`, `OpenPackageUseCase`, `RestoreFromRecycleBinUseCase`) treats it as the ambiguous failure it is.

### Places that read `ModalDialogOpen` as "nothing happened" (must change)

- `CloseNotebookUseCase`: as Fable F9 found, gating the "still open" branch (about line 239) would be dead code, since a hung close is caught by the `IsAmbiguous` branch first (about line 225). The fix is in that branch: it now keeps `ex.OutcomeUnknown` and, for a hung close behind a box, the box advice. `CloseNotebookToolTests` drives the real path.
- `RestoreFromJournalUseCase.OneNoteMayHaveRefusedFiles`: excludes `ModalDialogOpen` already, and `IsAmbiguous` excludes unknown outcomes; no change, but a test pins it.
- Build step: grep `ModalDialogOpen` in `src/` once more and check each branch.

## Files to change

| File | Change |
|---|---|
| `src/OneNoteMcp.Com/IProcessProbe.cs` | New `bool? IsOneNoteShowingModalBox()` on `IProcessProbe`, default `null` (can't tell). `ProcessProbe` implements it with the window calls above, plus a pure `internal static bool? HasModalBox(IReadOnlyList<WindowFacts>)` that the unit tests drive. New `user32` imports. Never throws. |
| `src/OneNoteMcp.Com/ComGateway.Activation.cs` | In `AwaitAsync`'s hang branch (started call past its deadline), before `Poison`, ask the probe, then look again whether the call returned (Fable F8); on `true`, throw `ModalDialogOpen` (outcomeUnknown for a write only, Fable F3); else today's `Timeout`. The "waiting for an earlier call" (never started) and "abandoned elsewhere" branches don't ask. `WatchAfterCancelAsync` is unchanged (the caller has already gone). |
| `src/OneNoteMcp.Com/ComGateway.cs` | Class summary (AD-3 list): the new rule. `CallKind` reaches `AwaitAsync` already. |
| `src/OneNoteMcp.Core/Writes/WritePipeline.cs` | `IsAmbiguous`: `|| exception.OutcomeUnknown`; summary's step 7 text. |
| `src/OneNoteMcp.Core/UseCases/CloseNotebookUseCase.cs` | As built (Fable F9): the ambiguous branch keeps `ex.OutcomeUnknown` and the box advice; the refusal branch keeps the held-back advice (PR #353 review). The "still open" gating first planned here was dead code. |
| `src/OneNoteMcp.Core/Results/ToolErrors.cs` | No change unless Open Question 4 wants a shared constant for the new `userAction` (it could live in `HResultMap` or a new `ModalBox` class in Com). |
| `plugin/skills/guide/references/errors.md` | `ModalDialogOpen` row: it can also mean the change waited on a box and its outcome is unknown; re-read before retrying. `guide-plugin/…` is generated from it by `scripts/pack-guide.ps1 -Plugin`; regenerate rather than edit by hand. |
| `site/src/content/docs/troubleshooting.md` | Same, in plain words. |
| `tests/OneNoteMcp.Tests/…` | See Tests. |
| `tests/OneNoteMcp.Integration/…` | Optional live probe for the human's check (Live check, step 2). Opt-in, never in CI. |

No new error code and no tool-schema change: `ModalDialogOpen` and `outcomeUnknown` already exist in the contract (`tests/OneNoteMcp.Tests/Contract/tool-contract.json` lists the codes; check that it pins nothing per code about `outcomeUnknown`).

## Tests (unit, with fakes)

1. **`ProcessProbe.HasModalBox`** (pure, over window facts): an owned visible window whose OneNote owner is disabled → true; a disabled OneNote window with no owned visible window → false; an owned window whose owner is enabled (a non-modal popup, such as the QuickFiling picker) → false; an owner in another process → false; no OneNote windows readable → null.
2. **`ComGatewayLifecycleTests`**, with `TestProbe` gaining a settable modal answer and the existing hanging fake application:
   - a hung write with the probe saying true → `ModalDialogOpen`, `OutcomeUnknown` true, no HRESULT, message names the method and seconds; the worker is poisoned, `AbandonedWorkers` counts it, the next write is `ComBusy` (or `ModalDialogOpen` per Open Question 2) and `WaitForAbandonedWritesAsync` stays pending until the fake returns;
   - the same with the probe saying false, and null → `Timeout` exactly as today (regression guard);
   - a hung read with the probe saying true → `ModalDialogOpen`, not `OutcomeUnknown`;
   - a call abandoned while still queued → `Timeout` "waiting for an earlier call", and the probe is never asked;
   - `Publish` under `publishSeconds` → same mapping.
3. **`WritePipeline`**: `IsAmbiguous` is true for any exception with `OutcomeUnknown`; a step-7 `ModalDialogOpen` with `OutcomeUnknown` keeps the lock until the abandoned call settles, as a `Timeout` does.
4. **`MoveContainerToolTests`** (and one case each in `MovePageWrite`, `MergeSections` and `Publish` tool tests): a fake gateway throwing the new error → envelope `code: ModalDialogOpen`, `outcomeUnknown: true`, `retryable: false`, the new `userAction`, the journal-entry note in the message, and the cloud settle still runs on a cloud move.
5. **`CloseNotebookToolTests`**: a close hung behind a box (the real, ambiguous path) is `outcomeUnknown` with the box advice and never says "The notebook is still open"; a held-back close keeps the held-back advice.
6. **`ToolErrorsTests`**: `ModalDialogOpen` + `outcomeUnknown` + covering `userAction` keeps that action and is not retryable.

Run: `dotnet build OneNoteMcp.slnx -warnaserror`, `dotnet test tests/OneNoteMcp.Tests`.

## Live check (for the human; no build session touches OneNote)

What it proves, plainly (Fable F11): step 2 proves the **window check** on a box that can be raised every time (`Publish` into a missing folder). It does **not** prove the move case. Step 3 tries for the move's own box, which has been seen twice and can't be raised on demand; if it never shows, the ticket's Verify ("a live move with that box up returns ModalDialogOpen") stays open.

1. **Build and register.** Build the branch, register its `OneNoteMcp.exe` as `onenote-dev` (CLAUDE.md, Build, test, run), and stop the previous `OneNoteMcp.exe`. OneNote open, MCP Test open, the local throwaway `MCP Test Throwaway 1112-034716 a` open.
2. **The window check, on a box that always shows** (opt-in probe, `tests/OneNoteMcp.Integration/WriteProbes/ModalBoxProbe.cs`):
   `ONENOTE_MCP_INTEGRATION=1 ONENOTE_MCP_SCENARIO=modal-box-340 dotnet test tests/OneNoteMcp.Integration --filter FullyQualifiedName~ModalBoxProbe`
   - Step `box-facts`: records OneNote's window facts (counts only, no text). At its pause, optionally open File > Options, or ask Claude for the QuickFiling picker (Fable F6: what the picker's owner looks like is unknown), and continue; the probe records the facts and whether the check says "box". Then close what you opened.
   - Step `missing-folder`: at the pause, read the note and continue. OneNote shows a box (expected: "We couldn't find that file"). **Don't answer it.** After about 20 s the probe records the code (expected `ModalDialogOpen`, `outcomeUnknown` true, the box advice), the window facts, and a held-back second call (expected `ModalDialogOpen`, retryable, nothing sent). At the next pause, close the box, say which button and what it said, and continue; the probe records whether the abandoned call returned within 30 s and what landed.
   - Step `control`: the same publish into an existing folder: no box, `ok`.
   - Pass: the `missing-folder` row's `pass` is true and the `control` row's `pass` is true. Record the log path and rows in `## Live check findings` below.
3. **The move's box** (best effort). Through Claude with `onenote-dev`, up to five tries each, stopping at the first box:
   - a. today's case: run `MoveHierarchyObjectIntegrationTests.OtherNotebook_ASectionIntoAGroupInTheThrowaway…` alone (`ONENOTE_MCP_INTEGRATION=1`, `--filter` on that name); a box now ends the move in `ModalDialogOpen` instead of `Timeout` and the test fails at `Ok(...)`, which is the evidence;
   - b. spike 3.1 M3's case: in MCP Test, make a section with one page, then within 2 s ask Claude to move it to the local throwaway's **root**;
   - c. b with no pause.
   Before each move, ask Claude for the section's `get_hierarchy` at `self` and record `areAllPagesAvailable` (Phill, Q3: a pre-COM refusal is decided on this).
4. **When the box shows**, don't answer it for 35 s. Record the result's `code`, `outcomeUnknown`, `userAction` and seconds. While it's up, ask for any other move and record its code (expected `ModalDialogOpen`, retryable, nothing sent).
5. **Answer it**: Cancel the first time it shows, Continue the next. After each, ask Claude to re-read both parents (`get_hierarchy`, `children`) and record where the section is and whether a copy with a new ID appeared (IDs only, no names). Delete any stray copy.
6. Record the findings here, dated, and in the spine's AD-3 "Modal dialogs" bullet and its Deferred row "The #340 window check on the move's box".

## Live check findings

2026-12-10, scenario `modal-box-340` (`ModalBoxProbe`), Phill present, one run. All checks passed.

- **box-facts-idle:** windows=17 visible=1 visibleDisabled=0 visibleOwned=0, modalBox=False.
- **box-facts-open** (File > Options open): windows=21 visible=2 visibleDisabled=1 visibleOwned=1, modalBox=True. So File > Options reads as a modal box.
- **missing-folder:** `Publish(pfOneNote)` into a missing folder, 20 s limit:
  - `ModalDialogOpen` after 20,187 ms, `outcomeUnknown` true, `callHung` true, `userAction` the box advice. Message: "Publish(pfOneNote) did not return within 20 s; a box is open in OneNote, which may be why. The connection to OneNote was reset."
  - Facts with the box up: modalBox=True (the same counts as with File > Options).
  - The held-back second call: `ModalDialogOpen`, retryable, not `outcomeUnknown`.
  - The box read "Microsoft OneNote — We couldn't find that file." with a single OK button; Phill pressed OK.
- **missing-folder-after:** the abandoned call returned; modalBox=False; the missing folder was not created and no file was written.
- **control:** `Publish` into an existing folder: ok, 11,128 bytes, modalBox=False, pass.
- **The move's own "hasn't finished downloading" box:** not tried. Phill chose to skip the move tries (steps 3 to 5) and merge. The window check is proved on a real OneNote box, but still unproved on the move's box and on "OneNote is syncing changes", so #340's Verify stays open on that point, and Q3 (a pre-COM refusal) has no `areAllPagesAvailable` readings yet.

## Spine impact (done in this build)

- **AD-3, A call that times out**: a hung call with a modal box up returns `ModalDialogOpen` (window facts only, no text, never COM; "may be why"; a write's is `outcomeUnknown` with the neutral box advice; a read's or connect's is retryable; an `AppState` call's is left to its pipeline); the next non-read call while the box is up is `ModalDialogOpen`, retryable, nothing sent.
- **AD-3, Modal dialogs**: the "Each surfaces as `Timeout`" and the move bullets updated, with M3's Continue outcome and the 2026-12-10 case.
- **AD-7 step 7**: any call the gateway gave up on while it still ran is ambiguous, whatever its code.
- **AD-9 table**: `ModalDialogOpen` also covers a call that hung behind a box; never retry when `outcomeUnknown`.
- **Deferred**: new row, the window check on the move's box isn't proved live.
- The decision is in the spine's `.memlog.md` (2026-12-10, #340). No new error code; the tool contract is unchanged.

## Decisions (Phill, 2026-12-10)

1. Q1: look for the box only when the limit passes (a). No polling during the call.
2. Q2: while the box is up, the next write is `ModalDialogOpen`, retryable, never `outcomeUnknown`, nothing sent.
3. Q3: no pre-COM refusal of a not-fully-downloaded section's cross-notebook move for now; decide after the live check.
4. Q4: neutral `userAction` that says what Continue left last time; never imply Cancel is safe.
5. Q5: AD-3 rule change approved (Timeout → ModalDialogOpen for this box), plus AD-9 as planned.

## Fable review findings (all accepted, folded in)

| # | Finding | What the build did |
|---|---|---|
| F1 | Rewraps drop `userActionCoversUnknownOutcome`, so `ToolErrors` substitutes the generic text | Every rewrap that keeps `ex.UserAction` now forwards the flag: `AppStatePipeline`, `HierarchyWrite`, `MoveContainerWrite`, `MovePageWrite`, `MergeSectionsWrite` (3 sites), `RestoreFromRecycleBinWrite`, `SetPageLevelWrite`, `WriteOperation.CallNamingFailureNoteAsync` (publish, page writes), `PermanentDeleteUseCase`, `CreateHierarchyUseCase`, `OpenPackageUseCase`, `RestoreFromJournalUseCase`, `CloseNotebookUseCase`. One test per tool asserts the box advice survives (`HungBox.AssertWriteEnvelope`); a mutation check (reverting `MoveContainerWrite`'s forward) failed its test. |
| F2 | Code that branches on `Timeout` changes behaviour | `GetBinaryPageContentUseCase`: a hung read still propagates (`WasHung`). `RedrawBounce`: a hung navigate is "uncertain", not "refused". `GetWindowsUseCase`: `ModalDialogOpen` is retryable by its own row, never unknown. `CloseNotebookUseCase` sync step: a hung sync is retryable and closed nothing. Each has a test. |
| F3 | Don't set `outcomeUnknown` in the gateway for every non-read | Only a write; `AppStatePipeline` decides for app-state calls (a test compares a hung navigate's envelope with a hung `Timeout`'s). |
| F4 | Activation waits as a read | A hung connect with a box up is `ModalDialogOpen`, retryable, not unknown; tested. |
| F5 | A box present doesn't prove it blocks our call | Message: "a box is open in OneNote, which may be why". |
| F6 | Owner visibility and process; the picker's owner state | Owners that aren't visible, are enabled, or belong to another process don't count (pure `HasModalBox` tests); the picker's state is recorded by the probe's `box-facts` step. |
| F7 | `ProcessProbe` didn't enumerate windows | Claim corrected above; the per-window walk and imports are new. |
| F8 | The call may return during the check | The check runs before the worker is poisoned and the call's state is read again after it; a returned call keeps its result (tested). |
| F9 | The close "still open" change was dead code | Fixed in the real (ambiguous) branch; tested on that path. |
| F10 | Keep the advice neutral | No text mentions Cancel (tested). |
| F11 | Say what the live check proves | Live check section above. |
| F12 | Probe outside `lock(gate)`; the held-back error isn't `outcomeUnknown` | `ThrowIfWriteOutstanding` reads the count under the lock and asks the probe after it; `LockAndDeadline` asks the gateway outside any lock; both give `ModalDialogOpen`, retryable, not unknown (tested). |

## Build notes (2026-12-10)

- Build: `dotnet build OneNoteMcp.slnx -warnaserror`, 0 warnings.
- Files: `src/OneNoteMcp.Core/ModalBox.cs` (new: texts and the two errors), `OneNoteException.CallHung`/`WasHung`, `IOneNoteGateway.IsShowingModalBox` (default null), `IProcessProbe.IsOneNoteShowingModalBox` and `ProcessProbe`'s window walk, `ComGateway` (hang branch, held-back check, `IsShowingModalBox`), `WritePipeline.IsAmbiguous`, `LockAndDeadline`, the rewraps and `Timeout` branches above; docs `plugin/skills/guide/references/errors.md` (and the regenerated `guide-plugin` copy), `site/src/content/docs/troubleshooting.md`.
- Integration project: `ModalBoxProbe` (opt-in, not run by the build), `ProbeSession.CreateSideGateway` gains `publishSeconds`, `PinnedOneNoteProbe` passes the window check through.

## PR #353 review fixes (Phill, 2026-12-10)

Fable reviewed the build; Phill picked these (6, a time bound on the window check, was declined):

1. The spine (AD-3, the Deferred row) and the memlog claimed a live proof that hasn't happened: now "to be proved live". The AD-3 "Two dialogs block the call" bullet now says the window check is unmeasured for both boxes, "OneNote is syncing changes" included. The memlog is append-only, so a correcting entry follows the original.
2. A hung `AppState` call that its pipeline marks `outcomeUnknown` kept the generic re-read text: `AppStatePipeline` now gives it `ModalBox.WriteUserAction` with the covers flag (test: `NavigateToToolTests`).
3. The sentence about what Continue left after a section move now goes to moves only (`ModalBox.MoveUserAction`, via `ModalBox.MoveAdvice` in `MoveContainerWrite` and `MovePageWrite`); every other hung write, a close included, gets `WriteUserAction` without it (tests: the move tests, `ModalBoxTests`, `CloseNotebookToolTests`).
4. The guide's error page and the site's troubleshooting page match the code's hedge ("may be why"); the guide plugin is regenerated.
5. `LockAndDeadline`: the other process's pending-write branch asks about a box too: box up gives the held-back `ModalDialogOpen` (retryable, not unknown), else `ComBusy` as before (test: `PendingWritesTests`).
7. Stale text fixed: this plan's "Files to change" (the check runs before `Poison`; the close fix) and `AppStatePipeline`'s summary.
8. `CloseNotebookUseCase`'s refusal branch keeps `ModalBox.HeldBackUserAction` when the gateway's held-back refusal fires (test: `CloseNotebookToolTests`).
