---
title: 'A move that hits OneNote''s "hasn''t finished downloading" box reports a timeout'
type: 'bugfix'
ticket: '340'
created: '2026-12-10'
status: 'planned'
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
- *How to tell* (inferred from how Win32 modal boxes work, to be confirmed live): a modal box is a visible top-level window owned by another OneNote window, and that owner is disabled while the box is up. The check uses `EnumWindows`, `GetWindowThreadProcessId`, `IsWindowVisible`, `GetWindow(GW_OWNER)` and `IsWindowEnabled` only. It never reads window text (the box names the section, and AD-9 messages carry IDs only), never changes focus or a window, and never touches COM. `ProcessProbe` already enumerates OneNote's windows for AD-3's open-window check, so this sits beside it.
- *Fails safe*: any doubt (a window that can't be read, no windows visible from this desktop) is "can't tell", which keeps today's `Timeout`. Nothing gets worse.
- *Covers every blocking call*, not just the move: `UpdateHierarchy` (moves, restores, renames), `MergeSections`, `Publish` (run 012's "can't be saved as .onepkg" box timed out after 300 s; spine AD-11), `CloseNotebook`'s "syncing changes" box, `NavigateToUrl`'s Security Notice, and dialogs nobody has met yet.

**C. Also check early, while the call runs.** Poll the window check every second or two while a call runs, and give up with `ModalDialogOpen` once a box has been up for a few seconds, instead of waiting 30 s (300 s for `Publish`). Faster for the user, but it abandons calls that would have finished: the cloud close's "syncing changes" box closed by itself and the call returned ok in 7.1 s (spike 4.1 C2 C). Left as Open Question 1.

**D. Refuse before COM.** As `publish` refuses a notebook holding a section with `areAllPagesAvailable="false"` (AD-11), refuse a cross-notebook move of such a section. Not recommended now: nothing shows today's section had that flag, and the cause isn't known (Root cause). The live check records the flag so this can be decided on evidence.

**E. Keep waiting while the box is up.** At the deadline, if a box is up, keep waiting for the user's answer, so the call's real result comes back. Rejected: the model is blocked meanwhile and can't tell the user that a box is waiting, and the user may never look at OneNote.

## Recommended design (Option B)

### The error the caller gets

- `code: ModalDialogOpen`, no `hresult` (OneNote never returned one).
- For a write or an app-state call: `outcomeUnknown: true`, so `retryable: false` (`ToolErrors.From`). For a read: `outcomeUnknown` absent, retryable as today's `ModalDialogOpen`.
- `message`: "{method} did not return within {n} s: OneNote is showing a box that waits for an answer. The connection to OneNote was reset." plus the operation's journal note where it adds one (`MoveContainerWrite.FailureNote`). IDs only, never a name.
- `userAction` (covers the unknown outcome, so `UserActionCoversUnknownOutcome` is set): "OneNote is showing a box that waits for an answer, and this change waited on it. Ask the user to answer the box in OneNote. Then re-read before anything else: the change may have been made, partly made (a move answered with Continue has left a copy with a new ID in the new place while the original stayed put), or not made. Retry only if the re-read shows it absent." Final wording: Open Question 4.

### Where outcomeUnknown comes from

The gateway sets `outcomeUnknown: true` itself for a hung non-read call when it reports `ModalDialogOpen`. It can't rely on the pipelines: they mark only `Timeout`, `ComUnavailable`, `Cancelled` and `0x800706BE` as ambiguous, and the operations' own catch blocks (`MoveContainerWrite`, `MovePageWrite`, `MergeSectionsWrite`, `RestoreFromRecycleBinWrite`, `HierarchyWrite`, …) rewrap the error copying `ex.OutcomeUnknown` before the pipeline sees it (verified: every `new OneNoteException(ex.Code, …)` in `src/` passes `ex.OutcomeUnknown` or sets it true). `WritePipeline.IsAmbiguous` also gains `|| exception.OutcomeUnknown`, so every caller of it (`AppStatePipeline`, `CloseNotebookUseCase`, `CreatePageUseCase`, `CreateHierarchyUseCase`, `CreateCloudNotebookWrite`, `MergeSectionsWrite`, `RestoreFromJournalUseCase`, `OpenPackageUseCase`, `RestoreFromRecycleBinUseCase`) treats it as the ambiguous failure it is.

### Places that read `ModalDialogOpen` as "nothing happened" (must change)

- `CloseNotebookUseCase` (about line 239): `ModalDialogOpen` adds "The notebook is still open." That's wrong when the close is hung behind the box. Gate it on `!ex.OutcomeUnknown`.
- `RestoreFromJournalUseCase.OneNoteMayHaveRefusedFiles`: excludes `ModalDialogOpen` already, and `IsAmbiguous` excludes unknown outcomes; no change, but a test pins it.
- Build step: grep `ModalDialogOpen` in `src/` once more and check each branch.

## Files to change

| File | Change |
|---|---|
| `src/OneNoteMcp.Com/IProcessProbe.cs` | New `bool? IsOneNoteShowingModalBox()` on `IProcessProbe`, default `null` (can't tell). `ProcessProbe` implements it with the window calls above, plus a pure `internal static bool? HasModalBox(IReadOnlyList<WindowFacts>)` that the unit tests drive. New `user32` imports. Never throws. |
| `src/OneNoteMcp.Com/ComGateway.Activation.cs` | In `AwaitAsync`'s hang branch (started call past its deadline), after `Poison`, ask the probe; on `true`, throw `ModalDialogOpen` (outcomeUnknown for non-reads); else today's `Timeout`. The "waiting for an earlier call" (never started) and "abandoned elsewhere" branches don't ask. `WatchAfterCancelAsync` is unchanged (the caller has already gone). |
| `src/OneNoteMcp.Com/ComGateway.cs` | Class summary (AD-3 list): the new rule. `CallKind` reaches `AwaitAsync` already. |
| `src/OneNoteMcp.Core/Writes/WritePipeline.cs` | `IsAmbiguous`: `|| exception.OutcomeUnknown`; summary's step 7 text. |
| `src/OneNoteMcp.Core/UseCases/CloseNotebookUseCase.cs` | "still open" only when `!ex.OutcomeUnknown`. |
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
5. **`CloseNotebookToolTests`**: `ModalDialogOpen` with `OutcomeUnknown` doesn't say "The notebook is still open"; without it, it still does.
6. **`ToolErrorsTests`**: `ModalDialogOpen` + `outcomeUnknown` + covering `userAction` keeps that action and is not retryable.

Run: `dotnet build OneNoteMcp.slnx -warnaserror`, `dotnet test tests/OneNoteMcp.Tests`.

## Live check (for the human; the build session never touches OneNote)

What it must show: the box up → `ModalDialogOpen` with `outcomeUnknown`, not `Timeout`; and what Continue and Cancel each leave behind.

1. **Build and register** the branch's server as `onenote-dev` (CLAUDE.md, Build, test, run), and stop the previous `OneNoteMcp.exe`.
2. **First, prove the window check on a box we can raise every time** (recommended; needs a small opt-in integration probe): a guarded raw `Publish` (PDF) of a test-notebook page into a folder that doesn't exist under the probes' publish root. OneNote's "We couldn't find that file" box blocks `Publish` (spine AD-3 "Modal dialogs"; the tool itself never does this, as AD-7 creates the folder first). With `publishSeconds` set low (say 20) in the probe's own temporary settings, the call should end in `ModalDialogOpen` at about 20 s. The probe also logs the window facts it saw (owner disabled yes/no, owned windows count; no text). Phill closes the box. One run, then a second with no box (a folder that exists) → no `ModalDialogOpen`.
3. **Then the move box itself.** It isn't reliable to raise: seen twice, cause unknown. Try, in this order, up to five times each, stopping at the first box:
   - a. run `MoveHierarchyObjectIntegrationTests.OtherNotebook_ASectionIntoAGroupInTheThrowaway…` (today's case), alone;
   - b. spike 3.1 M3's case: in MCP Test, a section just made with one page, moved within 2 s to the local throwaway's **root** (through Claude with `onenote-dev`, because the integration guard refuses a move to the throwaway's root);
   - c. the same with no pause between making the section and moving it.
   Before each move, record the section's `areAllPagesAvailable` (a `get_hierarchy` at `self`).
4. **When the box shows**, don't answer it for 35 s. Record: the result's `code`, `outcomeUnknown`, `userAction`, and the seconds. While it is still up, ask for a second write (any move) and record its code (Open Question 2).
5. **Answer it**: Cancel the first time it shows, Continue the next. After each, re-read both parents (`get_hierarchy`, `children`) and record where the section is, whether a copy with a new ID appeared, and the IDs (no names). Delete any stray copy through the guarded clean-up or in OneNote.
6. Record the findings, dated, in this plan's `## Live check findings` and the spine's AD-3 "Modal dialogs" bullet. If no box can be raised in step 3, record that and rely on step 2 for the mapping; the ticket's Verify then stays open until a box shows in a later run.

## Spine impact (needs Phill's approval; spine edits go through the usual amendment and Fable review)

- **AD-3 Timeouts, "A call that times out"**: add "If, at the deadline, OneNote shows a modal box (an owned visible window whose owner is disabled; window facts only, no text, never COM), the call returns `ModalDialogOpen` instead of `Timeout`, with `outcomeUnknown` for a write or app-state call. The rest of the hang path is unchanged. A check that can't tell keeps `Timeout`."
- **AD-3 "Modal dialogs"**: the bullets that say a blocked move, "syncing changes" and "We couldn't find that file" each surface as `Timeout` change to `ModalDialogOpen` with `outcomeUnknown`; record M3's Continue outcome (a stray copy) against the move bullet.
- **AD-9**: the `ModalDialogOpen` table row ("yes, after the user closes the dialog") gains "unless `outcomeUnknown`: then re-read first"; the ambiguous set in AD-7 step 7 gains "any failure already marked `outcomeUnknown`".
- **AD-2** unchanged (the window check is in Com, beside the existing one). No new error code, so AD-14's contract stays.

## Open questions for the owner

1. **When to look for the box.** (a) Only at the deadline: 30 s for most calls, 300 s for `Publish` (recommended: smallest change, and a box that closes by itself, like "syncing changes", still lets the call finish). (b) Also during the call, after a box has stayed up for a few seconds: the user hears sooner, but such a call is abandoned even if it would have finished.
2. **The next write while the box is still up.** Today the server says `ComBusy` ("wait for OneNote to finish"). Should it say `ModalDialogOpen` ("answer the box in OneNote first"), nothing sent, retryable, when the window check sees a box? Recommended: yes, same check, one extra line in `ThrowIfWriteOutstanding` and the pipeline's outstanding-write check.
3. **A refusal before COM** for a cross-notebook move of a section with `areAllPagesAvailable="false"` (Option D). Recommended: not now; decide after the live check records the flag.
4. **The `userAction` wording.** (a) Neutral: answer the box, then re-read, naming what Continue left in spike 3.1 (recommended). (b) Steer the user to Cancel, since Continue left a stray copy in the one run measured; but Cancel's effect is unmeasured.
5. **The spine change.** The ticket reverses AD-3's recorded rule ("a blocked one is `Timeout` with `outcomeUnknown`"). Approve the amendment above, or keep `Timeout` and only reword it (Option A)?
