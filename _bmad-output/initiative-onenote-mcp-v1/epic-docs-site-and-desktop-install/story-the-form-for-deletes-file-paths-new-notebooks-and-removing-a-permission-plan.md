---
title: 'The form for deletes, file paths, new notebooks and removing a permission'
type: 'feature'
ticket: '13'
created: '2026-12-06'
status: 'built'
baseline_revision: '2b1e9a4f4eff68f48842f6886d83b3ebaafc911e'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/story-permission-form-in-the-desktop-chat-write-and-read-grants-plan.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** In the desktop chat (asker connection) a permanent delete without a stored grant, a page write naming new file paths or links, and `create_notebook` still end in the terminal or `NotSupported`; nothing removes a permission without the CLI; and every refusal's `userAction` there still sends the user to a terminal.

**Approach:** Add AD-6's four remaining kinds (`delete`, `files`, `folder`, `revoke`) to entry 12's form route: the asker's failed call makes the request, the form answers it on the answerer, and a one-call approval (5 minutes from the answer) is consumed by the first matching retry; `request_permission` gains `kind: revoke`. On the asker, every `userAction` that names the grant CLI points to the form instead.

## Boundaries & Constraints

**Always:**
- Spine AD-6 (How a grant is created, Form route, The form, Approval lifecycle, Removing a permission, Limits), AD-7 (`PageWrite` file paths and links, `Create` folder choice), AD-9, AD-10, AD-14, AD-16 bind. Where this plan and the spine differ, the spine wins; record it in Implementation Notes.
- Entry 12's rules stand: roles, answering tools on the answerer only, own-process refusal, asker-only reads of approvals for access, `approvals.json` under the settings mutex, the form's CSP, `textContent` only, the chat line names nothing.
- Per kind, request key, answer-time re-check and match:
  - **delete**: key object ID; re-check: object exists, its notebook open at the same key, shown name equal; one click, nothing typed (changed 2026-12-06, superseding decision 1); match: tool, object ID, re-read shown name equal.
  - **files**: key page ID plus canonical path set plus link set; re-check: page's notebook open at the same key; match: page ID and the same path and link sets (ordinal ignore case, order ignored).
  - **folder**: key notebook name plus the `folder` argument; the request records the prefill and the OneDrive labels offered (labels only, no URL or account ID); answer: `local` with a folder, or a OneDrive index; re-check: every pre-lock folder check, and the OneDrive labels offered now equal those recorded; match: same arguments, OneDrive list still equal, then every folder check runs again (`InvalidArgument` on failure, nothing created).
  - **revoke**: key grant kind plus key (`writeNotebook`, `permanentDeleteNotebook`, `readSection`, as `list_grants` shows); made by `request_permission` only after the entry is found; re-check: entry still exists; a `settings.json` that is invalid (duplicate keys included) or newer refuses (`SettingsInvalid`); Allow removes as `grant --revoke` does.
- Deny: delete `PermanentDeleteNotGranted`, files `WriteNotGranted` with the declined `userAction`, both retryable; folder `Cancelled`, not retryable; revoke changes nothing. The permanent-delete grant stays CLI-only.
- Version: `<Version>` stays 0.13.0-rc.1 unless origin has a `v0.13.0-rc.1` tag at build time, then 0.14.0-rc.1 (AD-14).

