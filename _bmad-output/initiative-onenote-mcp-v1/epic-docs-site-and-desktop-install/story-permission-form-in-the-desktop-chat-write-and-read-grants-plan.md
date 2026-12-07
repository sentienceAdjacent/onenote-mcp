---
title: 'Permission form in the desktop chat: write and read grants'
type: 'feature'
ticket: '12'
created: '2026-12-06'
status: 'built'
baseline_revision: '45b5fecc55a30883613367bfc1c495a75edd9344'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-in-chat-form-safety-findings.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** In the Claude desktop app the chat connection declares no elicitation, so every write and every protected-section read fails to the terminal CLI; in Claude Code the write and read dialogs still make the user type a name.

**Approach:** Build AD-6's Form route for the two grant kinds this story owns (write, read): connection roles from `initialize`, the approvals store and its lifecycle, `request_permission` plus the app-only `get_permission_request` and `answer_permission`, the static MCP App form, and `prompt: "form"` on grants. Make the Claude Code write and read dialogs one click (read keeps its lifetimes). Deletes, file paths, folders and revoke are entry 13; the guide skill and instructions are entry 14; the move of shared files to `%USERPROFILE%\.onenote-mcp` is its own story (see Open Questions 1), which this story builds on.

## Boundaries & Constraints

**Always:**
- Spine AD-6 (Form route, The form, Approval lifecycle, Limits), AD-9, AD-10 `approvals.json`, AD-14 (form addition), AD-16 (form decisions in Core behind the seam), AD-21 Outcomes are binding. Where this plan and the spine differ, the spine wins; record the difference in Implementation Notes.
- Roles decided once per connection: asker = ui extension with `text/html;profile=mcp-app`, no elicitation, `clientInfo.name` starting `local-agent-mode-`; answerer = ui extension and name exactly `claude-ai`; everything else none. `request_permission` listed on asker and answerer; the other two on the answerer only; a wrong-role call gets the SDK's own unknown-tool error, byte for byte as for a name that doesn't exist.
- The answering tools refuse a request whose asker is this process (ID and start time). Only an asker process reads approvals for access, and only its own; every process reads live form `once` windows for the landing refusals and `list_grants`.
- `approvals.json` sits beside the settings file in use (so `ONENOTE_MCP_SETTINGS_PATH` isolates it and the guard's settings-folder rule covers it); read-modify-write under `Local\OneNoteMcp.Settings` via `SettingsWriter.RunLocked`, temp file then `File.Replace`, expired entries dropped on every write; holds kinds, keys, names, never page content. Mutex never held across a wait.
- Form: one inline script, its sha256 computed from the embedded bytes at start, `default-src 'none'`, no `'unsafe-inline'` for scripts, no inline handlers, CSP sent as `_meta.ui.csp` on the `resources/read` content; every value set with `textContent`; names via `DialogText.Shown`. After an answer it posts one `ui/message` line that says it came from the permission form and names nothing (no notebook, section or path).
- Form-made grants: `grantedVia: "elicitation"` plus optional `prompt: "form"`; `schemaVersion` stays 1.
- Version: `<Version>` becomes the next minor after the highest `v*` tag on origin at build time, `-rc.1` (0.13.0-rc.1 unless entry 3's release candidate is tagged first, then 0.14.0-rc.1).

**Never:**
- No answering tool on the asker, no tool the model can call that creates a grant or approval, no auto-retry of writes.
- No kinds beyond write and read (entry 13), no `instructions` or skill serving (entry 14), no `ModelContextProtocol.Extensions.Skills` package, no path move (own story).
- Don't copy the probe wholesale (`spikes/mcp-apps-probe/`); learn from it. No real notebook names, user paths or account IDs in any file.
- CLI `grant` keeps its name matcher; permanent-delete confirmation keeps its typed name.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Asker write, no grant | write call | `WriteNotGranted`, retryable, `permissionRequestId`, userAction: call `request_permission`, wait, retry same call | — |
| Retry before answer | same process, kind, key | same request ID, no second request | — |
| Form never fetched | `request_permission` called, no fetch for 30 s | retry keeps ID, userAction adds "if no permission form appeared…" CLI hint | request stays answerable |
| Allow write | answerer, notebook still open at same key | write grant saved (`prompt: form`); retry succeeds | COM failure or `SettingsInvalid` at answer: refused, form shows why, request stays pending |
| Allow read | lifetime once / hours / untilRevoked | once: approval window `readGrants.onceMinutes` from answer, bound to asker; others stored in `settings.json` | section not open at same key: refused |
| Deny | write / read | retry gets `WriteNotGranted` / `ReadNotGranted`, retryable; the next retry makes a new request | — |
| Second Allow, expired, 21st pending | — | "already answered"; expired refused; oldest pending dropped | — |
| Same-process answer, forged entry | answerer = asker pid+start; entry bound to other/dead process | refused; ignored | — |
| Claude Code (elicitation) | write / read | one dialog, Allow/Deny, no text field; read keeps lifetime choice | decline/cancel as today |
| Neither role nor elicitation | write / read | today's CLI `userAction`, no request made | — |

</frozen-after-approval>

## Code Map

- `Directory.Packages.props`, `src/OneNoteMcp.Server/OneNoteMcp.Server.csproj` -- `ModelContextProtocol` 2.3.1 → 2.4.1, add `ModelContextProtocol.Extensions.Apps` 2.4.1; suppress `MCPEXP*` by name in Server only. `Directory.Build.props:4` holds `<Version>`.
- `src/OneNoteMcp.Server/ServerSetup.cs` -- one registration shared with tests; add tools, form resource, `.WithMcpApps()`, and list/call filters per role beside the existing `AddCallToolFilter` (argument check must still run).
- `src/OneNoteMcp.Server/Grants/ElicitationGrantPrompt.cs` -- `WriteRequest` (line ~223) and read `Request` (line ~85) lose the typed-name field; `ReadWrite`/`Read` adapt. `For(server)` is called by 20 tools (`rg "ElicitationGrantPrompt.For"`): replace with one factory that picks elicitation, form, or none by role.
- `src/OneNoteMcp.Core/Access/GrantPrompt.cs` -- `IGrantPrompt`, `GrantPromptStatus`, questions; add a pending-request outcome; drop `ExpectedText` where unused after one-click.
- `src/OneNoteMcp.Core/Access/WriteGrantDialog.cs` -- drop typed-name matching; Accept saves the grant for `missing.Key`; map the form outcome to `WriteNotGranted` + `permissionRequestId`.
- `src/OneNoteMcp.Core/Access/GrantDialog.cs`, `ReadAccess.cs`, `OnceWindows.cs` -- read dialog; `IsOpen`/`OpenedBy` (own process) and `Live` (landing refusals, `OnceGrants()` for `list_grants`) must also see form once windows from the approvals store.
- `src/OneNoteMcp.Core/Writes/WritePipeline.cs:146` -- step 1 raises the dialog via `context.Prompt`; deadline pause unchanged.
- `src/OneNoteMcp.Core/UseCases/ToolCallContext.cs` -- carries `Prompt`; no role leakage into use cases beyond the prompt.
- `src/OneNoteMcp.Core/OneNoteException.cs`, `Results/ToolError.cs`, `Results/ToolErrors.cs` -- optional `permissionRequestId` (nulls omitted).
- `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs` (`NotebookGrant` :149, `ProtectedSectionGrant` :110), `SettingsStore.cs` (:249, :455 validation), `SettingsWriter.cs` (:56, :151 writes, `RunLocked` :97) -- optional `prompt` (`"form"` only).
- `src/OneNoteMcp.Core/UseCases/ListGrantsUseCase.cs` -- rows gain `prompt`.
- `src/OneNoteMcp.Com/DarkMode/IProcessLiveness.cs` -- existing start-time read; reuse behind a Core port for the asker's identity.
- `src/OneNoteMcp.Server/Hooks/SettingsGuard.cs` -- since #260 (merged) the folder rule guards the settings folder in use, the default `%USERPROFILE%\.onenote-mcp` in every path form and the old `%APPDATA%\OneNoteMcp`, so a file write to `approvals.json` there is already denied and `SharedFolderGuardTests` has one shell case for it; add `approvals.json` beside `settings.json` in the "named in any `OneNoteMcp` / `.onenote-mcp` folder" shell and file rules, with tests (file write, shell naming it, with the settings override).
- `src/OneNoteMcp.Server/Cli/UninstallCommand.cs` -- after #260 `AddSettingsFiles` (:416) runs for every settings file the purge covers (`SettingsFiles` :524: the resolved one, the shared default folder, the old Roaming folder) under the settings mutex: add `approvals.json` and its temp files beside each.
- `tests/OneNoteMcp.Tests/ContractSnapshot.cs`, `ToolContractTests.cs`, `Contract/tool-contract.json`, `McpSdkBindingTests.cs` (`SnapshotToolNames_AreAllThirtySevenTools` :398, unknown-tool text :183) -- per-role snapshots.
- `spikes/mcp-apps-probe/Program.cs`, `form.html` -- reference only: role filter, `McpAppUi` visibility, CSP hash, postMessage JSON-RPC, `ui/message` fallback to array form.

## Tasks & Acceptance

**Execution:**
- [x] `Directory.Packages.props`, `src/OneNoteMcp.Server/OneNoteMcp.Server.csproj`, `Directory.Build.props` -- SDK 2.4.1 + Apps 2.4.1, version bump; build with `-warnaserror` and fix 2.4.1 breaks before anything else -- isolates SDK fallout.
- [x] `src/OneNoteMcp.Core/Access/FormRoute.cs` (new) -- role from (client name, ui capability, elicitation); which form tools a role lists and accepts -- AD-6 roles as a pure, testable rule.
- [x] `src/OneNoteMcp.Core/Access/ApprovalsStore.cs` (new) -- `approvals.json` owner, beside the settings file in use (default `%USERPROFILE%\.onenote-mcp`, since #260; tests isolate it through `ONENOTE_MCP_SETTINGS_PATH`); RMW under `RunLocked`; expiry drop; 20-pending cap; asker identity port -- AD-10.
- [x] `src/OneNoteMcp.Core/Access/PermissionRequests.cs` (new) -- lifecycle for write and read: get-or-make, form asked, fetched, 30 s hint, answer with per-kind re-check through the gateway, deny consumption, already answered, expiry, own-process refusal, form once windows -- AD-6 Approval lifecycle; uses an injected `TimeProvider`.
- [x] `src/OneNoteMcp.Core/Access/FormGrantPrompt.cs` (new), `GrantPrompt.cs`, `WriteGrantDialog.cs`, `GrantDialog.cs`, `ReadAccess.cs`, `OnceWindows.cs` -- asker prompt returns a pending outcome; dialogs map it to the errors with `permissionRequestId`; read access sees own form once windows; landing checks and `OnceGrants` see all; one-click Accept path -- integration seam.
- [x] `src/OneNoteMcp.Core/OneNoteException.cs`, `Results/ToolError.cs`, `Results/ToolErrors.cs` -- optional `PermissionRequestId` -- AD-9.
- [x] `src/OneNoteMcp.Core/Settings/SettingsSnapshot.cs`, `SettingsStore.cs`, `SettingsWriter.cs`, `UseCases/ListGrantsUseCase.cs` -- optional `prompt` member read, validated, written, listed -- AD-6, AD-10.
- [x] `src/OneNoteMcp.Server/Grants/ElicitationGrantPrompt.cs` + new `Grants/GrantPrompts.cs` factory; swap the 20 `For(server)` calls -- one-click dialogs and role-picked prompt.
- [x] `src/OneNoteMcp.Server/Tools/PermissionTools.cs` (new), `Grants/PermissionForm.cs` (new), `Grants/permission-form.html` (new, embedded) -- three tools (`request_permission(permissionRequestId)` only; entry 13 adds revoke arguments), `McpAppUi` with app-only visibility for the two answering tools, resource with computed CSP hash and `_meta.ui.csp`; the form handles both kinds, read shows the lifetimes the dialog offers -- AD-6 The form.
- [x] `src/OneNoteMcp.Server/ServerSetup.cs` -- register tools, resource, MCP Apps, role filters (list hides, call refuses with the SDK unknown-tool error) -- AD-6, AD-14.
- [x] `src/OneNoteMcp.Server/Cli/UninstallCommand.cs` -- purge `approvals.json` under the mutex -- AD-19.
- [x] `tests/OneNoteMcp.Tests/` -- new `FormRouteTests`, `ApprovalsStoreTests`, `PermissionRequestsTests` (fake connections, fake clock, fake identities; every matrix row), `PermissionFormTests` (CSP hash equals sha256 of the embedded script; one script; no inline handlers; no `innerHTML`; hostile name passes through as text), guard tests for `approvals.json` (file write, shell naming it, with the settings override), uninstall purge test, updated dialog tests for one click; per-role contract snapshots (elicitation, asker, answerer, neither) with tool count per role -- AD-16, AD-14.
- [x] `README.md` -- one-click dialogs; the desktop form flow; Safety model: `clientInfo` is self-declared, the chat line appears as a user turn, nothing guards `approvals.json` on the desktop, apps tested in -- AD-6 Limits.

**Acceptance Criteria:**
- Given the four connection kinds, when `tools/list` runs, then each matches its checked-in snapshot and the answering tools appear only for the answerer.
- Given an asker and an answerer process sharing a temp settings folder, when the asker's write fails, the answerer answers Allow, and the asker retries, then the write passes the grant check and `list_grants` shows the grant with `prompt: "form"`.
- Given `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`, when run, then both pass.

## Implementation Notes

- Implemented directly in the build session, not by a subagent: each tool call here is capped at 10 minutes, too short for one implementer to carry the whole story. The plan stayed the sole source of truth.
- Plan updated before build (#260 merged): approvals.json default is %USERPROFILE%\.onenote-mcp beside settings.json; purge and guard line numbers follow #260's code; manual check 6 now runs in this sitting; Open Questions marked answered.
- Decision: version 0.13.0-rc.1 (local tags: highest is v0.12.0-rc.1; AD-14 next minor). Re-check the highest v* tag on origin at merge time.
- Decision: asker identity is a Core value, ProcessIdentity(pid, start UTC), filled in Server from OneNoteMcp.Com.DarkMode.ProcessLiveness (the existing start-time read), so Core stays free of Com (AD-16). Tests inject identities.
- Decision: the role is decided lazily, the first time a list, call or prompt needs it after initialize has named the client (FormConnection.Decide keeps the first answer), since stdio is one connection per process. Before the client is named nothing is decided.
- Decision: the wrong-role call throws McpProtocolException("Unknown tool: '<name>'", InvalidParams) before the argument check; FormRouteTests compares it byte for byte with the SDK's own error for a name that doesn't exist.
- Decision: per-role snapshots are one "roles" object in tool-contract.json (elicitation, asker, answerer, neither: lists of names) beside the 40 full tool schemas, not four copies of the schemas; FormRouteTests checks each role's wire tools/list against it. McpSdkBindingTests now connects as the answerer, which lists every contract tool, so every tool's argument binding stays reachable.
- Decision: the form's style block is allowed by its own sha256 hash too, so the policy has no 'unsafe-inline' at all (the spine's rule, stricter than the plan's "for scripts").
- Decision: McpApps.ApplyAppUiAttributes runs inside CloseInputSchema, so _meta.ui is on every copy of the three tools (WithMcpApps alone left it off GetServices<McpServerTool>()).
- Decision: request_permission on the asker accepts only its own process's request (ObjectNotFound otherwise); on the answerer any live one, since the host may look up the UI tool there.
- Decision: write Allow saves the grant with the live notebook's displayed name and ID from the answer-time re-check; read Allow likewise with the live section's name and ID.
- Decision: answer_permission errors: unknown/expired ID ObjectNotFound (not retryable); already answered or own process InvalidArgument (not retryable); target not open ObjectNotFound (retryable); a read Allow without an offered lifetime InvalidArgument. The three form tools run as OperationClass.Read (no OneNote write).
- Decision: one-click Allow in Claude Code saves the write grant for the write's own notebook key with no second hierarchy read (the typed-name match it replaced needed one); step 1 re-runs and re-resolves the notebook anyway.
- Decision (AD-14 test): the guide skill must name every contract tool, so plugin/skills/guide/SKILL.md gains the minimum: one-click wording, and one sentence on request_permission and the two app-only tools. The full guide and instructions stay entry 14's.
- The plugin guard now also matches approvals.json by name in any OneNoteMcp or .onenote-mcp folder (file writes and shell text); the settings-folder rule already covered the file itself.
- Decision (Phill, Inbox, 2026-12-06): the plugin guard refuses any shell command that starts the OneNoteMcp server (exe or dll by name or path, quoted or not, directly or via `&`, `Start-Process`, `cmd /c`, `start`, `dotnet OneNoteMcp.dll`, `dotnet run` of OneNoteMcp.Server), with a new StartReason; `grant` and `uninstall` keep GrantReason and PurgeReason. Reason: in Claude Code the model could start two copies by hand, one posing as the desktop chat's asker (`local-agent-mode-*`) and one as the form's answerer (`claude-ai`), and approve its own grant through answer_permission. SettingsGuard.RunsServer decides "runs" by command position, so mentions (git, grep, ls, OneNoteMcp.exe.sha256) stay allowed. Three earlier allow-cases that ran the exe with `--version` or `hook guard-settings` now deny and were replaced or moved.
- Tests after review patches: unit suite 5922 passed, 4 skipped, 0 failed (before the build: 5833 passed plus the version-snapshot failure the SDK bump caused). New: PermissionRequestsTests (33, every matrix row), FormRouteTests (30: role rule, per-role wire lists, unknown-tool parity, end-to-end asker and answerer hosts for a read and a write, deny, neither, Claude Code one click for read and write), PermissionFormTests (6), ApprovalsGuardTests (11), SettingsPromptTests (7), one purge test. pack-plugin.ps1 built dist/onenote-0.13.0-rc.1-win-x64.zip; claude plugin validate --strict dist/stage/onenote passed.
- Left uncommitted, as the build's dispatch asked; bmad-build's commit step was skipped.
- The review's staged diff file held only the new files; the reviewers read the tracked changes with git diff against the baseline themselves.
- Not run (hitl): the Verification section's manual checks 1-9, for the live sitting with Phill.

## Plan Change Log

- 2026-12-06, before build: #260 merged, so the Code Map's guard, purge and approvals-path lines and manual checks 6 and 8 were updated for %USERPROFILE%\.onenote-mcp, and the Open Questions marked answered with Phill's picks. Nothing frozen changed.

## Review Triage Log

Pass 1 (quick lens, run as three reviewers split by area, Core, Server, tests and docs, to fit the tool time limit): 2 medium, 7 low (all patched), 1 low rejected, 4 rejected as false or by the spine.

| # | Finding | Verdict | Route | Evidence / action |
|---|---|---|---|---|
| 1 | A read `once` Allow ignored an invalid settings.json | medium | patch | Real: only the lasting kinds wrote settings. Now an invalid or newer file refuses the answer (EnsureWritable); test AllowRead_Once_WithSettingsInvalid. |
| 2 | ApprovalsStore.Update treated an unreadable or newer approvals.json as empty and overwrote it | medium | patch | Real: an IOException or a newer schemaVersion now refuses the write with SettingsInvalid; only a non-JSON file is replaced. Tests for both. |
| 3 | A write Allow can save the grant and then fail on the approvals.json write, reporting failure | low | reject | Needs a disk failure between two writes under one mutex; a second Allow re-saves the same grant harmlessly; the fix adds rollback logic. |
| 4 | A Deny answered late expired with the request, so a retry after it made a new request | low | patch | Real: entries now live 10 minutes from the answer too; test ALateDeny_StillReachesTheNextRetry. |
| 5 | The `once` window used the answerer's onceMinutes at answer time, not the minutes the form showed | low | patch | Real: now the request's OnceMinutes (what the user saw); test updated. |
| 6 | Declined-in-form refusals carry no permissionRequestId | false | reject | The spine asks for the ID only on a pending refusal; the next retry makes a new request. |
| 7 | The form's `.catch` said "try again" but left both buttons disabled | low | patch | Real: buttons re-enabled. |
| 8 | AskWriteAsync read its answer through the file-path reader | low | patch | Real coupling: both now use ReadAllowOrDeny; ReadWrite's parameter renamed objectNameField. |
| 9 | Wrong-role refusal copies the SDK text, and tests compare only literals | false | reject | FormRouteTests compares the refusal with the SDK's own no_such_tool reply (name swapped) as well as the literal. |
| 10 | Role decided lazily; a Core path outside a tool call would see None | false | reject | Every access check runs inside a tool call, whose role filter decides first; recorded as a Decision. |
| 11 | The form resource is listed on every connection | false | reject | The spine hides only the form's tools by role; the resource is static and names nothing. |
| 12 | No wire test of an asker write through the role-picked prompt | medium-gap | patch | Added Write_InTheDesktopChat_… (create_section on the asker, Allow on the answerer, retry past the grant check, list_grants prompt form). |
| 13 | Matrix rows "neither: write" and "Claude Code: write" not tested on the wire | low | patch | Added Write_NeitherRole_… and Write_InClaudeCode_TheDialogIsOneClick_WithNoField. |
| 14 | The chat-line test was weak | low | patch | Real and worse than reported: its regex matched another `var text`. The form's variable is now chatLine and the test pins its start and its `what` (from the kind only). |
| 15 | README tables leave out the three tools; the 30-second hint was described as "instead" | low | patch | Rows added; wording now says the CLI route is added and the request stays answerable. |

## Design Notes

- Request identity: one pending request per (asker pid+start, kind, target key); the tool name is recorded for the form's words, not matched, since a write grant covers the notebook whatever the tool.
- Write Allow writes the lasting grant at answer time, so the retry passes the normal settings check; no approval is consumed. Read `once` is the only approval the asker consumes by time window. Deny is a one-shot record the next retry consumes.
- The answer-time re-check needs COM in the answerer process; it runs before the mutex is taken, never inside it.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors.
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass, including the four role snapshots.
- `pwsh -File scripts/pack-plugin.ps1` then `claude plugin validate --strict dist/stage/onenote` -- expected: passes.

**Manual checks (live sitting with Phill, hitl; a test notebook only):**
1. Desktop app (`.mcpb` built by hand from this build, as in entry 2): a write to a notebook with no grant shows the form once in the chat; Allow; Claude retries by itself from the `ui/message` line, which names nothing; the write goes through.
2. Desktop app: a protected-section read shows the form with lifetimes; Allow `once` and, separately, `hours`; the read goes through. Deny on a third ask refuses with `ReadNotGranted`.
3. Claude Code (plugin build): write and read dialogs are one click (Allow/Deny, read keeps lifetimes); `/mcp` lists no form tools.
4. Cross-app: a grant made in the desktop form shows in Claude Code's `list_grants` as `prompt: form`, and one made in Claude Code works in the desktop chat (spike #253 check 9's confirmation with a real grant).
5. `Local\` mutex sharing: with a desktop-run server and a Claude Code server both up, check (Sysinternals `handle -a OneNoteMcp.Settings` or Process Explorer) that both hold the same `\Sessions\<n>\BaseNamedObjects\OneNoteMcp.Settings` object, and that the write lock name is shared likewise; record the result in the spine's Deferred row.
6. In-place `schemaVersion` raise, desktop half (#260 is merged, so this runs in this sitting): on a PC with an old `settings.json` in the real `%APPDATA%\OneNoteMcp` and no new one in `%USERPROFILE%\.onenote-mcp`, the first desktop-run start copies it there and raises the old file's `schemaVersion` in the real file (no new file in `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\OneNoteMcp`).
7. #239 large results: a result over `results.inlineMaxChars` in the desktop chat takes `meta.result` and `read_result` returns it whole; record whether the `.mcpb` should set a lower value.
8. #239 removal: remove the extension in the desktop app; record what stays (exe folder, `%USERPROFILE%\.onenote-mcp` with `settings.json` and `approvals.json`) and confirm `uninstall --purge` paths cover them (run purge only with Phill's yes).
9. Record every result, dated, in `spike-in-chat-form-safety-findings.md`'s successor note or this plan's Implementation Notes, and the Deferred row updates in the spine.

## Open Questions

Answered by Phill (plan approved, 2026-12-06): 1 (a), done as #260 and merged before this build; 2 (a); 3 (a).

1. Where does the `%USERPROFILE%\.onenote-mcp` move go? (a) its own story, before this one (recommended: it touches about a dozen files outside the form route, settings path, journal second source, opened copies, pending writes, dark-mode marker, logs, guard path forms, purge, two new warnings, and is a full build session alone); (b) inside this story (one session can't hold both); (c) its own story after this one (the desktop form would first ship grants that Claude Code can't see).
2. Keep the one-click dialogs in this story? (a) keep (recommended: same two dialog classes change for the form anyway, about 100 lines); (b) split to a small story.
3. Version if entry 3's release candidate is tagged while this is in review: (a) take the next minor after the highest tag at merge time (recommended, AD-14's rule); (b) fix 0.13.0-rc.1 now.

## Live check results (2026-12-06, Phill; desktop app with the hand-built 0.13.0-rc.1 .mcpb, Claude Code with onenote-dev on the same build)

1. Desktop write form: passed. MCP Test Desktop (no grant) showed the write form once; Allow saved the grant and the page was made after the line was sent (owner screenshots).
2. Desktop read form: passed. Allow for 5 minutes and for 1 hour both let the read through; Deny refused and Claude reported it (owner screenshots).
3. Claude Code dialogs: passed. The write dialog was one click; the read dialog was Allow/Deny plus the lifetime list, with no name to type (Phill, Inbox).
4. Cross-app: passed. The desktop form's read grant listed in Claude Code with `prompt: "form"` (list_grants); a write grant made in Claude Code let the desktop chat write to that notebook with no form.
5. `Local\` mutex sharing: passed. Sysinternals handle shows the desktop-run servers and Claude Code's servers all use `\Sessions\1\BaseNamedObjects` (no AppContainer namespace), so `Local\OneNoteMcp.Settings` and the write lock name one object across both apps.
6. In-place schemaVersion raise: passed. The first desktop-run start logged "settings.json copied from the old AppData folder to the profile folder; the old file's schemaVersion was raised", and no OneNoteMcp folder appeared under the package's LocalCache.
7. #239 large results: passed. A full page listing of a large test notebook came back through `meta.result` and Claude worked through it; no lower `results.inlineMaxChars` is needed for the .mcpb.
8. #239 removal: removing the extension deletes its exe folder and its settings entry; `%USERPROFILE%\.onenote-mcp` (settings.json, approvals.json, journal, logs, pending-writes) stays, and `uninstall --purge` covers it (UninstallCommand, default shared folder). Purge was not run.

Found on the way: the desktop host stages the form's `ui/message` line in the message box under a "Use caution" note; the user presses Enter, then Claude retries (README and spine AD-6 updated). The guard now refuses any shell command that starts the server (Phill's pick after the security review).
