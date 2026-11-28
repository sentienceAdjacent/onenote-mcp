---
title: 'An abandoned write is visible to every server process'
type: 'feature'
ticket: '31'
created: '2026-11-28'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: false
baseline_revision: 'a7570c9155ca5df2e4c0c8656246b786c2875bba'
context: ['{project-root}/CLAUDE.md']
warnings: ['oversized']
deferred: []
---

<intent-contract>

## Intent

**Problem:** Only the process that started a write knows it was abandoned, so another session's server can take the write lock and write while that call may still be changing OneNote: after the first process's pipeline deadline (120 s, or 600 s), and at once when the first process ends mid-write (an abandoned mutex counts as acquired).

**Approach:** A record file, written just before each write is sent to OneNote and removed when that call returns, which every server process checks right after it takes the write lock: while another process's record is younger than 15 minutes, the pipeline answers `ComBusy`. The age limit (fixed, not a setting; Phill, 2026-11-28) is the record's only escape. It is not cleared when its process exits.

## Boundaries & Constraints

**Always:**
- The record exists on disk before the write reaches COM, and is removed only when the COM call returns (with a result or an error). A timeout, a cancel or a process end removes nothing.
- The 15 minutes count from the moment the record is written, immediately before the send. A pipeline holds the lock at most 600 s from its start (dialogs are before the lock), and the send is after the start, so the record outlives the longest lock hold by at least 300 s.
- A process's own abandoned-write handling is unchanged: it ignores its own records; its gateway's tracking still decides.
- Reads stay lock-free and are never refused. The five lock-free `AppState` tools keep their own-process check only: without the lock they can't tell a normal write in progress from an abandoned one.
- The record holds a schema version, a UTC time and a monotonic time only. Its name holds a time, a process ID and a GUID. No notebook names, IDs, paths or content, in the file, in messages or in logs (AD-13).
- Reading fails closed within the age limit and open past it: an unparseable or unreadable record counts from its file's last-write time; a future-dated or undatable one can't be aged that way, so it doesn't block unless its monotonic time still bounds it to 15 minutes; a folder that can't be listed doesn't block, and is logged. None of these ever throws out of the check.
- Writing fails closed: a write whose record can't be created is refused before COM with `Internal` (as a write lock that can't be opened is), `retryable: true`, never `outcomeUnknown`.
- Tests use temporary folders and fake clocks and gateways only.

**Never:** auto-retry a write; kill or close anything; a process-liveness check as an escape; a setting for the limit; access real OneNote; run the server exe or the integration tests; read or write `%APPDATA%\OneNoteMcp` or `%LOCALAPPDATA%\OneNoteMcp`; edit CLAUDE.md or any settings file; commit.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Other process, after its deadline | A's write still in COM, A's lock released, B takes the lock | B: `ComBusy`, retryable, nothing read or sent | userAction says when writes go through at the latest |
| Other process ended mid-write | A's mutex abandoned, A's record on disk, A's instance gone | B: `ComBusy` | same |
| Age limit passed | record 15 min old or more | B's write goes through; the record file is deleted | a failed delete is ignored |
| Just under the limit | 14 min 59 s | `ComBusy` | |
| Call returned (ok or error, or late after being abandoned) | record removed | B's write goes through | |
| Two processes' records | one expired, one fresh; or two fresh | `ComBusy` until the last fresh one ages out or clears | |
| Own record | this instance's own record on disk, even one it couldn't delete | ignored by this process | |
| Corrupt/empty/oversized/locked file | last-write time under 15 min | `ComBusy` until 15 min after it, then through | never throws |
| Corrupt and last-write time in the future | | doesn't block; deleted if possible | |
| UTC in the future, monotonic age under 15 min (clock set back) | | `ComBusy`, until the monotonic age is 15 min | |
| Monotonic time later than now (restart since, or garbage) | | doesn't block | |
| Foreign file names in the folder | | ignored, never deleted | |
| Folder missing | | no records | |
| Record can't be written | folder path is a file | write refused with `Internal`, retryable, COM not called | |
| Queued write abandoned before it ran | | never had a record | |
| Reads, and lock-free AppState | another's fresh record | go through | |
| `close_notebook`, `open_notebook` | another's fresh record | `ComBusy` after taking the lock; nothing read or sent; lock released | |

</intent-contract>

## Code Map