- Decisions (Phill, Inbox, 2026-12-06, plan approved with all four recommendations): (1) a typed name that doesn't match in the form is a refusal: the retry gets `PermanentDeleteNotGranted` saying it didn't match; (2) the revoke form takes its request ID from `ui/notifications/tool-result`, with an app-only lookup by grant on the answerer as fallback; (3) a revoke of a `readSection` grant also ends the form's live `once` windows at that key; (4) button labels per kind: Delete for good / Cancel, Allow / Deny (files), Create here / Cancel, Remove / Keep it.
- Decision (Phill, Inbox, 2026-12-06, story #255 live check; supersedes decision 1): a permanent delete is one click, with nothing typed, in the desktop form (Delete for good / Cancel) and in Claude Code's dialog. The words keep the title, section and notebook and the 30-day journal sentence. `answer_permission` has no `typedName`, and there is no "didn't match" refusal. The answer-time and retry-time checks (same object ID, same re-read name; a renamed object asks again) stay. Reason: the dialog and form already show the title and an explicit delete button, and the journal keeps a recoverable copy for 30 days. Recorded in spine AD-6 and its `.memlog.md`.

**Never:**
- No tool the model can call that grants, approves or answers; no stored grant from delete, files or folder (the folder's local auto-grant stays AD-7's `grantedVia: created`).
- No change to the Claude Code dialogs except the permanent-delete confirmation, now one click (Phill, 2026-12-06), nor to the neither-role outcomes.
- Duplicate-key advice keeps the CLI (a form revoke is refused there). No guide or instructions text (entry 14). No real notebook names, user paths or account IDs in any file.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Delete, asker, no PD grant | `permanently_delete_hierarchy_object` | `PermanentDeleteNotGranted`, retryable, `permissionRequestId` | — |
| Delete Allow, retry | Delete for good; retry within 5 min | approval consumed, delete runs; second retry asks again | one click (2026-12-06, superseding decision 1); renamed object: asks again |
| Delete, name changed | object renamed before retry | approval dropped, new request | — |
| Files / links | new paths or link targets | `WriteNotGranted`, retryable, ID; form lists each; Allow then retry writes | page changed: today's `ChangedUserAction` |
| Folder | `create_notebook` on asker | `WriteNotGranted`, retryable, ID; Allow with local folder then retry creates with auto-grant | folder now fails a check: `InvalidArgument`, nothing created |
| Folder, OneDrive list changed | labels differ at retry | approval dropped, new request | — |
| Revoke | `request_permission{kind:revoke, grantKind, grantKey}` | pending request; Allow removes; Deny keeps | no such grant: `ObjectNotFound`; invalid settings: `SettingsInvalid` |
| Approval expired | retry after 5 min | new request | — |
| Asker messages | any refusal naming the CLI | `userAction` points to the form; 30 s fallback still adds the CLI | — |
| Neither / Claude Code | any kind | today's outcomes, unchanged | — |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Access/ApprovalsStore.cs` -- `PermissionKinds` gains `delete`, `files`, `folder`, `revoke`; `PermissionRequest` gains optional `ObjectId`, `ObjectKind`, `ExpectedText`, `PageId`, `Paths`, `Links`, `Folder`, `Prefill`, `OneDriveLabels`, `GrantKind`, chosen `Location`/`ChosenFolder`/`OneDriveIndex`, `Mismatch`. One-call windows reuse `WindowEndsAt` and `Consumed`; `IsExpired` already honours `WindowEndsAt`. `schemaVersion` stays 1 (all optional).
- `src/OneNoteMcp.Core/Access/PermissionRequests.cs` -- `Ask` (line ~100) is the get-or-make; add `AskDelete`, `AskFiles`, `AskFolder` with consume-on-match, `MakeRevoke`; `AnswerAsync` (line ~201) branches per kind; `OpenAtKeyAsync` (line ~270) grows per-kind re-checks; `Words` (line ~337) per kind. `Windows()` filters `Kind == Read`, so one-call approvals never become read windows.
- `src/OneNoteMcp.Core/Access/FormGrantPrompt.cs` -- add `AskFilePathsAsync`, `AskPermanentDeleteAsync` (Accepted carries `TypedName = ExpectedText` once consumed).
- `src/OneNoteMcp.Core/Access/GrantPrompt.cs` -- `FilePathQuestion` gains `NotebookKey`; filled in `Writes/PageWrite.cs:104` from `WriteAccess.CheckAsync`'s `WriteTarget` and passed through `FilePathsUnconfirmed` (`FilePathDialog.cs`).
- `src/OneNoteMcp.Core/Access/PermanentDeleteDialog.cs`, `FilePathDialog.cs` -- map `Pending` and `Declined` with `InForm` (pattern: `WriteGrantDialog.cs` `Pending`, `GrantDialog.cs:58-70`). `OneNoteException` already carries `permissionRequestId`.
- `src/OneNoteMcp.Core/Access/NotebookLocationPrompt.cs` -- `NotebookLocationQuestion` gains the `folder` argument; `NotebookLocationResult` gains `Pending` with ID. New `FormNotebookLocationPrompt` beside `FormGrantPrompt`.
- `src/OneNoteMcp.Core/UseCases/CreateHierarchyUseCase.cs` -- `EnsureAccepted` (:246) maps `Pending` to `WriteNotGranted`; the pre-lock checks (`ChosenFolder` :264, `CheckFolderArgument` :307, `CheckNotInOneDrive`, `CheckNotInANotebook`, `OneDriveFoldersAsync` :220) are exposed as one location re-check that `PermissionRequests` gets as a delegate (registered in Server), so Access never references UseCases. `GrantAdvice` (:65) gets a form variant.
- `src/OneNoteMcp.Core/Settings/SettingsWriter.cs` -- `RevokeWriteGrant` (:90), `RevokePermanentDeleteGrant` (:203), `RevokeReadGrant` (:78): reuse; answer-time check refuses invalid files (unlike the CLI's `ReadForRevoke`, `Cli/GrantCommand.cs:405`).
- `src/OneNoteMcp.Core/UseCases/PermissionUseCases.cs`, `Server/Tools/PermissionTools.cs` -- `request_permission`: `permissionRequestId` optional, plus `kind`, `grantKind`, `grantKey` (exactly one form); `get_permission_request`: also by `grantKind`+`grantKey` (decision 2); `answer_permission`: plus `typedName`, `location`, `folder`.
- `src/OneNoteMcp.Core/Results/ToolMeta.cs:86` -- `PermissionRequestView` gains `ObjectKind`, `ObjectName`, `Paths`, `Links`, `Prefill`, `OneDriveFolders`, `AllowLabel`, `DenyLabel`, `NeedsTypedName` (form connection only; `Bare` unchanged).
- `src/OneNoteMcp.Core/Access/PermissionWords.cs` -- delete, files, folder, revoke words, the same as the dialogs' (`ElicitationGrantPrompt.cs:211-327`, `ElicitationNotebookLocationPrompt.cs:57`), with the form's buttons; the write words' revoke sentence names the form on the form.
- CLI-naming `userAction`s to route (new `Core/Access/FormRouteWords.cs` maps each to its form text): `WriteAccess.cs:54`, `:216`, `ReadAccess.cs:37`, `:42`, `Results/ToolErrors.cs:26`, `:78` (the `WriteNotGranted` default), `CreateHierarchyUseCase.cs:65`, `Writes/CreateCloudNotebookWrite.cs:52`. Leave the dialogs' own texts and `ListGrantsUseCase.cs:127,132` (duplicate keys) on the CLI.
- `src/OneNoteMcp.Server/ToolRunner.cs:66-89` -- on an asker connection (`FormConnection`, injected), maps error and warning `userAction`s through `FormRouteWords`.
- `src/OneNoteMcp.Server/Grants/GrantPrompts.cs` -- adds a location-prompt picker; `Tools/CreateNotebookTool.cs` uses it instead of `ElicitationNotebookLocationPrompt.For`.
- `src/OneNoteMcp.Server/Grants/permission-form.html` -- per-kind body: typed-name field (delete), path list (files), folder field and location radios (folder); labels from the view; request ID also from `ui/notifications/tool-result` (`meta.permissionRequest.permissionRequestId`); per-kind chat line naming nothing. Hash stays computed.
- `src/OneNoteMcp.Server/Tools/ListGrantsTool.cs:29` -- the description's revoke sentence: in the desktop chat the model asks through `request_permission` with `kind: revoke`; the grant command is the fallback (Phill, 2026-12-06).
- Tool descriptions naming the old no-dialog outcome: `CreateNotebookTool.cs`, `PermanentlyDeleteHierarchyObjectTool.cs`, `UpdatePageContentTool.cs`; then `tests/OneNoteMcp.Tests/Contract/tool-contract.json`.
- Tests to extend: `PermissionRequestsTests.cs` (30), `FormRouteTests.cs` (12, wire hosts), `PermissionFormTests.cs` (6), `PermanentDeleteToolTests.cs`.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/Access/ApprovalsStore.cs`, `Results/ToolMeta.cs` -- new kinds and members -- AD-6 "A request records".
- [x] `src/OneNoteMcp.Core/Access/PermissionRequests.cs`, `PermissionWords.cs` -- per-kind ask/consume, revoke request, answer re-checks and effects, words -- AD-6 Approval lifecycle.
- [x] `src/OneNoteMcp.Core/Access/FormGrantPrompt.cs`, new `FormNotebookLocationPrompt.cs`, `GrantPrompt.cs`, `NotebookLocationPrompt.cs`, `PermanentDeleteDialog.cs`, `FilePathDialog.cs`, `Writes/PageWrite.cs` -- asker prompts and their refusals.
- [x] `src/OneNoteMcp.Core/UseCases/CreateHierarchyUseCase.cs` -- `Pending` mapping; location re-check exposed.
- [x] `src/OneNoteMcp.Core/UseCases/PermissionUseCases.cs`, `src/OneNoteMcp.Server/Tools/PermissionTools.cs`, `ServerSetup.cs` -- new arguments; delegate registration.
- [x] new `src/OneNoteMcp.Core/Access/FormRouteWords.cs`, `src/OneNoteMcp.Server/ToolRunner.cs` -- route the CLI `userAction`s on the asker.
- [x] `src/OneNoteMcp.Server/Grants/GrantPrompts.cs`, `Tools/CreateNotebookTool.cs` -- role-picked location prompt.
- [x] `src/OneNoteMcp.Server/Grants/permission-form.html` -- the four bodies, labels, tool-result ID, chat lines.
- [x] `ListGrantsTool.cs` description, tool descriptions, `tests/OneNoteMcp.Tests/Contract/tool-contract.json`, `README.md` (the form's six asks, tested apps) -- AD-14.
- [x] `tests/OneNoteMcp.Tests/` -- every matrix row in `PermissionRequestsTests` (fake clock, gateway, identities): per kind make, same-request retry, Allow and consume once, 5-minute expiry, Deny outcome, re-check refusals, own-process refusal, revoke of each grant kind and on an invalid file; `FormRouteTests` wire runs (asker plus answerer) for delete, files, folder and revoke; neither and Claude Code unchanged; `PermissionFormTests`: one script, no `innerHTML`, hostile name and path as text, every kind's chat line names nothing; a `FormRouteWords` test that no asker `userAction` names `OneNoteMcp grant` except the 30 s fallback and duplicate-key advice.

**Acceptance Criteria:**
- Given an asker and an answerer sharing a temp settings folder, when each of the four kinds is asked, answered Allow and retried, then the effect happens once and a second retry asks again (revoke: `list_grants` no longer shows it).
- Given `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`, when run, then both pass.

## Implementation Notes

- Implemented directly in the build session, not by a subagent, as entry 12 was: each tool call here is capped at 10 minutes, too short for one implementer to carry the story. The plan stayed the sole source of truth.
- Decision: version stays 0.13.0-rc.1 and contractVersion 0.13: origin's highest tag is v0.12.0-rc.1 (git ls-remote, 2026-12-06), so 0.13 is unreleased.
- Decision: the dialogs' words moved into `PermissionWords` (`PermanentDelete`, `Files`, `Folder`), so the dialog and the form show the same text; the dialog's text is unchanged byte for byte (its existing tests pass). The form's write and folder words name the form's revoke instead of the grant command.
- Decision: request keys: delete the object ID (the match adds the tool and the shown name); files the page ID plus both sets sorted ignoring case; folder the notebook name plus the `folder` argument (the match adds the OneDrive labels); revoke the grant kind plus its stored key. Each one-call approval reuses `WindowEndsAt` (5 minutes from the answer) and `Consumed`.
- Decision: a typed name that doesn't match is checked first at answer time and recorded as a Deny with `mismatch` (decision 1); no COM read is made for it.
- Decision: `FilePathQuestion` and `PermanentDeleteQuestion` gained the raw `NotebookKey` (the shown path is cut to 260 characters); `PageWrite` keeps step 1's `WriteTarget` as `GrantTarget`.
- Decision: the folder re-check is `CreateHierarchyUseCase.CheckLocationAsync`, passed to `PermissionRequests` as a delegate by `ServerSetup.FolderCheck`, so Access never references UseCases.
- Decision: `ToolRunner` takes `FormConnection` and, on an asker, maps error and warning `userAction`s through `FormRouteWords` (9 texts at first, including `ToolErrors.cs:78`'s default, per Phill's fix; 16 after review).
- Decision: `request_permission`'s `permissionRequestId` is now optional; exactly one of it or `kind: revoke` + `grantKind` + `grantKey` is accepted (`InvalidArgument` otherwise). `get_permission_request` also takes `grantKind` + `grantKey` (decision 2's fallback); the form uses it 3 s after a revoke's tool-input when no tool-result brought the ID.
- Tool descriptions changed: `create_notebook`, `permanently_delete_hierarchy_object`, `update_page_content` (also dropped its stale "type the notebook's name"), `list_grants` (Phill's fix), `request_permission`. Contract snapshot regenerated; `McpSdkBindingTests` property count 92 to 100.
- Decision (review): `request_permission` with `kind: revoke` on the answerer makes no request (only another process could answer it); it returns the newest pending revoke for that grant made by another process (`FindRevoke`), in case the host calls the form's tool there.
- Decision (review): `FormRouteWords` also maps the seven read-grant and revoke texts the plan's Code Map missed (`CreatePageUseCase.ProtectedParentUserAction`, `MoveWrites.ProtectedPositionUserAction`, `SetPageLevelWrite.ProtectedUserAction`, `ReorderHierarchyWrite.ProtectedReorderUserAction`, `MoveContainerWrite.GrantLocationUserAction` and `ReadGrantAtLocationUserAction`, `RestoreFromRecycleBinWrite.GrantLocationUserAction`): 16 texts; a reflection test finds every Core text that sends the user to the grant command and fails on one not mapped. The class is `SupportedOSPlatform("windows")`, as the write classes it reads.
- Tests after review patches: unit suite 6036 passed, 4 skipped, 0 failed (`dotnet test tests/OneNoteMcp.Tests`, 2026-12-06); `dotnet build OneNoteMcp.slnx -warnaserror` clean. New: `FormKindsTests` (39 cases), 10 wire tests in `FormRouteTests`, 2 in `PermissionFormTests`.
- Not done: a wire test of a file-path write through the form (`update_page_content` with an asker and an answerer); file paths are tested at the dialog and request level (`FormKindsTests`), and the pipeline's confirm-and-rerun path is the dialog's, unchanged.
- Packaging: `scripts/pack-plugin.ps1` built `dist/onenote-0.13.0-rc.1-win-x64.zip`; `claude plugin validate --strict dist/stage/onenote` passed. For the live check, `dist/onenote-0.13.0-rc.1-s255.mcpb` (`@anthropic-ai/mcpb@2.1.2` validate and pack; manifest copied from entry 12's; the exe is the published one, sha256 9e033317…28c8, same bytes as `dist/publish/OneNoteMcp.exe`). Same version number as entry 12's `.mcpb`: remove the old extension before installing it.
- Live check 1 (2026-12-06, Phill, desktop app, this build's exe verified by sha256): the delete form showed plain Allow/Deny with no typed-name field and the chat line "you allowed the write". Cause: the host rendered entry 12's cached form HTML, because the resource URI `ui://onenote/permission-form.html` hadn't changed; with no typed name sent, the retry correctly said the name didn't match. Fix: `PermissionForm.Uri` is now `ui://onenote/permission-form-<first 12 hex of the sha256 of the served HTML>.html`, computed once at start; the tools' `McpAppUi` attributes name a fixed placeholder (`AttributeUri`, an attribute needs a constant), which `ServerSetup.CloseInputSchema` replaces with `Uri` on every copy of the three tools; the resource is registered at `Uri`. The contract snapshot records the URI as `ui://onenote/permission-form-{sha256-12}.html` (`ToolContractTests.StableFormUri`), so the contract doesn't change with every form edit. Tests: `PermissionFormTests.TheUri_FollowsTheServedHtml_…` (the URI changes when the HTML bytes change) and `FormRouteTests.TheFormsTools_CarryTheirUiMeta_…` (all three tools and the listed resource name the same URI, and it reads back as the served HTML).
- For the spine (AD-6 The form): hosts cache `ui://` resources by URI (seen, Claude desktop app, entry 13 live check 1, 2026-12-06), so the form's URI must change whenever its HTML does; the server derives it from the HTML's hash.
- Live check 2 (2026-12-06, Phill): after a full restart of the Claude desktop app the new form loaded (confirming the cache cause) and the permanent delete worked end to end. Second bug: the delete form also showed the "Folder on this PC" row. Cause: the form's style `label { display: block }` beat the `hidden` attribute (the browser's own `[hidden] { display: none }` loses to an author rule), so the hidden folder label still showed. Fix: `[hidden] { display: none !important; }` in the style, and the optional rows' visibility set in one place: a `ROWS` table (lifetimes: read, locations and folderRow: folder, typedRow: delete) that `showRows(view.kind)` applies to every row for each request. Test: `PermissionFormTests.EachKind_ShowsOnlyItsOwnRows`.
- Tests after both fixes: unit suite 6038 passed, 4 skipped, 0 failed; build with `-warnaserror` clean (2026-12-06).
- One-click permanent delete (Phill, 2026-12-06, live check): `PermanentDeleteQuestion.ExpectedText`, `GrantPromptResult.TypedName`/`Mismatched`, `PermissionRequest.ExpectedText`/`Mismatch`, `PermissionAnswer.TypedName`, `PermissionRequestView.NeedsTypedName`, `answer_permission`'s `typedName`, the form's typed-name row and the dialog's `objectName_xxxxxxxx` field (`NewObjectNameField`, `ReadWrite`) removed. The dialog is `ReadAllowOrDeny` with an empty schema, as the write dialog is. `PermissionWords.PermanentDelete` ends "<yes> to delete it for good, this once. <no> to keep it." (Accept/Decline in the dialog, Delete for good/Cancel in the form). `WriteAccess.PermanentDeleteNotGrantedUserAction`, the form-route text, the tool description and the README say one click. Also fixed while there: nine tool descriptions still said a write-grant dialog "may ask the user to type the notebook's name" (stale since #254); they now say one click, or the form in the desktop chat. Tests: the typed-name tests were dropped or turned into one-click tests; the contract snapshot regenerated (`needsTypedName` and `typedName` gone); `McpSdkBindingTests` property count 100 to 99. Unit suite 6034 passed, 4 skipped, 0 failed; build with `-warnaserror` clean.
- Missing-folder step (Phill, Inbox, 2026-12-06, new scope before merge): a local folder chosen for a new notebook that doesn't exist is offered for creation instead of refused. `INotebookLocationPrompt.ConfirmCreateFolderAsync` (default Unsupported, so a client that can't ask keeps today's `InvalidArgument`); `ElicitationNotebookLocationPrompt` asks a second one-click elicitation (Accept/Decline); in the form `answer_permission` returns the request still pending with `missingFolder` and `notebookFolder` (thrown as `MissingFolderException` by `CreateHierarchyUseCase.CheckLocationAsync`, nothing recorded), the form shows "Create folder and notebook"/"Cancel", and a yes answers again with `createFolder: true`, which the approval keeps (`PermissionRequest.CreateFolder`, `NotebookLocationResult.CreateFolder`). Cancel denies the request (`Cancelled` at the retry, nothing created), as the dialog's Decline. `CreateNotebook` creates the folders in step 4 under the lock after every check, right before the COM create (`Directory.CreateDirectory`, any depth; a failure there is `InvalidArgument`). New limit: the notebook's folder over `NotebookFolders.MaxNewFolderPathLength` (248) is refused before asking, applied only when the folder is to be created. A file where the folder should be, a folder inside a notebook, a OneDrive-synced folder and OneNoteMcp's own folders are refused as before. Folders made for a notebook whose create then fails are left in place (recorded in the spine). The form's own-folder check runs only at the retry (under the lock), as before. Tests: 6 in `CreateHierarchyToolTests` (yes creates every level then the notebook, the question carries the full paths; no is Cancelled and creates nothing; too long; inside a notebook; a file; the form's yes needs no second ask; a prompt that can't ask), 3 in `FormKindsTests`, 1 wire test in `FormRouteTests` (asks, yes, the retry creates the folders), 1 in `PermissionFormTests` (the form's step and the dialog's words). Contract snapshot regenerated (`missingFolder`, `notebookFolder`, `createFolder`); `McpSdkBindingTests` count 99 to 100. Spine AD-7 `Create` gained a dated bullet; `.memlog.md` entry. Unit suite 6047 passed, 4 skipped, 0 failed; build with `-warnaserror` clean (2026-12-06).
- Left uncommitted, as the build's dispatch asked; bmad-build's commit step was skipped.
- Not run (hitl): the Verification section's manual checks, for the live sitting with Phill.

## Plan Change Log

- 2026-12-06, after approval: Open Questions answered (recorded as decisions in Boundaries); added `ToolErrors.cs:78` to the messages routed on the asker and `ListGrantsTool.cs:29`'s revoke sentence (Phill's two fixes).

## Review Triage Log

Pass 1 (quick lens, run as three reviewers split by area, Core, Server, tests and docs, to fit the tool time limit): 2 medium, 11 low patched; 1 medium-gap partly patched; 4 rejected.

| # | Finding | Verdict | Route | Evidence / action |
|---|---|---|---|---|
| 1 | Seven asker-reachable texts still send the user to the grant command (create_page with parentPageId, move position, set_page_level, reorder, two move-landing and one restore-landing revoke texts) | medium | patch | Real: none was in the table. Mapped (16 texts now) and a reflection test fails on any unmapped Core text naming the command. |
| 2 | The FormRouteWords test checks only the table's own entries | medium | patch | Real; the reflection test above closes it. |
| 3 | No wire tests for delete and files, though the task is ticked | medium-gap | patch (part) | Added PermanentDelete_InTheDesktopChat_… (ask, form, typed name, retry passes, next retry asks again). Files wire test not added; see Implementation Notes. |
| 4 | The folder answer's re-check skips TargetFolder, and the request stores the cleaned name | low | reject | The checks under the lock run again on the retry (InvalidArgument, nothing created; test CreateNotebook_AFolderThatFailsItsChecksByTheRetry_…); running TargetFolder at the answer needs the raw name stored too. |
| 5 | A revoke asked on the answerer makes a request nobody can answer | low | patch | Real if the host calls the tool on the form's connection; now it finds the asker's request instead (FindRevoke), test Revoke_OnTheAnswerer_…. |
| 6 | A revoke can remove the grant, then fail writing approvals.json, leaving the request pending | low | reject | Needs a disk failure between two writes under one mutex; a second Remove says "already gone"; the fix adds rollback (as entry 12's finding 3). |
| 7 | FolderCheck inserted inside CloseInputSchemas' doc comment | low | patch | Moved. |
| 8 | The delete's answer-time check compares the shown name, not the expected text | false | reject | ExpectedText comes from the same cleaned name (PermanentDeleteUseCase.cs:269-276); the reviewer found no current failure. |
| 9 | GrantDialog.cs:144's warning names the command | false | reject | Only the Claude Code dialog path reaches it; the asker's read prompt is the form. |
| 10 | list_grants says a once grant can't be revoked | low | patch | Now: the dialog's can't; the form's ends with a readSection revoke. |
| 11 | The form's fallback says "Tell Claude to retry" for a revoke or a Deny | low | patch | Fixed. |
| 12 | The form's lookup by grant can race the tool-result, and runs before its 3 s | low | patch | Fetch again when an ID arrived during a lookup by grant; the lookup waits for its timer. |
| 13 | "The name typed didn't match" shown for any non-allowed Allow | low | patch | Gated on kind delete. |
| 14 | Expiry test can't tell request time from answer time; files and folder expiry untested | low | patch | Answer 4 min after the request, retry 4:59 later passes; lapse tests for delete, files and folder. |
| 15 | Revoke on duplicate keys and a newer schema untested | low | patch | Added. |
| 16 | A never-failing assertion; a test named for a case it didn't check | low | patch | Assertion now matches by substring; test renamed. |
| 17 | Fallback tests: files lacks DoesNotContain terminal, delete's fallback untested | low | patch | Added both. |
| 18 | Hostile-name test doesn't assert the folder words hold the name | low | patch | Added. |
| 19 | README rows 55, 59, 103 describe dialogs only; the invalid-settings line was wrong | low | patch | Fixed. |
| 20 | Folder wire test's retry passes on success with no grant check; no neither-role test for the new kinds | low | patch (part) | Added CreateNotebook_NeitherRole_… and a retry-fails-checks test; the scripted gateway can't create a notebook, so the automatic grant is covered by the existing create_notebook tests (same code after the prompt). |
| 21 | Implementation Notes' test counts | low | patch | Corrected. |
| 23 | Live check 1 (2026-12-06): the desktop app showed entry 12's form for a delete (no typed-name field, "you allowed the write") | high | patch | Real: the host caches ui:// resources by URI and ours was fixed. The URI now follows the HTML's sha256; tests added (Implementation Notes). |
| 24 | Live check 2 (2026-12-06): the delete form showed the folder row | medium | patch | Real: `label { display: block }` overrode `hidden`. Added `[hidden] { display: none !important; }` and one ROWS table for the rows' visibility; test added (Implementation Notes). |
| 22 | FormNotebookLocationPrompt is in FormGrantPrompt.cs, not its own file | false | reject | Cosmetic; the plan's task lists the file as new by intent only. |

## Design Notes

- Consumption happens inside the asker's `store.Update`: find own Allow of that kind and key, window live, not consumed; check the match; mark consumed; return Accepted. A non-matching Allow is marked consumed and a new request made ("refused, and asked again"). If the retry fails later (lock busy), the next retry asks again; no auto-retry.
- Considered threading a form flag through every error site; going with the runner mapping because the CLI texts are static and built far from `ToolCallContext`, and one table is testable.
- The revoke form gets its ID from `tool-result`, since `tool-input` holds only the grant; the fallback lookup returns the newest pending revoke of that grant made by another process.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass.
- `pwsh -File scripts/pack-plugin.ps1` then `claude plugin validate --strict dist/stage/onenote` -- expected: passes.

**Manual checks (live sitting with Phill, hitl; test notebook only; desktop app with a hand-built `.mcpb` of this build, Claude Code with onenote-dev on the same build):**
1. Desktop delete: permanently delete a test page with no permanent-delete grant; the form shows the words with Delete for good and Cancel, no field; Delete for good, send the staged line; the delete runs. Cancel on another: refused. In Claude Code the same delete shows a one-click dialog.
2. Desktop files: a page write naming a local test file and a new `file:` link; the form lists both; Allow, send, the write goes through. Deny on a second try: refused with the declined advice.
3. Desktop new notebook: `create_notebook`; the form offers the prefilled folder and the OneDrive folders; choose an empty local test folder; created, `list_grants` shows `grantedVia: created`. Cancel on a second: `Cancelled`.
4. Desktop revoke: ask Claude to remove the test notebook's write grant; the form renders its words (proves the ID reached it); Remove; `list_grants` no longer shows it. Keep it on a read grant: unchanged.
5. Desktop messages: a write to a notebook with no grant, and a broad read of a protected section: neither `userAction` mentions a terminal.
6. Claude Code: the permanent-delete, file-path and location dialogs are as before; `/mcp` lists no form tools.
7. Record results, dated, in this plan's Implementation Notes and the spine's Deferred rows.