- `src/OneNoteMcp.Core/Writes/LockAndDeadline.cs` -- `ThrowIfAbandonedWriteOutstanding`: the shared check, called by both pipelines. Extend it here (own gateway first, then the records); the lock-free AppState call passes no records.
- `src/OneNoteMcp.Core/Writes/WritePipeline.cs` -- after step 2 calls the check; add an optional last constructor parameter for the records. Class summary needs the new rule.
- `src/OneNoteMcp.Core/AppState/AppStatePipeline.cs` -- the check after the lock (`TakesWriteLock`) uses the records; the one at the start doesn't. Optional last constructor parameter; summary.
- `src/OneNoteMcp.Com/ComGateway.cs` -- `AttemptAsync`: the lambda queued on the STA thread is where the record begins (after `worker.Application` is known, outside the reconnect `try`, only for `CallKind.Write`) and is disposed in `finally` around `call(app)`, before the item's task completes. So a queued-and-abandoned write never gets one, a hung call keeps its own, and a late return clears it on the STA before `TrackAbandonedWrite`'s continuation settles. Constructors: optional records parameter on the public one and the `readSettings` test seam; null means none.
- `src/OneNoteMcp.Com/ComGateway.Activation.cs` -- `AwaitAsync`, `TrackAbandonedWrite`: do not change.
- `src/OneNoteMcp.Core/Writes/OpenedCopies.cs`, `Journal/JournalFiles.cs` -- the default-folder rule (own env override; else beside the overridden settings file; else `%LOCALAPPDATA%\OneNoteMcp\<name>`) and the generated-regex file-name pattern to copy.
- `src/OneNoteMcp.Server/ServerSetup.cs` -- DI; `src/OneNoteMcp.Server/Logging/WriteLockLog.cs` -- log helper pattern.
- `src/OneNoteMcp.Server/Cli/UninstallCommand.cs` -- `UninstallPaths` (optional last member), `Resolve`, `Plan` (`AddMatching`, own-folder candidates), class summary.
- `tests/OneNoteMcp.Tests/ComGatewayLifecycleTests.cs` -- `Gateway(app, settings)`, `Hang(gate)`, `FakeApplication.OnCall`; `FakeGateway.AbandonedWrites`; `AppStatePipelineTests.TestLock()`; `TempDirectory`; `TestEnvironment` (isolates env overrides). `FakeClock` overrides only `GetUtcNow`; the records need a clock whose `GetTimestamp` moves too.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/Writes/PendingWrites.cs` -- new `PendingWrites(string folder, TimeProvider? clock = null, Action<string>? onProblem = null)`: `AgeLimit` (15 min, static readonly), `DirectoryOverrideVariable = "ONENOTE_MCP_PENDING_WRITES_DIR"`, `FolderName = "pending-writes"`, `DefaultFolder(getEnvironmentVariable)`, `IsRecord(name)` for `{yyyyMMddTHHmmssfff}-{pid}-{guid:N}.pending`; `IDisposable Begin()`; `TimeSpan? BlockedFor()` = how long until the last fresh record of another instance ages out, or null. `onProblem` gets a short fixed text plus an exception type name, never a path, and an exception from it is ignored.
  - Record JSON: `{"schemaVersion":1,"startedUtc":"<O>","startedMs":<monotonic ms>}`. `startedMs` is `clock.GetTimestamp()` in ms (QPC: one counter for every process on the machine, restarted at boot). Written with `FileMode.CreateNew`, sharing read and delete; no temp file: a half-written record is a fresh unparseable one, which blocks, as it should. A failed creation removes what it left if it can.
  - Own records are remembered by file name in memory. Dispose deletes, with a few short retries; one that can't be deleted stays remembered as own, is reported, and is tried again at the next `Begin`. Dispose never throws and is idempotent.
  - Freshness: parsed records are stale when the monotonic age is negative or >= the limit, or the UTC age is >= the limit; otherwise fresh, with the smaller remaining time. Anything that doesn't parse as version 1 (over 4 KB included) uses the last-write time: fresh when 0 <= age < limit. Stale records of others are deleted, errors ignored. A file that vanishes meanwhile isn't a record. Guard the arithmetic against absurd values.
- [x] Core pipelines, gateway, `ServerSetup` (one singleton shared by gateway and both pipelines, folder from the environment, problems logged as warnings) -- wire as in the Code Map.
- [x] Refusal text -- message: another OneNoteMcp server process (another session) started a write that OneNote may still be making, so nothing was read or written/sent; `userAction`: wait and retry, at the latest in about N minutes (rounded up, at least 1), and re-read what that session was changing before redoing it.
- [x] `UninstallCommand.cs` -- purge removes record files by exact name and the folder when empty. `README.md` -- the purge list and "Files it uses". `plugin/skills/guide` -- wherever `ComBusy` is explained, add the other-session case in one sentence.
- [x] `tests/OneNoteMcp.Tests/PendingWritesTests.cs` plus rows in the existing pipeline, gateway and uninstall tests; `TestEnvironment` sets the override -- one test per matrix row, two `PendingWrites` instances on one folder standing for two processes, and for the ended process a really abandoned mutex (see `WriteLockTests.AnAbandonedHolder_CountsAsAcquired`). Gateway: the record exists while the fake COM call runs, is there after a timeout and after a cancel, is gone after the late return and after an error return, and the settled task is completed only after it is gone.

**Acceptance Criteria:**
- Given another process's write is recorded and under 15 minutes old, when a lock-taking tool runs in this process, then it returns `ComBusy` (retryable, not `outcomeUnknown`), no gateway call was made after the lock, and the lock is free again.
- Given the age limit has passed, when the same tool runs, then it goes through.
- Given no other process, when a process's own write is abandoned, then every existing test still passes unchanged in meaning.

## Implementation Notes

The spine (AD-3, AD-9, AD-18, AD-19) and its memlog were updated by the planning session before the code; don't edit them.

- The implementing subagent was stopped by the harness's 10-minute script limit after its code and tests were in place, before it reported. The planning session read the whole diff, built, ran the tests and applied the review fixes itself.
- Assumption A1: the record is checked only by the pipelines that take the lock (the ticket's "after taking the lock"); the five lock-free `AppState` tools don't check it.
- Assumption A2: the purge also removes records, so AD-19 and the README say so.
- **Sitting method and `timeouts.publishSeconds` 2 (from the code, nothing run).** `publish` goes `PublishUseCase.CallAsync` → `ComGateway.PublishAsync` (`CallKind.Write`, `publish: true`) → `AttemptAsync` (timeout = `Timeouts.Publish`, re-read at each activation) → `AwaitAsync`. If the COM call itself is still running at 2 s, it is tracked (`TrackAbandonedWrite`), `outcomeUnknown`, and its record, written before the send, stays. If the call has returned and only the file is late, the landing wait (`PublishedFile.WaitAsync`) times out instead: no abandoned write, no record, the lock goes at once. The setting's floor is 1 s; no other minimum applies; the pipeline's 600 s deadline caps it from above. While session 1 lives it still holds the lock, so session 2 gets the lock-wait `ComBusy` after `timeouts.callSeconds`, not the record's. To see the record's `ComBusy` without waiting 600 s, end session 1 while its `Publish` is still in COM: the mutex is abandoned, session 2 takes it at once and is refused by the record. The message tells the two apart.

## Plan Change Log

## Review Triage Log

### 2026-11-28 — Review pass
- verdicts: 5 findings — high 0, medium 1, low 4, false 0, maybe-false 0
- findings:
  - `[medium]` `[patch]` `restore_from_journal` took an unrecordable write for OneNote refusing the attachments, and could send again without them and report success — verified in `OneNoteMayHaveRefusedFiles`; it now excludes `Internal` with no HRESULT. New test, seen to fail without the fix.
  - `[low]` `[patch]` a permanent delete's backup reports an unrecordable `Publish` as `BackupFailed`, not `Internal` — AD-7 makes every failure of that step `BackupFailed`, so the code stays; AD-18 now says so.
  - `[low]` `[patch]` `close_notebook` and `open_package` replace the new error's userAction — the message itself, which they keep, now names the pending-writes folder.
  - `[low]` `[reject]` `Internal`, `retryable: true` can follow an earlier send of the same write — the same holds today for `ComBusy` and `ModalDialogOpen` there (the wrapper's "the step's own code and retry rule stand"), the result names the page it made, and a fix adds a per-send state to every multi-call write.
  - `[low]` `[patch]` the uninstall usage text didn't name the records — added.

## Design Notes

- **In the gateway, around the COM call, not in the pipeline around steps 6–8.** Case against: one record per send means a file created and deleted on the STA thread for each write (a few ms), and a pipeline-level record would also cover the landing wait. But a landing wait, a cloud settle or a read-back isn't a write, and a process closed during one would block every session's writes for 15 minutes for nothing.
- **A returned error clears the record**, `0x800706BE` and disconnects included. Case against: those can mean the outcome is unknown. But the call is no longer running, which is what the record says, and it is how the own-process tracking settles today.
- **Fail closed on creation.** Case against: an unwritable folder disables every write. But a write sent without its record is exactly the gap, and the journal beside it already works this way (`JournalFailed`).
- **Two clocks.** UTC alone would let a clock set back extend or void a block; the monotonic counter alone can't see a restart. Case against: a clock set forward by 15 minutes voids a block early. Accepted: rare, and no worse than today.
- **OneNote restarting doesn't clear a record.** The ticket makes the age limit the only escape.
- **Per user, not per Windows session.** The mutex is `Local\\`; the folder is the user's. A second Windows session of the same user is refused for at most 15 minutes. Harmless.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live check with Phill: passed, 2026-11-28, build 8fd557b (times UTC). A normal export's record appeared for the call and went when it returned (23:08:39 to 23:08:57). A second export started at 23:11:48.670, and session 1's server process was ended by force at 23:11:53; at 23:12:14 session 2's `create_page` answered `ComBusy` with the record's message ("...in about 15 minutes"). Its log shows `waitMs=0`, `abandoned=false`: the mutex wasn't reported abandoned, unlike the sitting method predicted above (inferred: nothing kept it open), so the record alone refused the call. The export still landed at 23:12:07.9, about 14.5 s after its process ended (seen gone at 23:11:53.391, file landed at 23:12:07.89 UTC), the same size and 900 pages as the two complete exports (a trial at 22:35 UTC by another server build, 0.10.0-rc.1, and the one at 23:08:39 UTC) and ending with `%%EOF` like them (one sample, `Publish` only). The record stayed, and at 23:28:41.6 (session 2's log), about 17 minutes after the record was written, the same call went through and its check deleted the stale record file. A stale record (ageing out and deletion) was so exercised live. Not exercised live: the deadline way in, corrupt records, a restart. Spine Deferred rows closed: none; "Pending-write records, live" narrowed to what is still open.

## Auto Run Result

Status: built

- **Change:** pending-write records make another process's abandoned write visible to every lock-taking pipeline for up to 15 minutes.
- **Files:** `src/OneNoteMcp.Core/Writes/PendingWrites.cs` (new, the records); `LockAndDeadline.cs`, `WritePipeline.cs`, `AppStatePipeline.cs` (the check); `ComGateway.cs` (the record around each write's COM call); `RestoreFromJournalUseCase.cs` (review fix); `ServerSetup.cs`, `PendingWritesLog.cs` (wiring, log); `UninstallCommand.cs` (purge); README, the plugin guide, the spine (AD-3, AD-9, AD-18, AD-19) and its memlog; tests.
- **Review:** 1 pass, quick: 4 patched (1 medium, 3 low), 1 low rejected (reason in the log), 0 deferred. Follow-up review: false.
- **Verification:** `dotnet build OneNoteMcp.slnx -warnaserror`: 0 warnings, 0 errors. `dotnet test tests/OneNoteMcp.Tests`: Failed 0, Passed 4360, Skipped 3, Total 4363.
- **Residual risks:** whether OneNote finishes a call whose process ended was seen for one `Publish` only (live check). A clock set forward 15 minutes ends a block early. A same-user process, or the user's purge, can delete a record.
- **Remaining at build time:** the Fable final review of the spine amendment (main session); the two-session sitting with Phill (passed, 2026-11-28, above).

### 2026-11-28 — Follow-up (Phill, Inbox: five review fixes)

- AD-18's two-clock rule, the version limit (AD-18, README), a Deferred row, and the memlog's date and review lines.
- `scripts/clean-install-check.ps1` knows both pending-writes folders. Rehearsed on temporary stand-in folders with the files removed by hand (the exe wasn't run): PASS in both places, FAIL with the old script.
- `PendingWrites` is disposable and retries a failed delete on a timer. The new test fails with the timer off.
- `PendingWritesEndToEndTests`: two real `ComGateway`s over fake COM, both pipelines. It fails with the gateway's record off.
- Integration tests record in the live servers' folder, each gateway with its own `PendingWrites` that its pipelines share (second review: one shared instance hid a write whose gateway was gone); compiled only, not run. `close_notebook` and `open_notebook` tests keep their own test mutex, so a live session's write in progress can refuse them.
- Verification: build 0 warnings, 0 errors; unit tests Failed:     0, Passed:  4367, Skipped:     3, Total:  4370.
- Left as is, accepted by review, not by Phill: test and probe writes that don't take the real mutex still record, so a live session can be refused during them. That is protective.
- The end-to-end test's lock deadline runs on a clock moved by hand, so no real-time race decides it.
