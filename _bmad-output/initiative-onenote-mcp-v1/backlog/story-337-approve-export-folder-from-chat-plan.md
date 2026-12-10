---
title: 'Approve a new export folder from the chat'
type: 'feature'
ticket: '337'
created: '2026-12-10'
status: 'built'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

# Story #337: approve a new export folder from the chat

## Intent

**Problem.** `publish` writes only under `exportRoots`. A path anywhere else is `ExportPathNotAllowed`, not retryable, and its `userAction` says only the user can change `exportRoots` by editing `settings.json` (`src/OneNoteMcp.Core/Writes/ExportTarget.cs`, `NotAllowedUserAction`; spine AD-11 Exports, "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)"). A non-technical user who asks for "my Downloads folder" has no way forward in the chat (rc.5 run, Use it page example 14).

**Approach.** When a `publish` target is outside every export root, and every other step-1 check has passed, the server asks the user, through the same two routes as a write grant (the elicitation dialog, or the in-chat permission form), whether to allow exports to the target's folder. An Allow adds that folder to `exportRoots` in `settings.json`, so this export and later ones go there. Some folders are never offered (below). The removal goes through `request_permission` with `kind: revoke`, as for other grants.

This changes epic 3 decision Q8 (Phill, 2026-11-12, option a: "the user manages `exportRoots` by editing `settings.json` by hand… No new CLI"). Hand editing stays; the chat becomes a second way in.

## What exists today (read this session)

- **Export roots.** `settings.json` `exportRoots[]`, absolute paths. Absent means the default `Documents\OneNote Exports` (`SettingsSnapshot.cs`, `ExportRoots.Default`; `SettingsStore.ReadExportRoots`). Read at every call. No writer method exists for it (`SettingsWriter.cs` writes grants only).
- **The target check.** `ExportTarget.Resolve` → `UnderARoot`: extension, no `:` after the drive, `FilePathGate.Canonical` (GetFullPath, links and junctions followed one hop at a time, UNC, device and mapped network drives refused), inside a root (`PathUnder.IsUnder`, segment boundary, case-insensitive), nothing there yet. `PublishUseCase` runs it in step 1 (before `RefuseLocked` and `CheckReadGrant`) and again under the lock in `Validate`.
- **Export roots are also protected roots.** `Protection.RootsOf` = export roots + backups folder + opened-copies folder + legacy roots (AD-21 What's protected, entry 15, epic 3 Q11). A section whose path lies under an export root counts as password-protected, so a plaintext `.one` export stays guarded when reopened.
- **The export-root guard** (`ExportRootGuard`, AD-11 entry 15 Q1, backlog 13): while a root holds an open notebook of the user's (without the opened-copies marker) or lies inside one, or is a OneDrive folder or one folder below one, reads warn and **every write fails `SettingsInvalid`**.
- **The permission form** (AD-6 Form route, Approval lifecycle; `PermissionRequests.cs`, `ApprovalsStore.cs` `PermissionKinds`, `permission-form.html`, `PermissionTools.cs`). Kinds: `write`, `read` (lasting or `once`), `delete`, `files`, `folder` (one-call), `revoke`. Requests are bound to the asking process, live 10 min, are single-use, at most 20 pending; the answerer re-checks per kind before writing anything. Revokable grant kinds today: `writeNotebook`, `permanentDeleteNotebook`, `readSection` (`PermissionRequests.RevokableKinds`).
- **The closest precedent** is the `folder` kind (`create_notebook`'s location, AD-7 `Create`): a folder chosen by the user, re-checked at answer time by a `folderCheck` callback, with `NotebookFolders.OwnFolders` and `InsideANotebookFolder` as refusals.

## 1. Design

### 1.1 When a request is made

`publish` step 1 changes order. Today `ExportTarget.Resolve` runs before `RefuseLocked`/`CheckReadGrant`. New order:

1. Object checks as today (kind, format, notebook package checks, EMF).
2. `snapshot.EnsureWritable()`.
3. `ExportTarget.Resolve` split in two: `ExportTarget.Classify(raw, roots, format)` returns either `Allowed(target)` or `OutsideRoots(target, folder)` (the canonical target and its canonical parent folder), and throws every other refusal exactly as today (`InvalidArgument` for a malformed, network or device path, the extension, `FileExists`). Only "it isn't inside an export root" becomes `OutsideRoots`. A relative path always lands under the first root, so it is never `OutsideRoots`.
4. `RefuseLocked` and `CheckReadGrant`, as today. So the user is never asked about a folder for a call those checks refuse (the rule AD-7 step 1 already follows for the write-grant dialog, 3.14 Fable review).
5. If `OutsideRoots`: `ExportFolderCandidate.Check(folder, snapshot, oneDrive, openNotebooksXml)` (new, pure, in Core). A never-approvable folder (1.5) is `ExportPathNotAllowed`, not retryable, its message saying why, and **no request is made**. Otherwise the server asks (1.3), then re-resolves with the new roots.

Under the lock (`Validate`), `ExportTarget.Resolve` runs again against a fresh `settings()` read; with the folder approved it now passes as any root does. If the user approved but the folder changed underneath (a junction swapped in), the re-resolve's canonical target differs and the call fails `ExportPathNotAllowed` as today.

### 1.2 What is approved

- **The target's own folder**, canonical (links followed), which **must already exist**. "Save it in Downloads" approves `%USERPROFILE%\Downloads`; once approved, its subfolders are inside it too (`PathUnder`). A target in a folder that doesn't exist yet is `ExportPathNotAllowed` with a `userAction` to export into an existing folder (open decision D3).
- It is appended to the end of `exportRoots`, so the first root, where relative names land, never changes. When `exportRoots` is absent from the file, the writer writes only the new folder plus `exportRootsIncludeDefault: true`, and readers put the computed default first (as built, Fable F10 and the build review).
- A record of the approval goes in a new top-level member, `exportRootsAdded{<canonical folder>: {grantedAt, grantedVia: "elicitation", prompt?: "form"}}`. Older readers ignore unknown members (AD-10), and `exportRoots` stays an array of strings, so a released server reads the file unchanged and simply sees one more root. The record tells `list_grants` and the revoke which roots came from the chat.

### 1.3 What the user sees

The dialog and the form show the same words (`PermissionWords.ExportFolder`, new):

> **Allow exports to your Downloads folder?**
> Claude asked to save an export in this folder:
> `C:\Users\…\Downloads` (full canonical path, as shown to the user only)
> If you allow it, Claude can save exports here and in folders inside it until you remove it. The folder is added to your export folders in settings.json.
> [optional line] This folder is synced to OneDrive, so files saved here are uploaded.
> **Allow** · **Deny**

- The friendly name ("your Downloads folder", "your Desktop", "your Documents folder") is used **only when the canonical folder equals that known folder's canonical path exactly** (`SHGetKnownFolderPath`, `FOLDERID_Downloads`; .NET's `SpecialFolder` has no Downloads). Otherwise the title is "Allow exports to this folder?". The **full path is always shown**: a folder named "Downloads" elsewhere must not borrow the label.
- The path and names go to the user only (dialog or `get_permission_request`, app-only), never into a tool result or a log (AD-9, AD-13). `request_permission`'s result stays nameless, as today.
- The form's chat line after an answer: "Permission form: you allowed the export folder Claude asked for. Claude will retry." (no path, per AD-6 The form).

### 1.4 The three client routes

| Client | What happens |
|---|---|
| **Declares elicitation** | Step 1 raises the dialog (Allow/Deny), with the deadline paused as for the write-grant dialog. Allow: the writer appends the root under `Local\OneNoteMcp.Settings`, after re-running `ExportFolderCandidate.Check` on a fresh snapshot inside the lock; then the call goes on in the same call. Decline/cancel: `ExportPathNotAllowed`, **retryable**, `userAction` "the user declined; export into an export folder, or ask again". |
| **Form route only** (asker connection, AD-6) | `ExportPathNotAllowed`, retryable, with `permissionRequestId` and the standard `userAction` (call `request_permission`, wait, retry the same call once). Kind `exportFolder`, keyed by the canonical folder, lasting like `write`: the answerer re-checks and writes `exportRoots` + `exportRootsAdded` at answer time; the retry then resolves normally. Deny: the retry gets `ExportPathNotAllowed`, retryable, once; a later retry makes a new request. The 30 s "form never opened" rule and the CLI-free fallback text apply as for other kinds. |
| **Neither** | Today's `ExportPathNotAllowed`, not retryable, its `userAction` unchanged in substance: the user adds the folder to `exportRoots` in `settings.json` (D6: no new CLI). |

### 1.5 Never approvable from the chat

`ExportFolderCandidate.Check` refuses, at request time and again at answer time and inside the settings lock, when the canonical folder **or its plain form**:

1. is not a fully qualified local path, or is a UNC, device or mapped network path, or reaches one through a link (already `FilePathGate.Canonical`);
2. holds a control, format (bidi included), or line/paragraph separator character anywhere in its path (spoofing what the dialog shows);
3. is a drive root (`X:\`);
4. is, is inside, or is a parent of: the Windows folder, Program Files (both), ProgramData, the user profile folder itself (inside it is fine: Downloads, Desktop, Documents), AppData Roaming, Local and LocalLow (so Temp, OneNote's cache, Startup are covered);
5. is, is inside, or is a parent of one of OneNoteMcp's own folders (`NotebookFolders.OwnFolders`: settings folder, journal folder and its `backups`, `%USERPROFILE%\.onenote-mcp`, the old `%APPDATA%\OneNoteMcp` and `%LOCALAPPDATA%\OneNoteMcp`) or the opened-copies folder;
6. would make `ExportRootGuard.Problem(roots + candidate, openNotebooks)` non-null: it holds an open notebook of the user's, or lies inside one, or is a OneDrive folder or one folder below one. **This is not optional**: approving such a folder would make every write fail `SettingsInvalid` and turn the user's notebook into a protected one;
7. lies inside a closed notebook's folder (`NotebookFolders.InsideANotebookFolder`, a `*.onetoc2` at or above it);
8. is already an export root (then it isn't `OutsideRoots`; listed for completeness).

The refusal is `ExportPathNotAllowed`, not retryable; its message names the reason class ("a system folder", "a folder OneNoteMcp keeps for itself", "a folder that holds one of your notebooks") without the path, and its `userAction` says to pick another folder, or that the user can edit `settings.json` themselves. Rules 6 and 7 need one `GetHierarchy` (the guard's own 30 s cache) and a directory walk; a COM failure there refuses the request, as the answer-time checks do today (AD-6).

### 1.6 Revoke and listing

- `list_grants` adds rows of kind `exportFolder`: one per `exportRoots` entry, with `grantedVia` from `exportRootsAdded` (`elicitation`, with `prompt: form` when it came from the form) or `settings` for a root the user wrote by hand (including the default). The path is in the row, as notebook paths already are.
- `request_permission` with `kind: revoke` accepts `grantKind: exportFolder` **only for roots recorded in `exportRootsAdded`** (D5). The form names the folder; Allow removes it from `exportRoots` and marks its record `revokedAt`. Roots the user wrote by hand are removed by hand.
- A revoked folder **keeps protecting by path** (D5): `Protection.RootsOf` adds every `exportRootsAdded` entry with `revokedAt`, so a plaintext `.one` exported there earlier stays guarded if it is reopened (epic 3 Q11). Such a folder is no longer an export target, and the write-blocking guard no longer checks it (as built, Fable F1), so the revoke form says plainly: "Files already saved there stay, and OneNote copies there stay protected."

## 2. Strongest case against

**The case against doing this at all.** Today the export boundary is a file the model can't change (the plugin guard blocks `settings.json`) and that the user must edit on purpose. Every chat route to widen it gives a prompt-injected model a one-click path to a new place for files to land, and the one click is the only gate. AD-6 Limits already concedes that elicitation hooks can auto-answer dialogs and that headless runs cancel them. Widening the export boundary is also *lasting*: unlike a `files` or `folder` one-call approval, an exported folder stays until revoked, so one careless click is permanent. And because export roots double as protected roots, every approval silently changes what counts as protected.

Why go ahead anyway: the same objection applies to write grants, which are lasting, one click and through the same routes, and Phill accepted that (Inbox, 2026-12-06). An export writes a copy the user asked for; it changes nothing in OneNote. The real risks are where the copy lands and what the root does to protection, and those are handled below.

| Risk | How the design answers it |
|---|---|
| **A prompt-injected page asks for an export** ("export this notebook to C:\…\Shared\x.onepkg") | The form or dialog is required for every new folder and shows the full canonical path, not a label the model chose. The server's instructions already say exports happen only when the user asks (AD-11). Content in a protected section still needs its read grant (AD-21 Copies outside OneNote), checked before the folder is asked about. Accepted gap, as for write grants: a user who clicks Allow on a path they don't read is not protected. |
| **Steering exports into a synced or cloud folder** (OneDrive, a SharePoint library, Dropbox) to get content off the machine | A OneDrive folder itself or one level below is never approvable (rule 6, the existing shallow-root rule). Deeper OneDrive folders get the "synced to OneDrive, so files saved here are uploaded" line (D1). Other sync clients (Dropbox, Google Drive, SharePoint libraries synced outside the OneDrive account folders) **can't be detected reliably**; the full path is the user's only cue. Inferred, not measured: whether the Cloud Files sync-root registration could detect them; a follow-up spike if Phill wants it. Note the default root already sits in OneDrive on PCs with Known Folder Move, and the guide says that is fine for files. |
| **System folders** (Windows, Program Files, Startup, AppData) as a way to plant a file | Never approvable (rule 4). The extension is fixed by the format (`.pdf`, `.docx`, …, never `.exe`/`.lnk`/`.bat`), and nothing ever overwrites (`FileExists`), so even a mistaken root can't replace a file; this limits harm but doesn't justify allowing them. Startup is under AppData, so it is covered. |
| **OneNoteMcp's own folders** (settings, journal, backups, opened copies, the approvals store) | Never approvable (rule 5). An export there could plant a file the server later reads as a backup or an opened copy. |
| **UNC paths, mapped drives, device paths** | Refused before any request (`FilePathGate.Canonical`, rule 1), as today. A network share is never an export root from the chat. |
| **Path traversal** (`..`, mixed separators, 8.3 short names, trailing dots/spaces) | The request is keyed and shown by the canonical form (`GetFullPath` plus link resolution), and the same canonicaliser re-runs at answer time and under the lock; the export's own target is re-resolved under the lock and must equal step 1's. A short name is canonicalised by `GetFullPath` only as far as Windows expands it; the *display* is the canonical string that the root is stored as, so what the user approves is what is stored. |
| **Junctions and reparse points** (approve `Downloads\x`, which is a junction to `C:\Windows`; or swap a junction in after approval) | Links are followed hop by hop before anything is shown (`FilePathGate`), so the form shows and stores the **target** of the junction, and rule 4 refuses it. A junction swapped in *after* approval: every later export re-resolves the target canonically and must be inside a root, so a folder that now leads elsewhere is outside every root and asks again (or is refused). The stored root is canonical, so a junction under the root that leads out of it fails `PathUnder` (today's behaviour). |
| **A notebook under the folder** (Downloads holds an unpacked notebook the user opened) | Rules 6 and 7. Without them, approving Downloads would make that notebook "protected" and every write fail `SettingsInvalid`. |
| **A spoofed name** (a folder called "Downloads" in a share, or bidi characters reversing the shown path) | The friendly name only on an exact known-folder match; full path always shown; any control/format character in the path refuses the folder (rule 2). |
| **Self-approval through the form tools** | Unchanged AD-6 protections: `answer_permission` is app-only, listed only on the answerer, refused for its own process's request; the plugin guard refuses starting OneNoteMcp by hand. `exportRootsAdded` is in `settings.json`, already guarded in Claude Code; unguarded on the desktop (AD-6 Limits, README). |
| **Approval drift** (the folder is renamed, or a different folder appears at the same path later) | As AD-6 says for notebook grants: a root follows its path. Accepted and stated in the README. |
| **Root accumulation** | Each approval adds one root; `list_grants` shows them; revoke removes them. No cap (D-none); a cap would only block the user. |

## 3. Spine amendments (proposals, for Phill's approval)

- **AD-11 Exports:** replace "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)" with: the user manages `exportRoots` by editing `settings.json`, or approves a new folder from the chat (AD-6 kind `exportFolder`; #337, superseding Q8 for this route); add the never-approvable list (1.5) and the "target's own folder, existing, appended last" rule.
- **AD-6:** under How a grant is created, an export folder approval through the dialog or the form, lasting, stored in `exportRoots` plus `exportRootsAdded`. Approval lifecycle: a request of kind `exportFolder` records the canonical folder and the words shown; at answer time `ExportFolderCandidate.Check` runs again (COM failure or `SettingsInvalid` refuses the answer); Deny is `ExportPathNotAllowed`, retryable. Removing a permission: `grantKind: exportFolder`, chat-added roots only. `list_grants` gains the kind.
- **AD-7 `ExternalWrite`:** step 1 order for `publish` (target classified, then locked and read grant, then the folder prompt); the table row's "must be under `exportRoots`" gains "or approved in step 1".
- **AD-9:** `ExportPathNotAllowed` is retryable when it carries a `permissionRequestId` or follows a declined dialog; otherwise not, as today (table row at line 698).
- **AD-10:** settings shape gains `exportRootsAdded{<folder>: {grantedAt, grantedVia, prompt?, revokedAt?}}`; writing `exportRoots` materialises the default when absent.
- **AD-14:** tool contract change: `publish` description, `request_permission`'s `grantKind` enum, `list_grants` kind, `ExportPathNotAllowed`'s retryability. A minor version bump.
- **AD-21:** What's protected: roots in `exportRootsAdded` marked `revokedAt` stay protected roots (D5).

## 4. Tasks (TDD order)

Each task: write the failing test(s) first, then the code. Unit tests only; nothing here needs OneNote.

1. **Classify the target.** `ExportTarget.Classify` returning `Allowed`/`OutsideRoots`; `Resolve` keeps its contract by throwing on `OutsideRoots`.
   Tests (`PublishToolTests` or a new `ExportTargetTests`): a full path outside every root gives `OutsideRoots` with the canonical parent; a relative path is never `OutsideRoots`; malformed, UNC, device, mapped-drive, `:` stream, wrong extension and `FileExists` still throw their codes; a junction under a temp root leading out classifies by its target.
2. **The candidate check.** New `Core/Access/ExportFolderCandidate.cs` with a seam for known folders (`IKnownFolders`, tests pass made-up ones, as `GuardFolders` does) and the file system.
   Tests (`ExportFolderCandidateTests`, new): each rule in 1.5 refuses with its reason class: drive root; Windows, Program Files, ProgramData, profile itself, each AppData; a parent of the profile (`C:\Users`); every own folder and a parent of one; a folder with a `*.onetoc2` at or above it; an open notebook under it (fixture hierarchy XML); a OneDrive root and one level below; bidi and control characters. Allows: Downloads, Desktop, a subfolder of Documents, a deep OneDrive folder (flagged `synced: true`). Known-folder label only on an exact canonical match. A folder that doesn't exist is refused (D3).
3. **Settings read and write.** `SettingsStore` reads `exportRootsAdded` (unknown members ignored as today; a malformed one is `SettingsInvalid`, as for grants); `SettingsWriter.AddExportRoot(folder, via, prompt)` and `RevokeExportRoot(folder)`.
   Tests (`SettingsStoreTests`, `SettingsReplaceTests`): append keeps order and the first root; absent `exportRoots` is materialised as [default, new]; adding an existing root (any case) is a no-op; duplicate keys in `exportRootsAdded` make the file `SettingsInvalid`; revoke removes from `exportRoots`, keeps the record with `revokedAt`; a hand-written root can't be revoked through it; the writer re-runs the candidate check inside the lock and refuses if it now fails; a newer `schemaVersion` file is refused (AD-10).
4. **Protection of revoked roots.** `Protection.RootsOf` and `ExportRootGuard` include revoked chat roots (D5).
   Tests (`ProtectedByPathTests`, `ExportRootGuardTests`): a section under a revoked root is protected; under a live chat root too; a notebook under a revoked root warns `exportRootHoldsNotebooks`.
5. **Words.** `PermissionWords.ExportFolder` and its revoke words; the synced line; the chat line.
   Tests (`FormKindsTests`, `PermissionFormTests`): title with and without a known-folder match; full path always present; synced line only when flagged; the chat line names no path; a name with markup is set as text.
6. **The request kind.** `PermissionKinds.ExportFolder` (lasting); `PermissionRequests.AskExportFolder` and its answer branch (re-check via an injected `exportFolderCheck`, then `AddExportRoot` with `prompt: form`); `RevokableKinds` gains `exportFolder`.
   Tests (`PermissionRequestsTests`): one pending request per (process, canonical folder); retry before answer returns the same ID; Allow writes the root and a retry passes; Deny gives one declined result, then a new request; expiry after 10 min; answer refused on the asker's own process; answer refused when the check now fails (a notebook opened under it meanwhile) and the request stays pending; COM failure at answer refuses the answer; revoke of a chat root works, of a hand-written root is `InvalidArgument`.
7. **The elicitation dialog.** `IExportFolderPrompt` in Core; `ElicitationExportFolderPrompt` in `Server/Grants`; routing in `GrantPrompts` (elicitation, else form, else unsupported).
   Tests (`PublishToolTests` with the fake client): accept continues the same call and the file lands under the new root, `meta.outputPath` set; decline is `ExportPathNotAllowed` retryable; the deadline is paused during the dialog.
8. **Wire `publish`.** Step 1 order of 1.1; `Validate` re-resolves on a fresh snapshot.
   Tests (`PublishToolTests`): a locked section or a missing read grant is refused **before** any prompt (no dialog raised, no request made); a never-approvable folder makes no request; form route returns `permissionRequestId`; neither route returns today's error; a junction swapped between approval and `Validate` fails `ExportPathNotAllowed`.
9. **Listing and the form page.** `list_grants` rows of kind `exportFolder` with `grantedVia`; `permission-form.html` handles kind `exportFolder` (two buttons, no extra fields) and its revoke.
   Tests (`WriteGrantListingTests`, `PermissionFormTests`, the CSP hash test still green).
10. **Contract and docs.** `publish` and `request_permission` descriptions, `ToolContractTests`/`ContractSnapshot`, version bump in `Directory.Build.props`; README export section and Limits; the guide's `exports-and-packages.md`, `errors.md`, `tools.md` in both `plugin/skills/guide` and `guide-plugin` (`GuidePluginTests` keeps them in step); `ServerInstructions` if the permission paragraph needs the kind.
11. **Spine amendments** of section 3, after Phill approves them, with the dated decision references.

Build and tests: `dotnet build OneNoteMcp.slnx -warnaserror`, `dotnet test tests/OneNoteMcp.Tests`.

## Verify

- Unit: every test above green; `dotnet build OneNoteMcp.slnx -warnaserror` clean.
- **Live, desktop app (from the issue), with Phill:** with this build registered, ask "Save my Trip plans section as a PDF in my Downloads folder". Expect: the permission form appears titled "Allow exports to your Downloads folder?" with the full path; Allow; Claude retries once; the PDF is in Downloads; `settings.json` `exportRoots` ends with the Downloads folder and the default is still first.
- Live follow-ups, same sitting, one run each: a second export to Downloads asks nothing; "Remove Downloads from my export folders" shows the revoke form and Allow removes it; an export asked for in `C:\Windows` (or the drive root) is refused with no form; Claude Code (elicitation) shows the dialog for an export into an existing folder that is neither in OneDrive's top level nor holds a notebook (for example a new empty folder inside Downloads or on another drive), and the file lands. Desktop and Documents are not used here: with Known Folder Move they are `OneDrive\Desktop` and `OneDrive\Documents`, top-level OneDrive folders, which are refused (Fable F4), and Documents usually holds the `OneNote Notebooks` folder, which the notebook scan refuses.
- Record each result, dated, in the spine's Deferred/verification rows.

## 5. Decisions (Phill, 2026-12-10)

Phill approved the plan on 2026-12-10 with:

- **D1 to D7 accepted as recommended**: D1 (b) deeper OneDrive folders approvable with the synced line; D2 (a) lasting only; D3 (a) the target's existing folder; D4 (a) `ExportPathNotAllowed`, retryable with a request ID or after a decline; D5 (a) chat-added roots only, a revoked one keeps protecting; D6 (a) no CLI; D7 (a) for now, `knownFolder` only if the live check shows the model can't find Downloads.
- **Removable drives are allowed**, with a line in the dialog and form saying the folder is on a removable drive (like the synced line).
- **All ten Fable review findings fixed**, as built:
  1. A revoked root stays a protected root but is not checked by the write-blocking guard; a live chat root's guard `userAction` names the revoke. Tested: revoke, open a notebook there, writes still work.
  2. 8.3 short names: each form's long name (`GetLongPathName`) must be the same folder, else refused; the rules run on that one name. One test per alias.
  3. A bounded downward scan for `*.onetoc2` (4 levels, 2,000 folders); a limit or an unreadable folder fails closed; reason "holds one of the user's notebooks".
  4. Known Folder Move: `OneDrive\Desktop` and `OneDrive\Documents` are top-level OneDrive folders and refused, reason "a top-level OneDrive folder; pick a folder inside it"; tested; the Verify step changed.
  5. The open notebooks are read with a direct `GetHierarchy` before the settings lock (a failure refuses); a pure check runs on that XML inside the lock; the guard's cache is never used for approval.
  6. A target outside the roots is classified before any existence probe; `FileExists` comes only after approval's re-resolve. Tested both.
  7. `ExportFolderUnapproved`, a `WritePipeline` catch branch with `PausedAsync` and an asked-once flag; step 1 runs again on a fresh `settings()`; a decline is a retryable `ExportPathNotAllowed`; class comments updated.
  8. A record counts only while its folder is in `exportRoots`; one missing there reads as revoked; re-approval replaces the record and clears `revokedAt`. Each state tested.
  9. Anything under the profiles folder outside the current user's profile (Public, Default, other users) is refused.
  10. The default root stays implicit: readers put the computed default first when every root the file names is a live chat approval; it is never written.
- **Built differently from section 1.6**: `list_grants` lists only the export folders approved from the chat (the revocable ones), not every root. Listing the hand-written roots and the default added a row to every listing, named the user's profile path to the model, and gave no action the model could take.

## 5a. Open decisions as planned (now decided)

**D1. Folders that sync to OneDrive (deeper than one level).**
(a) never approvable from the chat; (b) approvable, the form adds "This folder is synced to OneDrive, so files saved here are uploaded"; (c) no special treatment.
Recommended: (b). The default root is already in OneDrive on Known Folder Move PCs and the guide calls that fine; (a) would refuse Documents subfolders for those users. The shallow rule (OneDrive root or one level below) stays refused either way.

**D2. Lasting only, or also "just this export".**
(a) lasting only; (b) the form offers "This export only" and "Always".
Recommended: (a). A one-time export outside every root would put a plaintext `.one` of a protected section where AD-21's path rule doesn't cover it; (b) would need that format refused or a temporary root. The issue asks for the folder to be added.

**D3. Which folder is approved.**
(a) the target's own folder, which must exist; (b) the nearest existing folder above the target, with the missing ones created on export; (c) the target's folder, created after approval.
Recommended: (a). The checks in 1.5 can inspect a real folder (notebooks under it, junctions), and nothing new is created on the user's disk by the model's choice of name. The user can still name a subfolder after approval: subfolders of a root are already created by the export.

**D4. The error in the form route.**
(a) `ExportPathNotAllowed`, retryable when it carries a `permissionRequestId` or follows a declined dialog; (b) `WriteNotGranted` as writes use.
Recommended: (a). The guide and skill already branch on `ExportPathNotAllowed`; an export takes no write grant, and (b) would send the model to look for one.

**D5. Revoke scope, and whether a revoked folder keeps protecting.**
(a) chat-added roots only, and a revoked one keeps protecting by path; (b) chat-added only, revoked ones stop protecting; (c) any root, including hand-written and the default.
Recommended: (a). Epic 3 Q11 made export roots protected so plaintext `.one` copies stay guarded; (b) would quietly lift that for copies already there. (c) would let a chat click remove the default root, changing where relative names land.

**D6. A CLI for clients with neither dialog nor form.**
(a) none: those users edit `settings.json`, as Q8 decided; (b) `OneNoteMcp grant --export-folder "<path>"` and its `--revoke`.
Recommended: (a). Every supported client has one of the two routes, and Q8 chose no new CLI.

**D7. Letting the model name a known folder.**
The model in a desktop chat may not know the profile path (inferred, not checked). (a) nothing new: the model passes a full path; (b) `publish` takes an optional `knownFolder` (`downloads`, `desktop`, `documents`), resolved by the server, with `path` then a file name inside it.
Recommended: (b), only if the live Verify shows the model can't find Downloads on its own; otherwise (a). Run the Verify's first step on a build without (b) first, since (b) is a second contract change.


## Live-check amendment, 2026-12-10

**Status: decided (Phill, 2026-12-10) and built.** This section supersedes the parts of sections 1 to 5 it names. The record-file approach first proposed here (`exports.json`, E1 to E7) was **not** adopted: Phill chose "by file type" instead.

### What the live check found (PR #350, 2026-12-10)

- **Claude Code** (dialog, export to an existing folder on another drive): passed.
- **(a)** In the desktop app, `~\Downloads\Seed.pdf` was taken as a relative name, so a folder `~\Downloads` was made inside the first export root.
- **(b)** Downloads couldn't be approved: a closed notebook's folder one level down, holding only its `.onetoc2`, tripped the downward notebook scan (Fable F3).

### The decision (Phill, 2026-12-10)

1. **Protection by type, not by folder.**
   - An export folder (every `exportRoots` entry, the default, a folder approved from the chat, and one approved then revoked or removed) protects by path only **loose** `.one` and `.onepkg` files under it: a copy whose own folder holds no `.onetoc2`.
   - A section whose notebook folder holds a `.onetoc2` (a real notebook) is never protected by an export folder, and neither is a notebook's own path.
   - The opened-copies folder, the backups folder and the legacy locations keep full folder-level protection, as today.
2. **Entry 15's guard goes.** Notebooks are no longer affected, so the write-disabling guard (`exportRootHoldsNotebooks`, `ExportRootGuard`) and the approval's downward notebook scan are removed. `ExportRootGuard.MarkerFileName` moves to `OpenedCopies.MarkerFileName`.
3. **No copy into a notebook's folder.** `publish` refuses, at export time, a `.one` or `.onepkg` target whose folder holds a `.onetoc2` or lies inside a notebook's folder (`ExportPathNotAllowed`, not retryable). The approval keeps refusing folders inside a notebook's folder.
4. **`~` and environment variables are refused** (E6, E7).
   - What counts: a leading `~`; `%NAME%`, where NAME is a variable-name shape and never a hex pair, so `%C3%A9` and `%20` pass; `$env:`; a leading `$HOME`.
   - The refusal is `InvalidArgument`, not retryable. Its `userAction` tells Claude to ask the user which folder they meant, suggesting their Downloads, Desktop and Documents full paths.
   - It is wired at each tool's own path argument:
     - `publish`: `path`;
     - `open_package`: `package` and `destination`;
     - `open_notebook`: `path`;
     - `create_notebook`: `folder`;
     - page writes: only for file paths new against the step-3 read.
   - It is never inside `FilePathGate.Canonical`, which serves `pathCache`, temporary folders and hook paths. URL-form link targets are excluded.
5. **Kept from the Fable review of the record approach:**
   - The loose-file rule matches with the existing `Protection` prefix logic (`PathUnder`: canonical and plain forms, segment boundary, ignoring case).
   - Every spine line that still stated the old folder rule is updated: AD-10's invalid-file and `SettingsInvalid` line, AD-21's shallow rule, `open_notebook`, AD-8's journal restore, the `ExternalWrite` row, and entry 15 in AD-11.
   - So are `ReadAccess`'s remembered export roots and shallow check, `Protection.ByPathReason` and `Phrase`, and `PublishUseCase`'s notebook-package advice.
6. **E5 is not adopted.** Top-level OneDrive folders stay unapprovable and the shallow-root rule stays, for this reason:
   - Under the loose-file rule, a web address counts when it maps back to an existing local file with no `.onetoc2` beside it.
   - Whether a cloud notebook's sections exist as such local files in the OneDrive folder is unmeasured.
   - So a root that is the OneDrive folder may still protect the user's own cloud notebooks. The shallow rule's reason may still apply, so the rule stays.

### How it is built

- **`Protection`** keeps two root lists:
  - `Roots`: full, folder-level (backups, opened copies, legacy).
  - `ExportRoots`: loose copies only.

  `UnderRoot(path)` is "under a full root, or a loose copy in an export folder". The latter needs a `.one` or `.onepkg` extension, the prefix test, and no `.onetoc2` in the file's folder **or any folder above it** (`NotebookFolders.InsideANotebookFolder`, one read per folder per call, cached). The walk up comes from the build's review pass: a notebook's section-group subfolders and `OneNote_RecycleBin` hold no `.onetoc2` of their own, so checking only the file's own folder would have protected those sections. That fails closed, but it breaks "a notebook is never affected". The "own folder" wording of decision 1 is read as "the folder is part of no notebook". For a web address, the local file it maps back to must exist. `Protection.RootsOf` and `ExportRootsOf` split the settings. The Xml layer's `underRoot` test is the same function, so a notebook's own path under an export folder never counts.
- **`ShallowExportRoots`** replaces `ExportRootGuard` (backlog 13's check only, no OneNote read). `WritePipeline` takes `oneDrive` instead of `guard`. `ReadAccess` loses its guard parameter.
- **`ExportTarget.RefuseANotebookFolder`**, in `publish` step 1 and again in `Validate`.
- **`FilePathText`** (Core/Writes): `UsesShellShorthand`, `Refuse` and `UserAction`, with a seam for the known folders. PowerShell's braced `${env:NAME}` is refused too (found in the review pass).
- **The read-side shallow check** uses this run's export folders exports may use (`ExportRoots.Paths`), not the retired ones, as the write side does (found in the review pass).
- **Journal entries protected only by an export root:**
  - They stay as written (encrypted) until retention removes them.
  - Restoring one is refused as "no longer protected" (`ObjectNotFound`, retryable once the section is password-protected at the same path).
  - `list_journal` follows the section's protection now.
  - It fails closed (spine AD-8).

### After the Fable and security reviews of 8be02c8 (2026-12-10)

Fixed as asked, except #1, which waited on a live measurement. That measurement (2026-12-10) showed #1 doesn't hold for a double-click open; it is recorded in "Strongest case against" below.

- **The protection walk is bounded.** It goes from the file's folder up to the export folder it matched (the deepest, when export folders nest), that folder included, and no further. A `.onetoc2` above the export folder no longer unprotects the copies below it. The `publish` and approval refusals keep the full upward walk.
- **A folder that can't be listed counts as no notebook.** `NotebookFolders.HoldsANotebookToc` answers false, so the copy stays protected.
- **More shell forms are refused:**
  - `---
title: 'Approve a new export folder from the chat'
type: 'feature'
ticket: '337'
created: '2026-12-10'
status: 'built'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

# Story #337: approve a new export folder from the chat

## Intent

**Problem.** `publish` writes only under `exportRoots`. A path anywhere else is `ExportPathNotAllowed`, not retryable, and its `userAction` says only the user can change `exportRoots` by editing `settings.json` (`src/OneNoteMcp.Core/Writes/ExportTarget.cs`, `NotAllowedUserAction`; spine AD-11 Exports, "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)"). A non-technical user who asks for "my Downloads folder" has no way forward in the chat (rc.5 run, Use it page example 14).

**Approach.** When a `publish` target is outside every export root, and every other step-1 check has passed, the server asks the user, through the same two routes as a write grant (the elicitation dialog, or the in-chat permission form), whether to allow exports to the target's folder. An Allow adds that folder to `exportRoots` in `settings.json`, so this export and later ones go there. Some folders are never offered (below). The removal goes through `request_permission` with `kind: revoke`, as for other grants.

This changes epic 3 decision Q8 (Phill, 2026-11-12, option a: "the user manages `exportRoots` by editing `settings.json` by hand… No new CLI"). Hand editing stays; the chat becomes a second way in.

## What exists today (read this session)

- **Export roots.** `settings.json` `exportRoots[]`, absolute paths. Absent means the default `Documents\OneNote Exports` (`SettingsSnapshot.cs`, `ExportRoots.Default`; `SettingsStore.ReadExportRoots`). Read at every call. No writer method exists for it (`SettingsWriter.cs` writes grants only).
- **The target check.** `ExportTarget.Resolve` → `UnderARoot`: extension, no `:` after the drive, `FilePathGate.Canonical` (GetFullPath, links and junctions followed one hop at a time, UNC, device and mapped network drives refused), inside a root (`PathUnder.IsUnder`, segment boundary, case-insensitive), nothing there yet. `PublishUseCase` runs it in step 1 (before `RefuseLocked` and `CheckReadGrant`) and again under the lock in `Validate`.
- **Export roots are also protected roots.** `Protection.RootsOf` = export roots + backups folder + opened-copies folder + legacy roots (AD-21 What's protected, entry 15, epic 3 Q11). A section whose path lies under an export root counts as password-protected, so a plaintext `.one` export stays guarded when reopened.
- **The export-root guard** (`ExportRootGuard`, AD-11 entry 15 Q1, backlog 13): while a root holds an open notebook of the user's (without the opened-copies marker) or lies inside one, or is a OneDrive folder or one folder below one, reads warn and **every write fails `SettingsInvalid`**.
- **The permission form** (AD-6 Form route, Approval lifecycle; `PermissionRequests.cs`, `ApprovalsStore.cs` `PermissionKinds`, `permission-form.html`, `PermissionTools.cs`). Kinds: `write`, `read` (lasting or `once`), `delete`, `files`, `folder` (one-call), `revoke`. Requests are bound to the asking process, live 10 min, are single-use, at most 20 pending; the answerer re-checks per kind before writing anything. Revokable grant kinds today: `writeNotebook`, `permanentDeleteNotebook`, `readSection` (`PermissionRequests.RevokableKinds`).
- **The closest precedent** is the `folder` kind (`create_notebook`'s location, AD-7 `Create`): a folder chosen by the user, re-checked at answer time by a `folderCheck` callback, with `NotebookFolders.OwnFolders` and `InsideANotebookFolder` as refusals.

## 1. Design

### 1.1 When a request is made

`publish` step 1 changes order. Today `ExportTarget.Resolve` runs before `RefuseLocked`/`CheckReadGrant`. New order:

1. Object checks as today (kind, format, notebook package checks, EMF).
2. `snapshot.EnsureWritable()`.
3. `ExportTarget.Resolve` split in two: `ExportTarget.Classify(raw, roots, format)` returns either `Allowed(target)` or `OutsideRoots(target, folder)` (the canonical target and its canonical parent folder), and throws every other refusal exactly as today (`InvalidArgument` for a malformed, network or device path, the extension, `FileExists`). Only "it isn't inside an export root" becomes `OutsideRoots`. A relative path always lands under the first root, so it is never `OutsideRoots`.
4. `RefuseLocked` and `CheckReadGrant`, as today. So the user is never asked about a folder for a call those checks refuse (the rule AD-7 step 1 already follows for the write-grant dialog, 3.14 Fable review).
5. If `OutsideRoots`: `ExportFolderCandidate.Check(folder, snapshot, oneDrive, openNotebooksXml)` (new, pure, in Core). A never-approvable folder (1.5) is `ExportPathNotAllowed`, not retryable, its message saying why, and **no request is made**. Otherwise the server asks (1.3), then re-resolves with the new roots.

Under the lock (`Validate`), `ExportTarget.Resolve` runs again against a fresh `settings()` read; with the folder approved it now passes as any root does. If the user approved but the folder changed underneath (a junction swapped in), the re-resolve's canonical target differs and the call fails `ExportPathNotAllowed` as today.

### 1.2 What is approved

- **The target's own folder**, canonical (links followed), which **must already exist**. "Save it in Downloads" approves `%USERPROFILE%\Downloads`; once approved, its subfolders are inside it too (`PathUnder`). A target in a folder that doesn't exist yet is `ExportPathNotAllowed` with a `userAction` to export into an existing folder (open decision D3).
- It is appended to the end of `exportRoots`, so the first root, where relative names land, never changes. When `exportRoots` is absent from the file, the writer writes only the new folder plus `exportRootsIncludeDefault: true`, and readers put the computed default first (as built, Fable F10 and the build review).
- A record of the approval goes in a new top-level member, `exportRootsAdded{<canonical folder>: {grantedAt, grantedVia: "elicitation", prompt?: "form"}}`. Older readers ignore unknown members (AD-10), and `exportRoots` stays an array of strings, so a released server reads the file unchanged and simply sees one more root. The record tells `list_grants` and the revoke which roots came from the chat.

### 1.3 What the user sees

The dialog and the form show the same words (`PermissionWords.ExportFolder`, new):

> **Allow exports to your Downloads folder?**
> Claude asked to save an export in this folder:
> `C:\Users\…\Downloads` (full canonical path, as shown to the user only)
> If you allow it, Claude can save exports here and in folders inside it until you remove it. The folder is added to your export folders in settings.json.
> [optional line] This folder is synced to OneDrive, so files saved here are uploaded.
> **Allow** · **Deny**

- The friendly name ("your Downloads folder", "your Desktop", "your Documents folder") is used **only when the canonical folder equals that known folder's canonical path exactly** (`SHGetKnownFolderPath`, `FOLDERID_Downloads`; .NET's `SpecialFolder` has no Downloads). Otherwise the title is "Allow exports to this folder?". The **full path is always shown**: a folder named "Downloads" elsewhere must not borrow the label.
- The path and names go to the user only (dialog or `get_permission_request`, app-only), never into a tool result or a log (AD-9, AD-13). `request_permission`'s result stays nameless, as today.
- The form's chat line after an answer: "Permission form: you allowed the export folder Claude asked for. Claude will retry." (no path, per AD-6 The form).

### 1.4 The three client routes

| Client | What happens |
|---|---|
| **Declares elicitation** | Step 1 raises the dialog (Allow/Deny), with the deadline paused as for the write-grant dialog. Allow: the writer appends the root under `Local\OneNoteMcp.Settings`, after re-running `ExportFolderCandidate.Check` on a fresh snapshot inside the lock; then the call goes on in the same call. Decline/cancel: `ExportPathNotAllowed`, **retryable**, `userAction` "the user declined; export into an export folder, or ask again". |
| **Form route only** (asker connection, AD-6) | `ExportPathNotAllowed`, retryable, with `permissionRequestId` and the standard `userAction` (call `request_permission`, wait, retry the same call once). Kind `exportFolder`, keyed by the canonical folder, lasting like `write`: the answerer re-checks and writes `exportRoots` + `exportRootsAdded` at answer time; the retry then resolves normally. Deny: the retry gets `ExportPathNotAllowed`, retryable, once; a later retry makes a new request. The 30 s "form never opened" rule and the CLI-free fallback text apply as for other kinds. |
| **Neither** | Today's `ExportPathNotAllowed`, not retryable, its `userAction` unchanged in substance: the user adds the folder to `exportRoots` in `settings.json` (D6: no new CLI). |

### 1.5 Never approvable from the chat

`ExportFolderCandidate.Check` refuses, at request time and again at answer time and inside the settings lock, when the canonical folder **or its plain form**:

1. is not a fully qualified local path, or is a UNC, device or mapped network path, or reaches one through a link (already `FilePathGate.Canonical`);
2. holds a control, format (bidi included), or line/paragraph separator character anywhere in its path (spoofing what the dialog shows);
3. is a drive root (`X:\`);
4. is, is inside, or is a parent of: the Windows folder, Program Files (both), ProgramData, the user profile folder itself (inside it is fine: Downloads, Desktop, Documents), AppData Roaming, Local and LocalLow (so Temp, OneNote's cache, Startup are covered);
5. is, is inside, or is a parent of one of OneNoteMcp's own folders (`NotebookFolders.OwnFolders`: settings folder, journal folder and its `backups`, `%USERPROFILE%\.onenote-mcp`, the old `%APPDATA%\OneNoteMcp` and `%LOCALAPPDATA%\OneNoteMcp`) or the opened-copies folder;
6. would make `ExportRootGuard.Problem(roots + candidate, openNotebooks)` non-null: it holds an open notebook of the user's, or lies inside one, or is a OneDrive folder or one folder below one. **This is not optional**: approving such a folder would make every write fail `SettingsInvalid` and turn the user's notebook into a protected one;
7. lies inside a closed notebook's folder (`NotebookFolders.InsideANotebookFolder`, a `*.onetoc2` at or above it);
8. is already an export root (then it isn't `OutsideRoots`; listed for completeness).

The refusal is `ExportPathNotAllowed`, not retryable; its message names the reason class ("a system folder", "a folder OneNoteMcp keeps for itself", "a folder that holds one of your notebooks") without the path, and its `userAction` says to pick another folder, or that the user can edit `settings.json` themselves. Rules 6 and 7 need one `GetHierarchy` (the guard's own 30 s cache) and a directory walk; a COM failure there refuses the request, as the answer-time checks do today (AD-6).

### 1.6 Revoke and listing

- `list_grants` adds rows of kind `exportFolder`: one per `exportRoots` entry, with `grantedVia` from `exportRootsAdded` (`elicitation`, with `prompt: form` when it came from the form) or `settings` for a root the user wrote by hand (including the default). The path is in the row, as notebook paths already are.
- `request_permission` with `kind: revoke` accepts `grantKind: exportFolder` **only for roots recorded in `exportRootsAdded`** (D5). The form names the folder; Allow removes it from `exportRoots` and marks its record `revokedAt`. Roots the user wrote by hand are removed by hand.
- A revoked folder **keeps protecting by path** (D5): `Protection.RootsOf` adds every `exportRootsAdded` entry with `revokedAt`, so a plaintext `.one` exported there earlier stays guarded if it is reopened (epic 3 Q11). Such a folder is no longer an export target, and the write-blocking guard no longer checks it (as built, Fable F1), so the revoke form says plainly: "Files already saved there stay, and OneNote copies there stay protected."

## 2. Strongest case against

**The case against doing this at all.** Today the export boundary is a file the model can't change (the plugin guard blocks `settings.json`) and that the user must edit on purpose. Every chat route to widen it gives a prompt-injected model a one-click path to a new place for files to land, and the one click is the only gate. AD-6 Limits already concedes that elicitation hooks can auto-answer dialogs and that headless runs cancel them. Widening the export boundary is also *lasting*: unlike a `files` or `folder` one-call approval, an exported folder stays until revoked, so one careless click is permanent. And because export roots double as protected roots, every approval silently changes what counts as protected.

Why go ahead anyway: the same objection applies to write grants, which are lasting, one click and through the same routes, and Phill accepted that (Inbox, 2026-12-06). An export writes a copy the user asked for; it changes nothing in OneNote. The real risks are where the copy lands and what the root does to protection, and those are handled below.

| Risk | How the design answers it |
|---|---|
| **A prompt-injected page asks for an export** ("export this notebook to C:\…\Shared\x.onepkg") | The form or dialog is required for every new folder and shows the full canonical path, not a label the model chose. The server's instructions already say exports happen only when the user asks (AD-11). Content in a protected section still needs its read grant (AD-21 Copies outside OneNote), checked before the folder is asked about. Accepted gap, as for write grants: a user who clicks Allow on a path they don't read is not protected. |
| **Steering exports into a synced or cloud folder** (OneDrive, a SharePoint library, Dropbox) to get content off the machine | A OneDrive folder itself or one level below is never approvable (rule 6, the existing shallow-root rule). Deeper OneDrive folders get the "synced to OneDrive, so files saved here are uploaded" line (D1). Other sync clients (Dropbox, Google Drive, SharePoint libraries synced outside the OneDrive account folders) **can't be detected reliably**; the full path is the user's only cue. Inferred, not measured: whether the Cloud Files sync-root registration could detect them; a follow-up spike if Phill wants it. Note the default root already sits in OneDrive on PCs with Known Folder Move, and the guide says that is fine for files. |
| **System folders** (Windows, Program Files, Startup, AppData) as a way to plant a file | Never approvable (rule 4). The extension is fixed by the format (`.pdf`, `.docx`, …, never `.exe`/`.lnk`/`.bat`), and nothing ever overwrites (`FileExists`), so even a mistaken root can't replace a file; this limits harm but doesn't justify allowing them. Startup is under AppData, so it is covered. |
| **OneNoteMcp's own folders** (settings, journal, backups, opened copies, the approvals store) | Never approvable (rule 5). An export there could plant a file the server later reads as a backup or an opened copy. |
| **UNC paths, mapped drives, device paths** | Refused before any request (`FilePathGate.Canonical`, rule 1), as today. A network share is never an export root from the chat. |
| **Path traversal** (`..`, mixed separators, 8.3 short names, trailing dots/spaces) | The request is keyed and shown by the canonical form (`GetFullPath` plus link resolution), and the same canonicaliser re-runs at answer time and under the lock; the export's own target is re-resolved under the lock and must equal step 1's. A short name is canonicalised by `GetFullPath` only as far as Windows expands it; the *display* is the canonical string that the root is stored as, so what the user approves is what is stored. |
| **Junctions and reparse points** (approve `Downloads\x`, which is a junction to `C:\Windows`; or swap a junction in after approval) | Links are followed hop by hop before anything is shown (`FilePathGate`), so the form shows and stores the **target** of the junction, and rule 4 refuses it. A junction swapped in *after* approval: every later export re-resolves the target canonically and must be inside a root, so a folder that now leads elsewhere is outside every root and asks again (or is refused). The stored root is canonical, so a junction under the root that leads out of it fails `PathUnder` (today's behaviour). |
| **A notebook under the folder** (Downloads holds an unpacked notebook the user opened) | Rules 6 and 7. Without them, approving Downloads would make that notebook "protected" and every write fail `SettingsInvalid`. |
| **A spoofed name** (a folder called "Downloads" in a share, or bidi characters reversing the shown path) | The friendly name only on an exact known-folder match; full path always shown; any control/format character in the path refuses the folder (rule 2). |
| **Self-approval through the form tools** | Unchanged AD-6 protections: `answer_permission` is app-only, listed only on the answerer, refused for its own process's request; the plugin guard refuses starting OneNoteMcp by hand. `exportRootsAdded` is in `settings.json`, already guarded in Claude Code; unguarded on the desktop (AD-6 Limits, README). |
| **Approval drift** (the folder is renamed, or a different folder appears at the same path later) | As AD-6 says for notebook grants: a root follows its path. Accepted and stated in the README. |
| **Root accumulation** | Each approval adds one root; `list_grants` shows them; revoke removes them. No cap (D-none); a cap would only block the user. |

## 3. Spine amendments (proposals, for Phill's approval)

- **AD-11 Exports:** replace "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)" with: the user manages `exportRoots` by editing `settings.json`, or approves a new folder from the chat (AD-6 kind `exportFolder`; #337, superseding Q8 for this route); add the never-approvable list (1.5) and the "target's own folder, existing, appended last" rule.
- **AD-6:** under How a grant is created, an export folder approval through the dialog or the form, lasting, stored in `exportRoots` plus `exportRootsAdded`. Approval lifecycle: a request of kind `exportFolder` records the canonical folder and the words shown; at answer time `ExportFolderCandidate.Check` runs again (COM failure or `SettingsInvalid` refuses the answer); Deny is `ExportPathNotAllowed`, retryable. Removing a permission: `grantKind: exportFolder`, chat-added roots only. `list_grants` gains the kind.
- **AD-7 `ExternalWrite`:** step 1 order for `publish` (target classified, then locked and read grant, then the folder prompt); the table row's "must be under `exportRoots`" gains "or approved in step 1".
- **AD-9:** `ExportPathNotAllowed` is retryable when it carries a `permissionRequestId` or follows a declined dialog; otherwise not, as today (table row at line 698).
- **AD-10:** settings shape gains `exportRootsAdded{<folder>: {grantedAt, grantedVia, prompt?, revokedAt?}}`; writing `exportRoots` materialises the default when absent.
- **AD-14:** tool contract change: `publish` description, `request_permission`'s `grantKind` enum, `list_grants` kind, `ExportPathNotAllowed`'s retryability. A minor version bump.
- **AD-21:** What's protected: roots in `exportRootsAdded` marked `revokedAt` stay protected roots (D5).

## 4. Tasks (TDD order)

Each task: write the failing test(s) first, then the code. Unit tests only; nothing here needs OneNote.

1. **Classify the target.** `ExportTarget.Classify` returning `Allowed`/`OutsideRoots`; `Resolve` keeps its contract by throwing on `OutsideRoots`.
   Tests (`PublishToolTests` or a new `ExportTargetTests`): a full path outside every root gives `OutsideRoots` with the canonical parent; a relative path is never `OutsideRoots`; malformed, UNC, device, mapped-drive, `:` stream, wrong extension and `FileExists` still throw their codes; a junction under a temp root leading out classifies by its target.
2. **The candidate check.** New `Core/Access/ExportFolderCandidate.cs` with a seam for known folders (`IKnownFolders`, tests pass made-up ones, as `GuardFolders` does) and the file system.
   Tests (`ExportFolderCandidateTests`, new): each rule in 1.5 refuses with its reason class: drive root; Windows, Program Files, ProgramData, profile itself, each AppData; a parent of the profile (`C:\Users`); every own folder and a parent of one; a folder with a `*.onetoc2` at or above it; an open notebook under it (fixture hierarchy XML); a OneDrive root and one level below; bidi and control characters. Allows: Downloads, Desktop, a subfolder of Documents, a deep OneDrive folder (flagged `synced: true`). Known-folder label only on an exact canonical match. A folder that doesn't exist is refused (D3).
3. **Settings read and write.** `SettingsStore` reads `exportRootsAdded` (unknown members ignored as today; a malformed one is `SettingsInvalid`, as for grants); `SettingsWriter.AddExportRoot(folder, via, prompt)` and `RevokeExportRoot(folder)`.
   Tests (`SettingsStoreTests`, `SettingsReplaceTests`): append keeps order and the first root; absent `exportRoots` is materialised as [default, new]; adding an existing root (any case) is a no-op; duplicate keys in `exportRootsAdded` make the file `SettingsInvalid`; revoke removes from `exportRoots`, keeps the record with `revokedAt`; a hand-written root can't be revoked through it; the writer re-runs the candidate check inside the lock and refuses if it now fails; a newer `schemaVersion` file is refused (AD-10).
4. **Protection of revoked roots.** `Protection.RootsOf` and `ExportRootGuard` include revoked chat roots (D5).
   Tests (`ProtectedByPathTests`, `ExportRootGuardTests`): a section under a revoked root is protected; under a live chat root too; a notebook under a revoked root warns `exportRootHoldsNotebooks`.
5. **Words.** `PermissionWords.ExportFolder` and its revoke words; the synced line; the chat line.
   Tests (`FormKindsTests`, `PermissionFormTests`): title with and without a known-folder match; full path always present; synced line only when flagged; the chat line names no path; a name with markup is set as text.
6. **The request kind.** `PermissionKinds.ExportFolder` (lasting); `PermissionRequests.AskExportFolder` and its answer branch (re-check via an injected `exportFolderCheck`, then `AddExportRoot` with `prompt: form`); `RevokableKinds` gains `exportFolder`.
   Tests (`PermissionRequestsTests`): one pending request per (process, canonical folder); retry before answer returns the same ID; Allow writes the root and a retry passes; Deny gives one declined result, then a new request; expiry after 10 min; answer refused on the asker's own process; answer refused when the check now fails (a notebook opened under it meanwhile) and the request stays pending; COM failure at answer refuses the answer; revoke of a chat root works, of a hand-written root is `InvalidArgument`.
7. **The elicitation dialog.** `IExportFolderPrompt` in Core; `ElicitationExportFolderPrompt` in `Server/Grants`; routing in `GrantPrompts` (elicitation, else form, else unsupported).
   Tests (`PublishToolTests` with the fake client): accept continues the same call and the file lands under the new root, `meta.outputPath` set; decline is `ExportPathNotAllowed` retryable; the deadline is paused during the dialog.
8. **Wire `publish`.** Step 1 order of 1.1; `Validate` re-resolves on a fresh snapshot.
   Tests (`PublishToolTests`): a locked section or a missing read grant is refused **before** any prompt (no dialog raised, no request made); a never-approvable folder makes no request; form route returns `permissionRequestId`; neither route returns today's error; a junction swapped between approval and `Validate` fails `ExportPathNotAllowed`.
9. **Listing and the form page.** `list_grants` rows of kind `exportFolder` with `grantedVia`; `permission-form.html` handles kind `exportFolder` (two buttons, no extra fields) and its revoke.
   Tests (`WriteGrantListingTests`, `PermissionFormTests`, the CSP hash test still green).
10. **Contract and docs.** `publish` and `request_permission` descriptions, `ToolContractTests`/`ContractSnapshot`, version bump in `Directory.Build.props`; README export section and Limits; the guide's `exports-and-packages.md`, `errors.md`, `tools.md` in both `plugin/skills/guide` and `guide-plugin` (`GuidePluginTests` keeps them in step); `ServerInstructions` if the permission paragraph needs the kind.
11. **Spine amendments** of section 3, after Phill approves them, with the dated decision references.

Build and tests: `dotnet build OneNoteMcp.slnx -warnaserror`, `dotnet test tests/OneNoteMcp.Tests`.

## Verify

- Unit: every test above green; `dotnet build OneNoteMcp.slnx -warnaserror` clean.
- **Live, desktop app (from the issue), with Phill:** with this build registered, ask "Save my Trip plans section as a PDF in my Downloads folder". Expect: the permission form appears titled "Allow exports to your Downloads folder?" with the full path; Allow; Claude retries once; the PDF is in Downloads; `settings.json` `exportRoots` ends with the Downloads folder and the default is still first.
- Live follow-ups, same sitting, one run each: a second export to Downloads asks nothing; "Remove Downloads from my export folders" shows the revoke form and Allow removes it; an export asked for in `C:\Windows` (or the drive root) is refused with no form; Claude Code (elicitation) shows the dialog for an export into an existing folder that is neither in OneDrive's top level nor holds a notebook (for example a new empty folder inside Downloads or on another drive), and the file lands. Desktop and Documents are not used here: with Known Folder Move they are `OneDrive\Desktop` and `OneDrive\Documents`, top-level OneDrive folders, which are refused (Fable F4), and Documents usually holds the `OneNote Notebooks` folder, which the notebook scan refuses.
- Record each result, dated, in the spine's Deferred/verification rows.

## 5. Decisions (Phill, 2026-12-10)

Phill approved the plan on 2026-12-10 with:

- **D1 to D7 accepted as recommended**: D1 (b) deeper OneDrive folders approvable with the synced line; D2 (a) lasting only; D3 (a) the target's existing folder; D4 (a) `ExportPathNotAllowed`, retryable with a request ID or after a decline; D5 (a) chat-added roots only, a revoked one keeps protecting; D6 (a) no CLI; D7 (a) for now, `knownFolder` only if the live check shows the model can't find Downloads.
- **Removable drives are allowed**, with a line in the dialog and form saying the folder is on a removable drive (like the synced line).
- **All ten Fable review findings fixed**, as built:
  1. A revoked root stays a protected root but is not checked by the write-blocking guard; a live chat root's guard `userAction` names the revoke. Tested: revoke, open a notebook there, writes still work.
  2. 8.3 short names: each form's long name (`GetLongPathName`) must be the same folder, else refused; the rules run on that one name. One test per alias.
  3. A bounded downward scan for `*.onetoc2` (4 levels, 2,000 folders); a limit or an unreadable folder fails closed; reason "holds one of the user's notebooks".
  4. Known Folder Move: `OneDrive\Desktop` and `OneDrive\Documents` are top-level OneDrive folders and refused, reason "a top-level OneDrive folder; pick a folder inside it"; tested; the Verify step changed.
  5. The open notebooks are read with a direct `GetHierarchy` before the settings lock (a failure refuses); a pure check runs on that XML inside the lock; the guard's cache is never used for approval.
  6. A target outside the roots is classified before any existence probe; `FileExists` comes only after approval's re-resolve. Tested both.
  7. `ExportFolderUnapproved`, a `WritePipeline` catch branch with `PausedAsync` and an asked-once flag; step 1 runs again on a fresh `settings()`; a decline is a retryable `ExportPathNotAllowed`; class comments updated.
  8. A record counts only while its folder is in `exportRoots`; one missing there reads as revoked; re-approval replaces the record and clears `revokedAt`. Each state tested.
  9. Anything under the profiles folder outside the current user's profile (Public, Default, other users) is refused.
  10. The default root stays implicit: readers put the computed default first when every root the file names is a live chat approval; it is never written.
- **Built differently from section 1.6**: `list_grants` lists only the export folders approved from the chat (the revocable ones), not every root. Listing the hand-written roots and the default added a row to every listing, named the user's profile path to the model, and gave no action the model could take.

## 5a. Open decisions as planned (now decided)

**D1. Folders that sync to OneDrive (deeper than one level).**
(a) never approvable from the chat; (b) approvable, the form adds "This folder is synced to OneDrive, so files saved here are uploaded"; (c) no special treatment.
Recommended: (b). The default root is already in OneDrive on Known Folder Move PCs and the guide calls that fine; (a) would refuse Documents subfolders for those users. The shallow rule (OneDrive root or one level below) stays refused either way.

**D2. Lasting only, or also "just this export".**
(a) lasting only; (b) the form offers "This export only" and "Always".
Recommended: (a). A one-time export outside every root would put a plaintext `.one` of a protected section where AD-21's path rule doesn't cover it; (b) would need that format refused or a temporary root. The issue asks for the folder to be added.

**D3. Which folder is approved.**
(a) the target's own folder, which must exist; (b) the nearest existing folder above the target, with the missing ones created on export; (c) the target's folder, created after approval.
Recommended: (a). The checks in 1.5 can inspect a real folder (notebooks under it, junctions), and nothing new is created on the user's disk by the model's choice of name. The user can still name a subfolder after approval: subfolders of a root are already created by the export.

**D4. The error in the form route.**
(a) `ExportPathNotAllowed`, retryable when it carries a `permissionRequestId` or follows a declined dialog; (b) `WriteNotGranted` as writes use.
Recommended: (a). The guide and skill already branch on `ExportPathNotAllowed`; an export takes no write grant, and (b) would send the model to look for one.

**D5. Revoke scope, and whether a revoked folder keeps protecting.**
(a) chat-added roots only, and a revoked one keeps protecting by path; (b) chat-added only, revoked ones stop protecting; (c) any root, including hand-written and the default.
Recommended: (a). Epic 3 Q11 made export roots protected so plaintext `.one` copies stay guarded; (b) would quietly lift that for copies already there. (c) would let a chat click remove the default root, changing where relative names land.

**D6. A CLI for clients with neither dialog nor form.**
(a) none: those users edit `settings.json`, as Q8 decided; (b) `OneNoteMcp grant --export-folder "<path>"` and its `--revoke`.
Recommended: (a). Every supported client has one of the two routes, and Q8 chose no new CLI.

**D7. Letting the model name a known folder.**
The model in a desktop chat may not know the profile path (inferred, not checked). (a) nothing new: the model passes a full path; (b) `publish` takes an optional `knownFolder` (`downloads`, `desktop`, `documents`), resolved by the server, with `path` then a file name inside it.
Recommended: (b), only if the live Verify shows the model can't find Downloads on its own; otherwise (a). Run the Verify's first step on a build without (b) first, since (b) is a second contract change.


## Live-check amendment, 2026-12-10

**Status: decided (Phill, 2026-12-10) and built.** This section supersedes the parts of sections 1 to 5 it names. The record-file approach first proposed here (`exports.json`, E1 to E7) was **not** adopted: Phill chose "by file type" instead.

### What the live check found (PR #350, 2026-12-10)

- **Claude Code** (dialog, export to an existing folder on another drive): passed.
- **(a)** In the desktop app, `~\Downloads\Seed.pdf` was taken as a relative name, so a folder `~\Downloads` was made inside the first export root.
- **(b)** Downloads couldn't be approved: a closed notebook's folder one level down, holding only its `.onetoc2`, tripped the downward notebook scan (Fable F3).

### The decision (Phill, 2026-12-10)

1. **Protection by type, not by folder.**
   - An export folder (every `exportRoots` entry, the default, a folder approved from the chat, and one approved then revoked or removed) protects by path only **loose** `.one` and `.onepkg` files under it: a copy whose own folder holds no `.onetoc2`.
   - A section whose notebook folder holds a `.onetoc2` (a real notebook) is never protected by an export folder, and neither is a notebook's own path.
   - The opened-copies folder, the backups folder and the legacy locations keep full folder-level protection, as today.
2. **Entry 15's guard goes.** Notebooks are no longer affected, so the write-disabling guard (`exportRootHoldsNotebooks`, `ExportRootGuard`) and the approval's downward notebook scan are removed. `ExportRootGuard.MarkerFileName` moves to `OpenedCopies.MarkerFileName`.
3. **No copy into a notebook's folder.** `publish` refuses, at export time, a `.one` or `.onepkg` target whose folder holds a `.onetoc2` or lies inside a notebook's folder (`ExportPathNotAllowed`, not retryable). The approval keeps refusing folders inside a notebook's folder.
4. **`~` and environment variables are refused** (E6, E7).
   - What counts: a leading `~`; `%NAME%`, where NAME is a variable-name shape and never a hex pair, so `%C3%A9` and `%20` pass; `$env:`; a leading `$HOME`.
   - The refusal is `InvalidArgument`, not retryable. Its `userAction` tells Claude to ask the user which folder they meant, suggesting their Downloads, Desktop and Documents full paths.
   - It is wired at each tool's own path argument:
     - `publish`: `path`;
     - `open_package`: `package` and `destination`;
     - `open_notebook`: `path`;
     - `create_notebook`: `folder`;
     - page writes: only for file paths new against the step-3 read.
   - It is never inside `FilePathGate.Canonical`, which serves `pathCache`, temporary folders and hook paths. URL-form link targets are excluded.
5. **Kept from the Fable review of the record approach:**
   - The loose-file rule matches with the existing `Protection` prefix logic (`PathUnder`: canonical and plain forms, segment boundary, ignoring case).
   - Every spine line that still stated the old folder rule is updated: AD-10's invalid-file and `SettingsInvalid` line, AD-21's shallow rule, `open_notebook`, AD-8's journal restore, the `ExternalWrite` row, and entry 15 in AD-11.
   - So are `ReadAccess`'s remembered export roots and shallow check, `Protection.ByPathReason` and `Phrase`, and `PublishUseCase`'s notebook-package advice.
6. **E5 is not adopted.** Top-level OneDrive folders stay unapprovable and the shallow-root rule stays, for this reason:
   - Under the loose-file rule, a web address counts when it maps back to an existing local file with no `.onetoc2` beside it.
   - Whether a cloud notebook's sections exist as such local files in the OneDrive folder is unmeasured.
   - So a root that is the OneDrive folder may still protect the user's own cloud notebooks. The shallow rule's reason may still apply, so the rule stays.

### How it is built

- **`Protection`** keeps two root lists:
  - `Roots`: full, folder-level (backups, opened copies, legacy).
  - `ExportRoots`: loose copies only.

  `UnderRoot(path)` is "under a full root, or a loose copy in an export folder". The latter needs a `.one` or `.onepkg` extension, the prefix test, and no `.onetoc2` in the file's folder **or any folder above it** (`NotebookFolders.InsideANotebookFolder`, one read per folder per call, cached). The walk up comes from the build's review pass: a notebook's section-group subfolders and `OneNote_RecycleBin` hold no `.onetoc2` of their own, so checking only the file's own folder would have protected those sections. That fails closed, but it breaks "a notebook is never affected". The "own folder" wording of decision 1 is read as "the folder is part of no notebook". For a web address, the local file it maps back to must exist. `Protection.RootsOf` and `ExportRootsOf` split the settings. The Xml layer's `underRoot` test is the same function, so a notebook's own path under an export folder never counts.
- **`ShallowExportRoots`** replaces `ExportRootGuard` (backlog 13's check only, no OneNote read). `WritePipeline` takes `oneDrive` instead of `guard`. `ReadAccess` loses its guard parameter.
- **`ExportTarget.RefuseANotebookFolder`**, in `publish` step 1 and again in `Validate`.
- **`FilePathText`** (Core/Writes): `UsesShellShorthand`, `Refuse` and `UserAction`, with a seam for the known folders. PowerShell's braced `${env:NAME}` is refused too (found in the review pass).
- **The read-side shallow check** uses this run's export folders exports may use (`ExportRoots.Paths`), not the retired ones, as the write side does (found in the review pass).
- **Journal entries protected only by an export root:**
  - They stay as written (encrypted) until retention removes them.
  - Restoring one is refused as "no longer protected" (`ObjectNotFound`, retryable once the section is password-protected at the same path).
  - `list_journal` follows the section's protection now.
  - It fails closed (spine AD-8).

 followed by a letter, `{` or `(` at the start of the path or of any segment;
  - `~` as the whole first segment after `.\`, `./`, `\` or `/`.

  `$Recycle.Bin` is not exempt: no tool needs a path inside it. A `---
title: 'Approve a new export folder from the chat'
type: 'feature'
ticket: '337'
created: '2026-12-10'
status: 'built'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

# Story #337: approve a new export folder from the chat

## Intent

**Problem.** `publish` writes only under `exportRoots`. A path anywhere else is `ExportPathNotAllowed`, not retryable, and its `userAction` says only the user can change `exportRoots` by editing `settings.json` (`src/OneNoteMcp.Core/Writes/ExportTarget.cs`, `NotAllowedUserAction`; spine AD-11 Exports, "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)"). A non-technical user who asks for "my Downloads folder" has no way forward in the chat (rc.5 run, Use it page example 14).

**Approach.** When a `publish` target is outside every export root, and every other step-1 check has passed, the server asks the user, through the same two routes as a write grant (the elicitation dialog, or the in-chat permission form), whether to allow exports to the target's folder. An Allow adds that folder to `exportRoots` in `settings.json`, so this export and later ones go there. Some folders are never offered (below). The removal goes through `request_permission` with `kind: revoke`, as for other grants.

This changes epic 3 decision Q8 (Phill, 2026-11-12, option a: "the user manages `exportRoots` by editing `settings.json` by hand… No new CLI"). Hand editing stays; the chat becomes a second way in.

## What exists today (read this session)

- **Export roots.** `settings.json` `exportRoots[]`, absolute paths. Absent means the default `Documents\OneNote Exports` (`SettingsSnapshot.cs`, `ExportRoots.Default`; `SettingsStore.ReadExportRoots`). Read at every call. No writer method exists for it (`SettingsWriter.cs` writes grants only).
- **The target check.** `ExportTarget.Resolve` → `UnderARoot`: extension, no `:` after the drive, `FilePathGate.Canonical` (GetFullPath, links and junctions followed one hop at a time, UNC, device and mapped network drives refused), inside a root (`PathUnder.IsUnder`, segment boundary, case-insensitive), nothing there yet. `PublishUseCase` runs it in step 1 (before `RefuseLocked` and `CheckReadGrant`) and again under the lock in `Validate`.
- **Export roots are also protected roots.** `Protection.RootsOf` = export roots + backups folder + opened-copies folder + legacy roots (AD-21 What's protected, entry 15, epic 3 Q11). A section whose path lies under an export root counts as password-protected, so a plaintext `.one` export stays guarded when reopened.
- **The export-root guard** (`ExportRootGuard`, AD-11 entry 15 Q1, backlog 13): while a root holds an open notebook of the user's (without the opened-copies marker) or lies inside one, or is a OneDrive folder or one folder below one, reads warn and **every write fails `SettingsInvalid`**.
- **The permission form** (AD-6 Form route, Approval lifecycle; `PermissionRequests.cs`, `ApprovalsStore.cs` `PermissionKinds`, `permission-form.html`, `PermissionTools.cs`). Kinds: `write`, `read` (lasting or `once`), `delete`, `files`, `folder` (one-call), `revoke`. Requests are bound to the asking process, live 10 min, are single-use, at most 20 pending; the answerer re-checks per kind before writing anything. Revokable grant kinds today: `writeNotebook`, `permanentDeleteNotebook`, `readSection` (`PermissionRequests.RevokableKinds`).
- **The closest precedent** is the `folder` kind (`create_notebook`'s location, AD-7 `Create`): a folder chosen by the user, re-checked at answer time by a `folderCheck` callback, with `NotebookFolders.OwnFolders` and `InsideANotebookFolder` as refusals.

## 1. Design

### 1.1 When a request is made

`publish` step 1 changes order. Today `ExportTarget.Resolve` runs before `RefuseLocked`/`CheckReadGrant`. New order:

1. Object checks as today (kind, format, notebook package checks, EMF).
2. `snapshot.EnsureWritable()`.
3. `ExportTarget.Resolve` split in two: `ExportTarget.Classify(raw, roots, format)` returns either `Allowed(target)` or `OutsideRoots(target, folder)` (the canonical target and its canonical parent folder), and throws every other refusal exactly as today (`InvalidArgument` for a malformed, network or device path, the extension, `FileExists`). Only "it isn't inside an export root" becomes `OutsideRoots`. A relative path always lands under the first root, so it is never `OutsideRoots`.
4. `RefuseLocked` and `CheckReadGrant`, as today. So the user is never asked about a folder for a call those checks refuse (the rule AD-7 step 1 already follows for the write-grant dialog, 3.14 Fable review).
5. If `OutsideRoots`: `ExportFolderCandidate.Check(folder, snapshot, oneDrive, openNotebooksXml)` (new, pure, in Core). A never-approvable folder (1.5) is `ExportPathNotAllowed`, not retryable, its message saying why, and **no request is made**. Otherwise the server asks (1.3), then re-resolves with the new roots.

Under the lock (`Validate`), `ExportTarget.Resolve` runs again against a fresh `settings()` read; with the folder approved it now passes as any root does. If the user approved but the folder changed underneath (a junction swapped in), the re-resolve's canonical target differs and the call fails `ExportPathNotAllowed` as today.

### 1.2 What is approved

- **The target's own folder**, canonical (links followed), which **must already exist**. "Save it in Downloads" approves `%USERPROFILE%\Downloads`; once approved, its subfolders are inside it too (`PathUnder`). A target in a folder that doesn't exist yet is `ExportPathNotAllowed` with a `userAction` to export into an existing folder (open decision D3).
- It is appended to the end of `exportRoots`, so the first root, where relative names land, never changes. When `exportRoots` is absent from the file, the writer writes only the new folder plus `exportRootsIncludeDefault: true`, and readers put the computed default first (as built, Fable F10 and the build review).
- A record of the approval goes in a new top-level member, `exportRootsAdded{<canonical folder>: {grantedAt, grantedVia: "elicitation", prompt?: "form"}}`. Older readers ignore unknown members (AD-10), and `exportRoots` stays an array of strings, so a released server reads the file unchanged and simply sees one more root. The record tells `list_grants` and the revoke which roots came from the chat.

### 1.3 What the user sees

The dialog and the form show the same words (`PermissionWords.ExportFolder`, new):

> **Allow exports to your Downloads folder?**
> Claude asked to save an export in this folder:
> `C:\Users\…\Downloads` (full canonical path, as shown to the user only)
> If you allow it, Claude can save exports here and in folders inside it until you remove it. The folder is added to your export folders in settings.json.
> [optional line] This folder is synced to OneDrive, so files saved here are uploaded.
> **Allow** · **Deny**

- The friendly name ("your Downloads folder", "your Desktop", "your Documents folder") is used **only when the canonical folder equals that known folder's canonical path exactly** (`SHGetKnownFolderPath`, `FOLDERID_Downloads`; .NET's `SpecialFolder` has no Downloads). Otherwise the title is "Allow exports to this folder?". The **full path is always shown**: a folder named "Downloads" elsewhere must not borrow the label.
- The path and names go to the user only (dialog or `get_permission_request`, app-only), never into a tool result or a log (AD-9, AD-13). `request_permission`'s result stays nameless, as today.
- The form's chat line after an answer: "Permission form: you allowed the export folder Claude asked for. Claude will retry." (no path, per AD-6 The form).

### 1.4 The three client routes

| Client | What happens |
|---|---|
| **Declares elicitation** | Step 1 raises the dialog (Allow/Deny), with the deadline paused as for the write-grant dialog. Allow: the writer appends the root under `Local\OneNoteMcp.Settings`, after re-running `ExportFolderCandidate.Check` on a fresh snapshot inside the lock; then the call goes on in the same call. Decline/cancel: `ExportPathNotAllowed`, **retryable**, `userAction` "the user declined; export into an export folder, or ask again". |
| **Form route only** (asker connection, AD-6) | `ExportPathNotAllowed`, retryable, with `permissionRequestId` and the standard `userAction` (call `request_permission`, wait, retry the same call once). Kind `exportFolder`, keyed by the canonical folder, lasting like `write`: the answerer re-checks and writes `exportRoots` + `exportRootsAdded` at answer time; the retry then resolves normally. Deny: the retry gets `ExportPathNotAllowed`, retryable, once; a later retry makes a new request. The 30 s "form never opened" rule and the CLI-free fallback text apply as for other kinds. |
| **Neither** | Today's `ExportPathNotAllowed`, not retryable, its `userAction` unchanged in substance: the user adds the folder to `exportRoots` in `settings.json` (D6: no new CLI). |

### 1.5 Never approvable from the chat

`ExportFolderCandidate.Check` refuses, at request time and again at answer time and inside the settings lock, when the canonical folder **or its plain form**:

1. is not a fully qualified local path, or is a UNC, device or mapped network path, or reaches one through a link (already `FilePathGate.Canonical`);
2. holds a control, format (bidi included), or line/paragraph separator character anywhere in its path (spoofing what the dialog shows);
3. is a drive root (`X:\`);
4. is, is inside, or is a parent of: the Windows folder, Program Files (both), ProgramData, the user profile folder itself (inside it is fine: Downloads, Desktop, Documents), AppData Roaming, Local and LocalLow (so Temp, OneNote's cache, Startup are covered);
5. is, is inside, or is a parent of one of OneNoteMcp's own folders (`NotebookFolders.OwnFolders`: settings folder, journal folder and its `backups`, `%USERPROFILE%\.onenote-mcp`, the old `%APPDATA%\OneNoteMcp` and `%LOCALAPPDATA%\OneNoteMcp`) or the opened-copies folder;
6. would make `ExportRootGuard.Problem(roots + candidate, openNotebooks)` non-null: it holds an open notebook of the user's, or lies inside one, or is a OneDrive folder or one folder below one. **This is not optional**: approving such a folder would make every write fail `SettingsInvalid` and turn the user's notebook into a protected one;
7. lies inside a closed notebook's folder (`NotebookFolders.InsideANotebookFolder`, a `*.onetoc2` at or above it);
8. is already an export root (then it isn't `OutsideRoots`; listed for completeness).

The refusal is `ExportPathNotAllowed`, not retryable; its message names the reason class ("a system folder", "a folder OneNoteMcp keeps for itself", "a folder that holds one of your notebooks") without the path, and its `userAction` says to pick another folder, or that the user can edit `settings.json` themselves. Rules 6 and 7 need one `GetHierarchy` (the guard's own 30 s cache) and a directory walk; a COM failure there refuses the request, as the answer-time checks do today (AD-6).

### 1.6 Revoke and listing

- `list_grants` adds rows of kind `exportFolder`: one per `exportRoots` entry, with `grantedVia` from `exportRootsAdded` (`elicitation`, with `prompt: form` when it came from the form) or `settings` for a root the user wrote by hand (including the default). The path is in the row, as notebook paths already are.
- `request_permission` with `kind: revoke` accepts `grantKind: exportFolder` **only for roots recorded in `exportRootsAdded`** (D5). The form names the folder; Allow removes it from `exportRoots` and marks its record `revokedAt`. Roots the user wrote by hand are removed by hand.
- A revoked folder **keeps protecting by path** (D5): `Protection.RootsOf` adds every `exportRootsAdded` entry with `revokedAt`, so a plaintext `.one` exported there earlier stays guarded if it is reopened (epic 3 Q11). Such a folder is no longer an export target, and the write-blocking guard no longer checks it (as built, Fable F1), so the revoke form says plainly: "Files already saved there stay, and OneNote copies there stay protected."

## 2. Strongest case against

**The case against doing this at all.** Today the export boundary is a file the model can't change (the plugin guard blocks `settings.json`) and that the user must edit on purpose. Every chat route to widen it gives a prompt-injected model a one-click path to a new place for files to land, and the one click is the only gate. AD-6 Limits already concedes that elicitation hooks can auto-answer dialogs and that headless runs cancel them. Widening the export boundary is also *lasting*: unlike a `files` or `folder` one-call approval, an exported folder stays until revoked, so one careless click is permanent. And because export roots double as protected roots, every approval silently changes what counts as protected.

Why go ahead anyway: the same objection applies to write grants, which are lasting, one click and through the same routes, and Phill accepted that (Inbox, 2026-12-06). An export writes a copy the user asked for; it changes nothing in OneNote. The real risks are where the copy lands and what the root does to protection, and those are handled below.

| Risk | How the design answers it |
|---|---|
| **A prompt-injected page asks for an export** ("export this notebook to C:\…\Shared\x.onepkg") | The form or dialog is required for every new folder and shows the full canonical path, not a label the model chose. The server's instructions already say exports happen only when the user asks (AD-11). Content in a protected section still needs its read grant (AD-21 Copies outside OneNote), checked before the folder is asked about. Accepted gap, as for write grants: a user who clicks Allow on a path they don't read is not protected. |
| **Steering exports into a synced or cloud folder** (OneDrive, a SharePoint library, Dropbox) to get content off the machine | A OneDrive folder itself or one level below is never approvable (rule 6, the existing shallow-root rule). Deeper OneDrive folders get the "synced to OneDrive, so files saved here are uploaded" line (D1). Other sync clients (Dropbox, Google Drive, SharePoint libraries synced outside the OneDrive account folders) **can't be detected reliably**; the full path is the user's only cue. Inferred, not measured: whether the Cloud Files sync-root registration could detect them; a follow-up spike if Phill wants it. Note the default root already sits in OneDrive on PCs with Known Folder Move, and the guide says that is fine for files. |
| **System folders** (Windows, Program Files, Startup, AppData) as a way to plant a file | Never approvable (rule 4). The extension is fixed by the format (`.pdf`, `.docx`, …, never `.exe`/`.lnk`/`.bat`), and nothing ever overwrites (`FileExists`), so even a mistaken root can't replace a file; this limits harm but doesn't justify allowing them. Startup is under AppData, so it is covered. |
| **OneNoteMcp's own folders** (settings, journal, backups, opened copies, the approvals store) | Never approvable (rule 5). An export there could plant a file the server later reads as a backup or an opened copy. |
| **UNC paths, mapped drives, device paths** | Refused before any request (`FilePathGate.Canonical`, rule 1), as today. A network share is never an export root from the chat. |
| **Path traversal** (`..`, mixed separators, 8.3 short names, trailing dots/spaces) | The request is keyed and shown by the canonical form (`GetFullPath` plus link resolution), and the same canonicaliser re-runs at answer time and under the lock; the export's own target is re-resolved under the lock and must equal step 1's. A short name is canonicalised by `GetFullPath` only as far as Windows expands it; the *display* is the canonical string that the root is stored as, so what the user approves is what is stored. |
| **Junctions and reparse points** (approve `Downloads\x`, which is a junction to `C:\Windows`; or swap a junction in after approval) | Links are followed hop by hop before anything is shown (`FilePathGate`), so the form shows and stores the **target** of the junction, and rule 4 refuses it. A junction swapped in *after* approval: every later export re-resolves the target canonically and must be inside a root, so a folder that now leads elsewhere is outside every root and asks again (or is refused). The stored root is canonical, so a junction under the root that leads out of it fails `PathUnder` (today's behaviour). |
| **A notebook under the folder** (Downloads holds an unpacked notebook the user opened) | Rules 6 and 7. Without them, approving Downloads would make that notebook "protected" and every write fail `SettingsInvalid`. |
| **A spoofed name** (a folder called "Downloads" in a share, or bidi characters reversing the shown path) | The friendly name only on an exact known-folder match; full path always shown; any control/format character in the path refuses the folder (rule 2). |
| **Self-approval through the form tools** | Unchanged AD-6 protections: `answer_permission` is app-only, listed only on the answerer, refused for its own process's request; the plugin guard refuses starting OneNoteMcp by hand. `exportRootsAdded` is in `settings.json`, already guarded in Claude Code; unguarded on the desktop (AD-6 Limits, README). |
| **Approval drift** (the folder is renamed, or a different folder appears at the same path later) | As AD-6 says for notebook grants: a root follows its path. Accepted and stated in the README. |
| **Root accumulation** | Each approval adds one root; `list_grants` shows them; revoke removes them. No cap (D-none); a cap would only block the user. |

## 3. Spine amendments (proposals, for Phill's approval)

- **AD-11 Exports:** replace "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)" with: the user manages `exportRoots` by editing `settings.json`, or approves a new folder from the chat (AD-6 kind `exportFolder`; #337, superseding Q8 for this route); add the never-approvable list (1.5) and the "target's own folder, existing, appended last" rule.
- **AD-6:** under How a grant is created, an export folder approval through the dialog or the form, lasting, stored in `exportRoots` plus `exportRootsAdded`. Approval lifecycle: a request of kind `exportFolder` records the canonical folder and the words shown; at answer time `ExportFolderCandidate.Check` runs again (COM failure or `SettingsInvalid` refuses the answer); Deny is `ExportPathNotAllowed`, retryable. Removing a permission: `grantKind: exportFolder`, chat-added roots only. `list_grants` gains the kind.
- **AD-7 `ExternalWrite`:** step 1 order for `publish` (target classified, then locked and read grant, then the folder prompt); the table row's "must be under `exportRoots`" gains "or approved in step 1".
- **AD-9:** `ExportPathNotAllowed` is retryable when it carries a `permissionRequestId` or follows a declined dialog; otherwise not, as today (table row at line 698).
- **AD-10:** settings shape gains `exportRootsAdded{<folder>: {grantedAt, grantedVia, prompt?, revokedAt?}}`; writing `exportRoots` materialises the default when absent.
- **AD-14:** tool contract change: `publish` description, `request_permission`'s `grantKind` enum, `list_grants` kind, `ExportPathNotAllowed`'s retryability. A minor version bump.
- **AD-21:** What's protected: roots in `exportRootsAdded` marked `revokedAt` stay protected roots (D5).

## 4. Tasks (TDD order)

Each task: write the failing test(s) first, then the code. Unit tests only; nothing here needs OneNote.

1. **Classify the target.** `ExportTarget.Classify` returning `Allowed`/`OutsideRoots`; `Resolve` keeps its contract by throwing on `OutsideRoots`.
   Tests (`PublishToolTests` or a new `ExportTargetTests`): a full path outside every root gives `OutsideRoots` with the canonical parent; a relative path is never `OutsideRoots`; malformed, UNC, device, mapped-drive, `:` stream, wrong extension and `FileExists` still throw their codes; a junction under a temp root leading out classifies by its target.
2. **The candidate check.** New `Core/Access/ExportFolderCandidate.cs` with a seam for known folders (`IKnownFolders`, tests pass made-up ones, as `GuardFolders` does) and the file system.
   Tests (`ExportFolderCandidateTests`, new): each rule in 1.5 refuses with its reason class: drive root; Windows, Program Files, ProgramData, profile itself, each AppData; a parent of the profile (`C:\Users`); every own folder and a parent of one; a folder with a `*.onetoc2` at or above it; an open notebook under it (fixture hierarchy XML); a OneDrive root and one level below; bidi and control characters. Allows: Downloads, Desktop, a subfolder of Documents, a deep OneDrive folder (flagged `synced: true`). Known-folder label only on an exact canonical match. A folder that doesn't exist is refused (D3).
3. **Settings read and write.** `SettingsStore` reads `exportRootsAdded` (unknown members ignored as today; a malformed one is `SettingsInvalid`, as for grants); `SettingsWriter.AddExportRoot(folder, via, prompt)` and `RevokeExportRoot(folder)`.
   Tests (`SettingsStoreTests`, `SettingsReplaceTests`): append keeps order and the first root; absent `exportRoots` is materialised as [default, new]; adding an existing root (any case) is a no-op; duplicate keys in `exportRootsAdded` make the file `SettingsInvalid`; revoke removes from `exportRoots`, keeps the record with `revokedAt`; a hand-written root can't be revoked through it; the writer re-runs the candidate check inside the lock and refuses if it now fails; a newer `schemaVersion` file is refused (AD-10).
4. **Protection of revoked roots.** `Protection.RootsOf` and `ExportRootGuard` include revoked chat roots (D5).
   Tests (`ProtectedByPathTests`, `ExportRootGuardTests`): a section under a revoked root is protected; under a live chat root too; a notebook under a revoked root warns `exportRootHoldsNotebooks`.
5. **Words.** `PermissionWords.ExportFolder` and its revoke words; the synced line; the chat line.
   Tests (`FormKindsTests`, `PermissionFormTests`): title with and without a known-folder match; full path always present; synced line only when flagged; the chat line names no path; a name with markup is set as text.
6. **The request kind.** `PermissionKinds.ExportFolder` (lasting); `PermissionRequests.AskExportFolder` and its answer branch (re-check via an injected `exportFolderCheck`, then `AddExportRoot` with `prompt: form`); `RevokableKinds` gains `exportFolder`.
   Tests (`PermissionRequestsTests`): one pending request per (process, canonical folder); retry before answer returns the same ID; Allow writes the root and a retry passes; Deny gives one declined result, then a new request; expiry after 10 min; answer refused on the asker's own process; answer refused when the check now fails (a notebook opened under it meanwhile) and the request stays pending; COM failure at answer refuses the answer; revoke of a chat root works, of a hand-written root is `InvalidArgument`.
7. **The elicitation dialog.** `IExportFolderPrompt` in Core; `ElicitationExportFolderPrompt` in `Server/Grants`; routing in `GrantPrompts` (elicitation, else form, else unsupported).
   Tests (`PublishToolTests` with the fake client): accept continues the same call and the file lands under the new root, `meta.outputPath` set; decline is `ExportPathNotAllowed` retryable; the deadline is paused during the dialog.
8. **Wire `publish`.** Step 1 order of 1.1; `Validate` re-resolves on a fresh snapshot.
   Tests (`PublishToolTests`): a locked section or a missing read grant is refused **before** any prompt (no dialog raised, no request made); a never-approvable folder makes no request; form route returns `permissionRequestId`; neither route returns today's error; a junction swapped between approval and `Validate` fails `ExportPathNotAllowed`.
9. **Listing and the form page.** `list_grants` rows of kind `exportFolder` with `grantedVia`; `permission-form.html` handles kind `exportFolder` (two buttons, no extra fields) and its revoke.
   Tests (`WriteGrantListingTests`, `PermissionFormTests`, the CSP hash test still green).
10. **Contract and docs.** `publish` and `request_permission` descriptions, `ToolContractTests`/`ContractSnapshot`, version bump in `Directory.Build.props`; README export section and Limits; the guide's `exports-and-packages.md`, `errors.md`, `tools.md` in both `plugin/skills/guide` and `guide-plugin` (`GuidePluginTests` keeps them in step); `ServerInstructions` if the permission paragraph needs the kind.
11. **Spine amendments** of section 3, after Phill approves them, with the dated decision references.

Build and tests: `dotnet build OneNoteMcp.slnx -warnaserror`, `dotnet test tests/OneNoteMcp.Tests`.

## Verify

- Unit: every test above green; `dotnet build OneNoteMcp.slnx -warnaserror` clean.
- **Live, desktop app (from the issue), with Phill:** with this build registered, ask "Save my Trip plans section as a PDF in my Downloads folder". Expect: the permission form appears titled "Allow exports to your Downloads folder?" with the full path; Allow; Claude retries once; the PDF is in Downloads; `settings.json` `exportRoots` ends with the Downloads folder and the default is still first.
- Live follow-ups, same sitting, one run each: a second export to Downloads asks nothing; "Remove Downloads from my export folders" shows the revoke form and Allow removes it; an export asked for in `C:\Windows` (or the drive root) is refused with no form; Claude Code (elicitation) shows the dialog for an export into an existing folder that is neither in OneDrive's top level nor holds a notebook (for example a new empty folder inside Downloads or on another drive), and the file lands. Desktop and Documents are not used here: with Known Folder Move they are `OneDrive\Desktop` and `OneDrive\Documents`, top-level OneDrive folders, which are refused (Fable F4), and Documents usually holds the `OneNote Notebooks` folder, which the notebook scan refuses.
- Record each result, dated, in the spine's Deferred/verification rows.

## 5. Decisions (Phill, 2026-12-10)

Phill approved the plan on 2026-12-10 with:

- **D1 to D7 accepted as recommended**: D1 (b) deeper OneDrive folders approvable with the synced line; D2 (a) lasting only; D3 (a) the target's existing folder; D4 (a) `ExportPathNotAllowed`, retryable with a request ID or after a decline; D5 (a) chat-added roots only, a revoked one keeps protecting; D6 (a) no CLI; D7 (a) for now, `knownFolder` only if the live check shows the model can't find Downloads.
- **Removable drives are allowed**, with a line in the dialog and form saying the folder is on a removable drive (like the synced line).
- **All ten Fable review findings fixed**, as built:
  1. A revoked root stays a protected root but is not checked by the write-blocking guard; a live chat root's guard `userAction` names the revoke. Tested: revoke, open a notebook there, writes still work.
  2. 8.3 short names: each form's long name (`GetLongPathName`) must be the same folder, else refused; the rules run on that one name. One test per alias.
  3. A bounded downward scan for `*.onetoc2` (4 levels, 2,000 folders); a limit or an unreadable folder fails closed; reason "holds one of the user's notebooks".
  4. Known Folder Move: `OneDrive\Desktop` and `OneDrive\Documents` are top-level OneDrive folders and refused, reason "a top-level OneDrive folder; pick a folder inside it"; tested; the Verify step changed.
  5. The open notebooks are read with a direct `GetHierarchy` before the settings lock (a failure refuses); a pure check runs on that XML inside the lock; the guard's cache is never used for approval.
  6. A target outside the roots is classified before any existence probe; `FileExists` comes only after approval's re-resolve. Tested both.
  7. `ExportFolderUnapproved`, a `WritePipeline` catch branch with `PausedAsync` and an asked-once flag; step 1 runs again on a fresh `settings()`; a decline is a retryable `ExportPathNotAllowed`; class comments updated.
  8. A record counts only while its folder is in `exportRoots`; one missing there reads as revoked; re-approval replaces the record and clears `revokedAt`. Each state tested.
  9. Anything under the profiles folder outside the current user's profile (Public, Default, other users) is refused.
  10. The default root stays implicit: readers put the computed default first when every root the file names is a live chat approval; it is never written.
- **Built differently from section 1.6**: `list_grants` lists only the export folders approved from the chat (the revocable ones), not every root. Listing the hand-written roots and the default added a row to every listing, named the user's profile path to the model, and gave no action the model could take.

## 5a. Open decisions as planned (now decided)

**D1. Folders that sync to OneDrive (deeper than one level).**
(a) never approvable from the chat; (b) approvable, the form adds "This folder is synced to OneDrive, so files saved here are uploaded"; (c) no special treatment.
Recommended: (b). The default root is already in OneDrive on Known Folder Move PCs and the guide calls that fine; (a) would refuse Documents subfolders for those users. The shallow rule (OneDrive root or one level below) stays refused either way.

**D2. Lasting only, or also "just this export".**
(a) lasting only; (b) the form offers "This export only" and "Always".
Recommended: (a). A one-time export outside every root would put a plaintext `.one` of a protected section where AD-21's path rule doesn't cover it; (b) would need that format refused or a temporary root. The issue asks for the folder to be added.

**D3. Which folder is approved.**
(a) the target's own folder, which must exist; (b) the nearest existing folder above the target, with the missing ones created on export; (c) the target's folder, created after approval.
Recommended: (a). The checks in 1.5 can inspect a real folder (notebooks under it, junctions), and nothing new is created on the user's disk by the model's choice of name. The user can still name a subfolder after approval: subfolders of a root are already created by the export.

**D4. The error in the form route.**
(a) `ExportPathNotAllowed`, retryable when it carries a `permissionRequestId` or follows a declined dialog; (b) `WriteNotGranted` as writes use.
Recommended: (a). The guide and skill already branch on `ExportPathNotAllowed`; an export takes no write grant, and (b) would send the model to look for one.

**D5. Revoke scope, and whether a revoked folder keeps protecting.**
(a) chat-added roots only, and a revoked one keeps protecting by path; (b) chat-added only, revoked ones stop protecting; (c) any root, including hand-written and the default.
Recommended: (a). Epic 3 Q11 made export roots protected so plaintext `.one` copies stay guarded; (b) would quietly lift that for copies already there. (c) would let a chat click remove the default root, changing where relative names land.

**D6. A CLI for clients with neither dialog nor form.**
(a) none: those users edit `settings.json`, as Q8 decided; (b) `OneNoteMcp grant --export-folder "<path>"` and its `--revoke`.
Recommended: (a). Every supported client has one of the two routes, and Q8 chose no new CLI.

**D7. Letting the model name a known folder.**
The model in a desktop chat may not know the profile path (inferred, not checked). (a) nothing new: the model passes a full path; (b) `publish` takes an optional `knownFolder` (`downloads`, `desktop`, `documents`), resolved by the server, with `path` then a file name inside it.
Recommended: (b), only if the live Verify shows the model can't find Downloads on its own; otherwise (a). Run the Verify's first step on a build without (b) first, since (b) is a second contract change.


## Live-check amendment, 2026-12-10

**Status: decided (Phill, 2026-12-10) and built.** This section supersedes the parts of sections 1 to 5 it names. The record-file approach first proposed here (`exports.json`, E1 to E7) was **not** adopted: Phill chose "by file type" instead.

### What the live check found (PR #350, 2026-12-10)

- **Claude Code** (dialog, export to an existing folder on another drive): passed.
- **(a)** In the desktop app, `~\Downloads\Seed.pdf` was taken as a relative name, so a folder `~\Downloads` was made inside the first export root.
- **(b)** Downloads couldn't be approved: a closed notebook's folder one level down, holding only its `.onetoc2`, tripped the downward notebook scan (Fable F3).

### The decision (Phill, 2026-12-10)

1. **Protection by type, not by folder.**
   - An export folder (every `exportRoots` entry, the default, a folder approved from the chat, and one approved then revoked or removed) protects by path only **loose** `.one` and `.onepkg` files under it: a copy whose own folder holds no `.onetoc2`.
   - A section whose notebook folder holds a `.onetoc2` (a real notebook) is never protected by an export folder, and neither is a notebook's own path.
   - The opened-copies folder, the backups folder and the legacy locations keep full folder-level protection, as today.
2. **Entry 15's guard goes.** Notebooks are no longer affected, so the write-disabling guard (`exportRootHoldsNotebooks`, `ExportRootGuard`) and the approval's downward notebook scan are removed. `ExportRootGuard.MarkerFileName` moves to `OpenedCopies.MarkerFileName`.
3. **No copy into a notebook's folder.** `publish` refuses, at export time, a `.one` or `.onepkg` target whose folder holds a `.onetoc2` or lies inside a notebook's folder (`ExportPathNotAllowed`, not retryable). The approval keeps refusing folders inside a notebook's folder.
4. **`~` and environment variables are refused** (E6, E7).
   - What counts: a leading `~`; `%NAME%`, where NAME is a variable-name shape and never a hex pair, so `%C3%A9` and `%20` pass; `$env:`; a leading `$HOME`.
   - The refusal is `InvalidArgument`, not retryable. Its `userAction` tells Claude to ask the user which folder they meant, suggesting their Downloads, Desktop and Documents full paths.
   - It is wired at each tool's own path argument:
     - `publish`: `path`;
     - `open_package`: `package` and `destination`;
     - `open_notebook`: `path`;
     - `create_notebook`: `folder`;
     - page writes: only for file paths new against the step-3 read.
   - It is never inside `FilePathGate.Canonical`, which serves `pathCache`, temporary folders and hook paths. URL-form link targets are excluded.
5. **Kept from the Fable review of the record approach:**
   - The loose-file rule matches with the existing `Protection` prefix logic (`PathUnder`: canonical and plain forms, segment boundary, ignoring case).
   - Every spine line that still stated the old folder rule is updated: AD-10's invalid-file and `SettingsInvalid` line, AD-21's shallow rule, `open_notebook`, AD-8's journal restore, the `ExternalWrite` row, and entry 15 in AD-11.
   - So are `ReadAccess`'s remembered export roots and shallow check, `Protection.ByPathReason` and `Phrase`, and `PublishUseCase`'s notebook-package advice.
6. **E5 is not adopted.** Top-level OneDrive folders stay unapprovable and the shallow-root rule stays, for this reason:
   - Under the loose-file rule, a web address counts when it maps back to an existing local file with no `.onetoc2` beside it.
   - Whether a cloud notebook's sections exist as such local files in the OneDrive folder is unmeasured.
   - So a root that is the OneDrive folder may still protect the user's own cloud notebooks. The shallow rule's reason may still apply, so the rule stays.

### How it is built

- **`Protection`** keeps two root lists:
  - `Roots`: full, folder-level (backups, opened copies, legacy).
  - `ExportRoots`: loose copies only.

  `UnderRoot(path)` is "under a full root, or a loose copy in an export folder". The latter needs a `.one` or `.onepkg` extension, the prefix test, and no `.onetoc2` in the file's folder **or any folder above it** (`NotebookFolders.InsideANotebookFolder`, one read per folder per call, cached). The walk up comes from the build's review pass: a notebook's section-group subfolders and `OneNote_RecycleBin` hold no `.onetoc2` of their own, so checking only the file's own folder would have protected those sections. That fails closed, but it breaks "a notebook is never affected". The "own folder" wording of decision 1 is read as "the folder is part of no notebook". For a web address, the local file it maps back to must exist. `Protection.RootsOf` and `ExportRootsOf` split the settings. The Xml layer's `underRoot` test is the same function, so a notebook's own path under an export folder never counts.
- **`ShallowExportRoots`** replaces `ExportRootGuard` (backlog 13's check only, no OneNote read). `WritePipeline` takes `oneDrive` instead of `guard`. `ReadAccess` loses its guard parameter.
- **`ExportTarget.RefuseANotebookFolder`**, in `publish` step 1 and again in `Validate`.
- **`FilePathText`** (Core/Writes): `UsesShellShorthand`, `Refuse` and `UserAction`, with a seam for the known folders. PowerShell's braced `${env:NAME}` is refused too (found in the review pass).
- **The read-side shallow check** uses this run's export folders exports may use (`ExportRoots.Paths`), not the retired ones, as the write side does (found in the review pass).
- **Journal entries protected only by an export root:**
  - They stay as written (encrypted) until retention removes them.
  - Restoring one is refused as "no longer protected" (`ObjectNotFound`, retryable once the section is password-protected at the same path).
  - `list_journal` follows the section's protection now.
  - It fails closed (spine AD-8).

 later in a segment (`C---
title: 'Approve a new export folder from the chat'
type: 'feature'
ticket: '337'
created: '2026-12-10'
status: 'built'
route: 'full'
hitl: true
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md'
---

# Story #337: approve a new export folder from the chat

## Intent

**Problem.** `publish` writes only under `exportRoots`. A path anywhere else is `ExportPathNotAllowed`, not retryable, and its `userAction` says only the user can change `exportRoots` by editing `settings.json` (`src/OneNoteMcp.Core/Writes/ExportTarget.cs`, `NotAllowedUserAction`; spine AD-11 Exports, "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)"). A non-technical user who asks for "my Downloads folder" has no way forward in the chat (rc.5 run, Use it page example 14).

**Approach.** When a `publish` target is outside every export root, and every other step-1 check has passed, the server asks the user, through the same two routes as a write grant (the elicitation dialog, or the in-chat permission form), whether to allow exports to the target's folder. An Allow adds that folder to `exportRoots` in `settings.json`, so this export and later ones go there. Some folders are never offered (below). The removal goes through `request_permission` with `kind: revoke`, as for other grants.

This changes epic 3 decision Q8 (Phill, 2026-11-12, option a: "the user manages `exportRoots` by editing `settings.json` by hand… No new CLI"). Hand editing stays; the chat becomes a second way in.

## What exists today (read this session)

- **Export roots.** `settings.json` `exportRoots[]`, absolute paths. Absent means the default `Documents\OneNote Exports` (`SettingsSnapshot.cs`, `ExportRoots.Default`; `SettingsStore.ReadExportRoots`). Read at every call. No writer method exists for it (`SettingsWriter.cs` writes grants only).
- **The target check.** `ExportTarget.Resolve` → `UnderARoot`: extension, no `:` after the drive, `FilePathGate.Canonical` (GetFullPath, links and junctions followed one hop at a time, UNC, device and mapped network drives refused), inside a root (`PathUnder.IsUnder`, segment boundary, case-insensitive), nothing there yet. `PublishUseCase` runs it in step 1 (before `RefuseLocked` and `CheckReadGrant`) and again under the lock in `Validate`.
- **Export roots are also protected roots.** `Protection.RootsOf` = export roots + backups folder + opened-copies folder + legacy roots (AD-21 What's protected, entry 15, epic 3 Q11). A section whose path lies under an export root counts as password-protected, so a plaintext `.one` export stays guarded when reopened.
- **The export-root guard** (`ExportRootGuard`, AD-11 entry 15 Q1, backlog 13): while a root holds an open notebook of the user's (without the opened-copies marker) or lies inside one, or is a OneDrive folder or one folder below one, reads warn and **every write fails `SettingsInvalid`**.
- **The permission form** (AD-6 Form route, Approval lifecycle; `PermissionRequests.cs`, `ApprovalsStore.cs` `PermissionKinds`, `permission-form.html`, `PermissionTools.cs`). Kinds: `write`, `read` (lasting or `once`), `delete`, `files`, `folder` (one-call), `revoke`. Requests are bound to the asking process, live 10 min, are single-use, at most 20 pending; the answerer re-checks per kind before writing anything. Revokable grant kinds today: `writeNotebook`, `permanentDeleteNotebook`, `readSection` (`PermissionRequests.RevokableKinds`).
- **The closest precedent** is the `folder` kind (`create_notebook`'s location, AD-7 `Create`): a folder chosen by the user, re-checked at answer time by a `folderCheck` callback, with `NotebookFolders.OwnFolders` and `InsideANotebookFolder` as refusals.

## 1. Design

### 1.1 When a request is made

`publish` step 1 changes order. Today `ExportTarget.Resolve` runs before `RefuseLocked`/`CheckReadGrant`. New order:

1. Object checks as today (kind, format, notebook package checks, EMF).
2. `snapshot.EnsureWritable()`.
3. `ExportTarget.Resolve` split in two: `ExportTarget.Classify(raw, roots, format)` returns either `Allowed(target)` or `OutsideRoots(target, folder)` (the canonical target and its canonical parent folder), and throws every other refusal exactly as today (`InvalidArgument` for a malformed, network or device path, the extension, `FileExists`). Only "it isn't inside an export root" becomes `OutsideRoots`. A relative path always lands under the first root, so it is never `OutsideRoots`.
4. `RefuseLocked` and `CheckReadGrant`, as today. So the user is never asked about a folder for a call those checks refuse (the rule AD-7 step 1 already follows for the write-grant dialog, 3.14 Fable review).
5. If `OutsideRoots`: `ExportFolderCandidate.Check(folder, snapshot, oneDrive, openNotebooksXml)` (new, pure, in Core). A never-approvable folder (1.5) is `ExportPathNotAllowed`, not retryable, its message saying why, and **no request is made**. Otherwise the server asks (1.3), then re-resolves with the new roots.

Under the lock (`Validate`), `ExportTarget.Resolve` runs again against a fresh `settings()` read; with the folder approved it now passes as any root does. If the user approved but the folder changed underneath (a junction swapped in), the re-resolve's canonical target differs and the call fails `ExportPathNotAllowed` as today.

### 1.2 What is approved

- **The target's own folder**, canonical (links followed), which **must already exist**. "Save it in Downloads" approves `%USERPROFILE%\Downloads`; once approved, its subfolders are inside it too (`PathUnder`). A target in a folder that doesn't exist yet is `ExportPathNotAllowed` with a `userAction` to export into an existing folder (open decision D3).
- It is appended to the end of `exportRoots`, so the first root, where relative names land, never changes. When `exportRoots` is absent from the file, the writer writes only the new folder plus `exportRootsIncludeDefault: true`, and readers put the computed default first (as built, Fable F10 and the build review).
- A record of the approval goes in a new top-level member, `exportRootsAdded{<canonical folder>: {grantedAt, grantedVia: "elicitation", prompt?: "form"}}`. Older readers ignore unknown members (AD-10), and `exportRoots` stays an array of strings, so a released server reads the file unchanged and simply sees one more root. The record tells `list_grants` and the revoke which roots came from the chat.

### 1.3 What the user sees

The dialog and the form show the same words (`PermissionWords.ExportFolder`, new):

> **Allow exports to your Downloads folder?**
> Claude asked to save an export in this folder:
> `C:\Users\…\Downloads` (full canonical path, as shown to the user only)
> If you allow it, Claude can save exports here and in folders inside it until you remove it. The folder is added to your export folders in settings.json.
> [optional line] This folder is synced to OneDrive, so files saved here are uploaded.
> **Allow** · **Deny**

- The friendly name ("your Downloads folder", "your Desktop", "your Documents folder") is used **only when the canonical folder equals that known folder's canonical path exactly** (`SHGetKnownFolderPath`, `FOLDERID_Downloads`; .NET's `SpecialFolder` has no Downloads). Otherwise the title is "Allow exports to this folder?". The **full path is always shown**: a folder named "Downloads" elsewhere must not borrow the label.
- The path and names go to the user only (dialog or `get_permission_request`, app-only), never into a tool result or a log (AD-9, AD-13). `request_permission`'s result stays nameless, as today.
- The form's chat line after an answer: "Permission form: you allowed the export folder Claude asked for. Claude will retry." (no path, per AD-6 The form).

### 1.4 The three client routes

| Client | What happens |
|---|---|
| **Declares elicitation** | Step 1 raises the dialog (Allow/Deny), with the deadline paused as for the write-grant dialog. Allow: the writer appends the root under `Local\OneNoteMcp.Settings`, after re-running `ExportFolderCandidate.Check` on a fresh snapshot inside the lock; then the call goes on in the same call. Decline/cancel: `ExportPathNotAllowed`, **retryable**, `userAction` "the user declined; export into an export folder, or ask again". |
| **Form route only** (asker connection, AD-6) | `ExportPathNotAllowed`, retryable, with `permissionRequestId` and the standard `userAction` (call `request_permission`, wait, retry the same call once). Kind `exportFolder`, keyed by the canonical folder, lasting like `write`: the answerer re-checks and writes `exportRoots` + `exportRootsAdded` at answer time; the retry then resolves normally. Deny: the retry gets `ExportPathNotAllowed`, retryable, once; a later retry makes a new request. The 30 s "form never opened" rule and the CLI-free fallback text apply as for other kinds. |
| **Neither** | Today's `ExportPathNotAllowed`, not retryable, its `userAction` unchanged in substance: the user adds the folder to `exportRoots` in `settings.json` (D6: no new CLI). |

### 1.5 Never approvable from the chat

`ExportFolderCandidate.Check` refuses, at request time and again at answer time and inside the settings lock, when the canonical folder **or its plain form**:

1. is not a fully qualified local path, or is a UNC, device or mapped network path, or reaches one through a link (already `FilePathGate.Canonical`);
2. holds a control, format (bidi included), or line/paragraph separator character anywhere in its path (spoofing what the dialog shows);
3. is a drive root (`X:\`);
4. is, is inside, or is a parent of: the Windows folder, Program Files (both), ProgramData, the user profile folder itself (inside it is fine: Downloads, Desktop, Documents), AppData Roaming, Local and LocalLow (so Temp, OneNote's cache, Startup are covered);
5. is, is inside, or is a parent of one of OneNoteMcp's own folders (`NotebookFolders.OwnFolders`: settings folder, journal folder and its `backups`, `%USERPROFILE%\.onenote-mcp`, the old `%APPDATA%\OneNoteMcp` and `%LOCALAPPDATA%\OneNoteMcp`) or the opened-copies folder;
6. would make `ExportRootGuard.Problem(roots + candidate, openNotebooks)` non-null: it holds an open notebook of the user's, or lies inside one, or is a OneDrive folder or one folder below one. **This is not optional**: approving such a folder would make every write fail `SettingsInvalid` and turn the user's notebook into a protected one;
7. lies inside a closed notebook's folder (`NotebookFolders.InsideANotebookFolder`, a `*.onetoc2` at or above it);
8. is already an export root (then it isn't `OutsideRoots`; listed for completeness).

The refusal is `ExportPathNotAllowed`, not retryable; its message names the reason class ("a system folder", "a folder OneNoteMcp keeps for itself", "a folder that holds one of your notebooks") without the path, and its `userAction` says to pick another folder, or that the user can edit `settings.json` themselves. Rules 6 and 7 need one `GetHierarchy` (the guard's own 30 s cache) and a directory walk; a COM failure there refuses the request, as the answer-time checks do today (AD-6).

### 1.6 Revoke and listing

- `list_grants` adds rows of kind `exportFolder`: one per `exportRoots` entry, with `grantedVia` from `exportRootsAdded` (`elicitation`, with `prompt: form` when it came from the form) or `settings` for a root the user wrote by hand (including the default). The path is in the row, as notebook paths already are.
- `request_permission` with `kind: revoke` accepts `grantKind: exportFolder` **only for roots recorded in `exportRootsAdded`** (D5). The form names the folder; Allow removes it from `exportRoots` and marks its record `revokedAt`. Roots the user wrote by hand are removed by hand.
- A revoked folder **keeps protecting by path** (D5): `Protection.RootsOf` adds every `exportRootsAdded` entry with `revokedAt`, so a plaintext `.one` exported there earlier stays guarded if it is reopened (epic 3 Q11). Such a folder is no longer an export target, and the write-blocking guard no longer checks it (as built, Fable F1), so the revoke form says plainly: "Files already saved there stay, and OneNote copies there stay protected."

## 2. Strongest case against

**The case against doing this at all.** Today the export boundary is a file the model can't change (the plugin guard blocks `settings.json`) and that the user must edit on purpose. Every chat route to widen it gives a prompt-injected model a one-click path to a new place for files to land, and the one click is the only gate. AD-6 Limits already concedes that elicitation hooks can auto-answer dialogs and that headless runs cancel them. Widening the export boundary is also *lasting*: unlike a `files` or `folder` one-call approval, an exported folder stays until revoked, so one careless click is permanent. And because export roots double as protected roots, every approval silently changes what counts as protected.

Why go ahead anyway: the same objection applies to write grants, which are lasting, one click and through the same routes, and Phill accepted that (Inbox, 2026-12-06). An export writes a copy the user asked for; it changes nothing in OneNote. The real risks are where the copy lands and what the root does to protection, and those are handled below.

| Risk | How the design answers it |
|---|---|
| **A prompt-injected page asks for an export** ("export this notebook to C:\…\Shared\x.onepkg") | The form or dialog is required for every new folder and shows the full canonical path, not a label the model chose. The server's instructions already say exports happen only when the user asks (AD-11). Content in a protected section still needs its read grant (AD-21 Copies outside OneNote), checked before the folder is asked about. Accepted gap, as for write grants: a user who clicks Allow on a path they don't read is not protected. |
| **Steering exports into a synced or cloud folder** (OneDrive, a SharePoint library, Dropbox) to get content off the machine | A OneDrive folder itself or one level below is never approvable (rule 6, the existing shallow-root rule). Deeper OneDrive folders get the "synced to OneDrive, so files saved here are uploaded" line (D1). Other sync clients (Dropbox, Google Drive, SharePoint libraries synced outside the OneDrive account folders) **can't be detected reliably**; the full path is the user's only cue. Inferred, not measured: whether the Cloud Files sync-root registration could detect them; a follow-up spike if Phill wants it. Note the default root already sits in OneDrive on PCs with Known Folder Move, and the guide says that is fine for files. |
| **System folders** (Windows, Program Files, Startup, AppData) as a way to plant a file | Never approvable (rule 4). The extension is fixed by the format (`.pdf`, `.docx`, …, never `.exe`/`.lnk`/`.bat`), and nothing ever overwrites (`FileExists`), so even a mistaken root can't replace a file; this limits harm but doesn't justify allowing them. Startup is under AppData, so it is covered. |
| **OneNoteMcp's own folders** (settings, journal, backups, opened copies, the approvals store) | Never approvable (rule 5). An export there could plant a file the server later reads as a backup or an opened copy. |
| **UNC paths, mapped drives, device paths** | Refused before any request (`FilePathGate.Canonical`, rule 1), as today. A network share is never an export root from the chat. |
| **Path traversal** (`..`, mixed separators, 8.3 short names, trailing dots/spaces) | The request is keyed and shown by the canonical form (`GetFullPath` plus link resolution), and the same canonicaliser re-runs at answer time and under the lock; the export's own target is re-resolved under the lock and must equal step 1's. A short name is canonicalised by `GetFullPath` only as far as Windows expands it; the *display* is the canonical string that the root is stored as, so what the user approves is what is stored. |
| **Junctions and reparse points** (approve `Downloads\x`, which is a junction to `C:\Windows`; or swap a junction in after approval) | Links are followed hop by hop before anything is shown (`FilePathGate`), so the form shows and stores the **target** of the junction, and rule 4 refuses it. A junction swapped in *after* approval: every later export re-resolves the target canonically and must be inside a root, so a folder that now leads elsewhere is outside every root and asks again (or is refused). The stored root is canonical, so a junction under the root that leads out of it fails `PathUnder` (today's behaviour). |
| **A notebook under the folder** (Downloads holds an unpacked notebook the user opened) | Rules 6 and 7. Without them, approving Downloads would make that notebook "protected" and every write fail `SettingsInvalid`. |
| **A spoofed name** (a folder called "Downloads" in a share, or bidi characters reversing the shown path) | The friendly name only on an exact known-folder match; full path always shown; any control/format character in the path refuses the folder (rule 2). |
| **Self-approval through the form tools** | Unchanged AD-6 protections: `answer_permission` is app-only, listed only on the answerer, refused for its own process's request; the plugin guard refuses starting OneNoteMcp by hand. `exportRootsAdded` is in `settings.json`, already guarded in Claude Code; unguarded on the desktop (AD-6 Limits, README). |
| **Approval drift** (the folder is renamed, or a different folder appears at the same path later) | As AD-6 says for notebook grants: a root follows its path. Accepted and stated in the README. |
| **Root accumulation** | Each approval adds one root; `list_grants` shows them; revoke removes them. No cap (D-none); a cap would only block the user. |

## 3. Spine amendments (proposals, for Phill's approval)

- **AD-11 Exports:** replace "The user manages `exportRoots` by editing `settings.json` (epic 3 decision Q8)" with: the user manages `exportRoots` by editing `settings.json`, or approves a new folder from the chat (AD-6 kind `exportFolder`; #337, superseding Q8 for this route); add the never-approvable list (1.5) and the "target's own folder, existing, appended last" rule.
- **AD-6:** under How a grant is created, an export folder approval through the dialog or the form, lasting, stored in `exportRoots` plus `exportRootsAdded`. Approval lifecycle: a request of kind `exportFolder` records the canonical folder and the words shown; at answer time `ExportFolderCandidate.Check` runs again (COM failure or `SettingsInvalid` refuses the answer); Deny is `ExportPathNotAllowed`, retryable. Removing a permission: `grantKind: exportFolder`, chat-added roots only. `list_grants` gains the kind.
- **AD-7 `ExternalWrite`:** step 1 order for `publish` (target classified, then locked and read grant, then the folder prompt); the table row's "must be under `exportRoots`" gains "or approved in step 1".
- **AD-9:** `ExportPathNotAllowed` is retryable when it carries a `permissionRequestId` or follows a declined dialog; otherwise not, as today (table row at line 698).
- **AD-10:** settings shape gains `exportRootsAdded{<folder>: {grantedAt, grantedVia, prompt?, revokedAt?}}`; writing `exportRoots` materialises the default when absent.
- **AD-14:** tool contract change: `publish` description, `request_permission`'s `grantKind` enum, `list_grants` kind, `ExportPathNotAllowed`'s retryability. A minor version bump.
- **AD-21:** What's protected: roots in `exportRootsAdded` marked `revokedAt` stay protected roots (D5).

## 4. Tasks (TDD order)

Each task: write the failing test(s) first, then the code. Unit tests only; nothing here needs OneNote.

1. **Classify the target.** `ExportTarget.Classify` returning `Allowed`/`OutsideRoots`; `Resolve` keeps its contract by throwing on `OutsideRoots`.
   Tests (`PublishToolTests` or a new `ExportTargetTests`): a full path outside every root gives `OutsideRoots` with the canonical parent; a relative path is never `OutsideRoots`; malformed, UNC, device, mapped-drive, `:` stream, wrong extension and `FileExists` still throw their codes; a junction under a temp root leading out classifies by its target.
2. **The candidate check.** New `Core/Access/ExportFolderCandidate.cs` with a seam for known folders (`IKnownFolders`, tests pass made-up ones, as `GuardFolders` does) and the file system.
   Tests (`ExportFolderCandidateTests`, new): each rule in 1.5 refuses with its reason class: drive root; Windows, Program Files, ProgramData, profile itself, each AppData; a parent of the profile (`C:\Users`); every own folder and a parent of one; a folder with a `*.onetoc2` at or above it; an open notebook under it (fixture hierarchy XML); a OneDrive root and one level below; bidi and control characters. Allows: Downloads, Desktop, a subfolder of Documents, a deep OneDrive folder (flagged `synced: true`). Known-folder label only on an exact canonical match. A folder that doesn't exist is refused (D3).
3. **Settings read and write.** `SettingsStore` reads `exportRootsAdded` (unknown members ignored as today; a malformed one is `SettingsInvalid`, as for grants); `SettingsWriter.AddExportRoot(folder, via, prompt)` and `RevokeExportRoot(folder)`.
   Tests (`SettingsStoreTests`, `SettingsReplaceTests`): append keeps order and the first root; absent `exportRoots` is materialised as [default, new]; adding an existing root (any case) is a no-op; duplicate keys in `exportRootsAdded` make the file `SettingsInvalid`; revoke removes from `exportRoots`, keeps the record with `revokedAt`; a hand-written root can't be revoked through it; the writer re-runs the candidate check inside the lock and refuses if it now fails; a newer `schemaVersion` file is refused (AD-10).
4. **Protection of revoked roots.** `Protection.RootsOf` and `ExportRootGuard` include revoked chat roots (D5).
   Tests (`ProtectedByPathTests`, `ExportRootGuardTests`): a section under a revoked root is protected; under a live chat root too; a notebook under a revoked root warns `exportRootHoldsNotebooks`.
5. **Words.** `PermissionWords.ExportFolder` and its revoke words; the synced line; the chat line.
   Tests (`FormKindsTests`, `PermissionFormTests`): title with and without a known-folder match; full path always present; synced line only when flagged; the chat line names no path; a name with markup is set as text.
6. **The request kind.** `PermissionKinds.ExportFolder` (lasting); `PermissionRequests.AskExportFolder` and its answer branch (re-check via an injected `exportFolderCheck`, then `AddExportRoot` with `prompt: form`); `RevokableKinds` gains `exportFolder`.
   Tests (`PermissionRequestsTests`): one pending request per (process, canonical folder); retry before answer returns the same ID; Allow writes the root and a retry passes; Deny gives one declined result, then a new request; expiry after 10 min; answer refused on the asker's own process; answer refused when the check now fails (a notebook opened under it meanwhile) and the request stays pending; COM failure at answer refuses the answer; revoke of a chat root works, of a hand-written root is `InvalidArgument`.
7. **The elicitation dialog.** `IExportFolderPrompt` in Core; `ElicitationExportFolderPrompt` in `Server/Grants`; routing in `GrantPrompts` (elicitation, else form, else unsupported).
   Tests (`PublishToolTests` with the fake client): accept continues the same call and the file lands under the new root, `meta.outputPath` set; decline is `ExportPathNotAllowed` retryable; the deadline is paused during the dialog.
8. **Wire `publish`.** Step 1 order of 1.1; `Validate` re-resolves on a fresh snapshot.
   Tests (`PublishToolTests`): a locked section or a missing read grant is refused **before** any prompt (no dialog raised, no request made); a never-approvable folder makes no request; form route returns `permissionRequestId`; neither route returns today's error; a junction swapped between approval and `Validate` fails `ExportPathNotAllowed`.
9. **Listing and the form page.** `list_grants` rows of kind `exportFolder` with `grantedVia`; `permission-form.html` handles kind `exportFolder` (two buttons, no extra fields) and its revoke.
   Tests (`WriteGrantListingTests`, `PermissionFormTests`, the CSP hash test still green).
10. **Contract and docs.** `publish` and `request_permission` descriptions, `ToolContractTests`/`ContractSnapshot`, version bump in `Directory.Build.props`; README export section and Limits; the guide's `exports-and-packages.md`, `errors.md`, `tools.md` in both `plugin/skills/guide` and `guide-plugin` (`GuidePluginTests` keeps them in step); `ServerInstructions` if the permission paragraph needs the kind.
11. **Spine amendments** of section 3, after Phill approves them, with the dated decision references.

Build and tests: `dotnet build OneNoteMcp.slnx -warnaserror`, `dotnet test tests/OneNoteMcp.Tests`.

## Verify

- Unit: every test above green; `dotnet build OneNoteMcp.slnx -warnaserror` clean.
- **Live, desktop app (from the issue), with Phill:** with this build registered, ask "Save my Trip plans section as a PDF in my Downloads folder". Expect: the permission form appears titled "Allow exports to your Downloads folder?" with the full path; Allow; Claude retries once; the PDF is in Downloads; `settings.json` `exportRoots` ends with the Downloads folder and the default is still first.
- Live follow-ups, same sitting, one run each: a second export to Downloads asks nothing; "Remove Downloads from my export folders" shows the revoke form and Allow removes it; an export asked for in `C:\Windows` (or the drive root) is refused with no form; Claude Code (elicitation) shows the dialog for an export into an existing folder that is neither in OneDrive's top level nor holds a notebook (for example a new empty folder inside Downloads or on another drive), and the file lands. Desktop and Documents are not used here: with Known Folder Move they are `OneDrive\Desktop` and `OneDrive\Documents`, top-level OneDrive folders, which are refused (Fable F4), and Documents usually holds the `OneNote Notebooks` folder, which the notebook scan refuses.
- Record each result, dated, in the spine's Deferred/verification rows.

## 5. Decisions (Phill, 2026-12-10)

Phill approved the plan on 2026-12-10 with:

- **D1 to D7 accepted as recommended**: D1 (b) deeper OneDrive folders approvable with the synced line; D2 (a) lasting only; D3 (a) the target's existing folder; D4 (a) `ExportPathNotAllowed`, retryable with a request ID or after a decline; D5 (a) chat-added roots only, a revoked one keeps protecting; D6 (a) no CLI; D7 (a) for now, `knownFolder` only if the live check shows the model can't find Downloads.
- **Removable drives are allowed**, with a line in the dialog and form saying the folder is on a removable drive (like the synced line).
- **All ten Fable review findings fixed**, as built:
  1. A revoked root stays a protected root but is not checked by the write-blocking guard; a live chat root's guard `userAction` names the revoke. Tested: revoke, open a notebook there, writes still work.
  2. 8.3 short names: each form's long name (`GetLongPathName`) must be the same folder, else refused; the rules run on that one name. One test per alias.
  3. A bounded downward scan for `*.onetoc2` (4 levels, 2,000 folders); a limit or an unreadable folder fails closed; reason "holds one of the user's notebooks".
  4. Known Folder Move: `OneDrive\Desktop` and `OneDrive\Documents` are top-level OneDrive folders and refused, reason "a top-level OneDrive folder; pick a folder inside it"; tested; the Verify step changed.
  5. The open notebooks are read with a direct `GetHierarchy` before the settings lock (a failure refuses); a pure check runs on that XML inside the lock; the guard's cache is never used for approval.
  6. A target outside the roots is classified before any existence probe; `FileExists` comes only after approval's re-resolve. Tested both.
  7. `ExportFolderUnapproved`, a `WritePipeline` catch branch with `PausedAsync` and an asked-once flag; step 1 runs again on a fresh `settings()`; a decline is a retryable `ExportPathNotAllowed`; class comments updated.
  8. A record counts only while its folder is in `exportRoots`; one missing there reads as revoked; re-approval replaces the record and clears `revokedAt`. Each state tested.
  9. Anything under the profiles folder outside the current user's profile (Public, Default, other users) is refused.
  10. The default root stays implicit: readers put the computed default first when every root the file names is a live chat approval; it is never written.
- **Built differently from section 1.6**: `list_grants` lists only the export folders approved from the chat (the revocable ones), not every root. Listing the hand-written roots and the default added a row to every listing, named the user's profile path to the model, and gave no action the model could take.

## 5a. Open decisions as planned (now decided)

**D1. Folders that sync to OneDrive (deeper than one level).**
(a) never approvable from the chat; (b) approvable, the form adds "This folder is synced to OneDrive, so files saved here are uploaded"; (c) no special treatment.
Recommended: (b). The default root is already in OneDrive on Known Folder Move PCs and the guide calls that fine; (a) would refuse Documents subfolders for those users. The shallow rule (OneDrive root or one level below) stays refused either way.

**D2. Lasting only, or also "just this export".**
(a) lasting only; (b) the form offers "This export only" and "Always".
Recommended: (a). A one-time export outside every root would put a plaintext `.one` of a protected section where AD-21's path rule doesn't cover it; (b) would need that format refused or a temporary root. The issue asks for the folder to be added.

**D3. Which folder is approved.**
(a) the target's own folder, which must exist; (b) the nearest existing folder above the target, with the missing ones created on export; (c) the target's folder, created after approval.
Recommended: (a). The checks in 1.5 can inspect a real folder (notebooks under it, junctions), and nothing new is created on the user's disk by the model's choice of name. The user can still name a subfolder after approval: subfolders of a root are already created by the export.

**D4. The error in the form route.**
(a) `ExportPathNotAllowed`, retryable when it carries a `permissionRequestId` or follows a declined dialog; (b) `WriteNotGranted` as writes use.
Recommended: (a). The guide and skill already branch on `ExportPathNotAllowed`; an export takes no write grant, and (b) would send the model to look for one.

**D5. Revoke scope, and whether a revoked folder keeps protecting.**
(a) chat-added roots only, and a revoked one keeps protecting by path; (b) chat-added only, revoked ones stop protecting; (c) any root, including hand-written and the default.
Recommended: (a). Epic 3 Q11 made export roots protected so plaintext `.one` copies stay guarded; (b) would quietly lift that for copies already there. (c) would let a chat click remove the default root, changing where relative names land.

**D6. A CLI for clients with neither dialog nor form.**
(a) none: those users edit `settings.json`, as Q8 decided; (b) `OneNoteMcp grant --export-folder "<path>"` and its `--revoke`.
Recommended: (a). Every supported client has one of the two routes, and Q8 chose no new CLI.

**D7. Letting the model name a known folder.**
The model in a desktop chat may not know the profile path (inferred, not checked). (a) nothing new: the model passes a full path; (b) `publish` takes an optional `knownFolder` (`downloads`, `desktop`, `documents`), resolved by the server, with `path` then a file name inside it.
Recommended: (b), only if the live Verify shows the model can't find Downloads on its own; otherwise (a). Run the Verify's first step on a build without (b) first, since (b) is a second contract change.


## Live-check amendment, 2026-12-10

**Status: decided (Phill, 2026-12-10) and built.** This section supersedes the parts of sections 1 to 5 it names. The record-file approach first proposed here (`exports.json`, E1 to E7) was **not** adopted: Phill chose "by file type" instead.

### What the live check found (PR #350, 2026-12-10)

- **Claude Code** (dialog, export to an existing folder on another drive): passed.
- **(a)** In the desktop app, `~\Downloads\Seed.pdf` was taken as a relative name, so a folder `~\Downloads` was made inside the first export root.
- **(b)** Downloads couldn't be approved: a closed notebook's folder one level down, holding only its `.onetoc2`, tripped the downward notebook scan (Fable F3).

### The decision (Phill, 2026-12-10)

1. **Protection by type, not by folder.**
   - An export folder (every `exportRoots` entry, the default, a folder approved from the chat, and one approved then revoked or removed) protects by path only **loose** `.one` and `.onepkg` files under it: a copy whose own folder holds no `.onetoc2`.
   - A section whose notebook folder holds a `.onetoc2` (a real notebook) is never protected by an export folder, and neither is a notebook's own path.
   - The opened-copies folder, the backups folder and the legacy locations keep full folder-level protection, as today.
2. **Entry 15's guard goes.** Notebooks are no longer affected, so the write-disabling guard (`exportRootHoldsNotebooks`, `ExportRootGuard`) and the approval's downward notebook scan are removed. `ExportRootGuard.MarkerFileName` moves to `OpenedCopies.MarkerFileName`.
3. **No copy into a notebook's folder.** `publish` refuses, at export time, a `.one` or `.onepkg` target whose folder holds a `.onetoc2` or lies inside a notebook's folder (`ExportPathNotAllowed`, not retryable). The approval keeps refusing folders inside a notebook's folder.
4. **`~` and environment variables are refused** (E6, E7).
   - What counts: a leading `~`; `%NAME%`, where NAME is a variable-name shape and never a hex pair, so `%C3%A9` and `%20` pass; `$env:`; a leading `$HOME`.
   - The refusal is `InvalidArgument`, not retryable. Its `userAction` tells Claude to ask the user which folder they meant, suggesting their Downloads, Desktop and Documents full paths.
   - It is wired at each tool's own path argument:
     - `publish`: `path`;
     - `open_package`: `package` and `destination`;
     - `open_notebook`: `path`;
     - `create_notebook`: `folder`;
     - page writes: only for file paths new against the step-3 read.
   - It is never inside `FilePathGate.Canonical`, which serves `pathCache`, temporary folders and hook paths. URL-form link targets are excluded.
5. **Kept from the Fable review of the record approach:**
   - The loose-file rule matches with the existing `Protection` prefix logic (`PathUnder`: canonical and plain forms, segment boundary, ignoring case).
   - Every spine line that still stated the old folder rule is updated: AD-10's invalid-file and `SettingsInvalid` line, AD-21's shallow rule, `open_notebook`, AD-8's journal restore, the `ExternalWrite` row, and entry 15 in AD-11.
   - So are `ReadAccess`'s remembered export roots and shallow check, `Protection.ByPathReason` and `Phrase`, and `PublishUseCase`'s notebook-package advice.
6. **E5 is not adopted.** Top-level OneDrive folders stay unapprovable and the shallow-root rule stays, for this reason:
   - Under the loose-file rule, a web address counts when it maps back to an existing local file with no `.onetoc2` beside it.
   - Whether a cloud notebook's sections exist as such local files in the OneDrive folder is unmeasured.
   - So a root that is the OneDrive folder may still protect the user's own cloud notebooks. The shallow rule's reason may still apply, so the rule stays.

### How it is built

- **`Protection`** keeps two root lists:
  - `Roots`: full, folder-level (backups, opened copies, legacy).
  - `ExportRoots`: loose copies only.

  `UnderRoot(path)` is "under a full root, or a loose copy in an export folder". The latter needs a `.one` or `.onepkg` extension, the prefix test, and no `.onetoc2` in the file's folder **or any folder above it** (`NotebookFolders.InsideANotebookFolder`, one read per folder per call, cached). The walk up comes from the build's review pass: a notebook's section-group subfolders and `OneNote_RecycleBin` hold no `.onetoc2` of their own, so checking only the file's own folder would have protected those sections. That fails closed, but it breaks "a notebook is never affected". The "own folder" wording of decision 1 is read as "the folder is part of no notebook". For a web address, the local file it maps back to must exist. `Protection.RootsOf` and `ExportRootsOf` split the settings. The Xml layer's `underRoot` test is the same function, so a notebook's own path under an export folder never counts.
- **`ShallowExportRoots`** replaces `ExportRootGuard` (backlog 13's check only, no OneNote read). `WritePipeline` takes `oneDrive` instead of `guard`. `ReadAccess` loses its guard parameter.
- **`ExportTarget.RefuseANotebookFolder`**, in `publish` step 1 and again in `Validate`.
- **`FilePathText`** (Core/Writes): `UsesShellShorthand`, `Refuse` and `UserAction`, with a seam for the known folders. PowerShell's braced `${env:NAME}` is refused too (found in the review pass).
- **The read-side shallow check** uses this run's export folders exports may use (`ExportRoots.Paths`), not the retired ones, as the write side does (found in the review pass).
- **Journal entries protected only by an export root:**
  - They stay as written (encrypted) until retention removes them.
  - Restoring one is refused as "no longer protected" (`ObjectNotFound`, retryable once the section is password-protected at the same path).
  - `list_journal` follows the section's protection now.
  - It fails closed (spine AD-8).

) stays ordinary.
- **The `%…%` rule:**
  1. A `%NAME%` naming a variable defined in this process's environment is refused, so an escape can't hide one.
  2. Every `%XX` hex escape is then consumed, left to right.
  3. A letter-first `%NAME%` (letters, digits, `_`, parentheses) in what remains is refused.

  So `R%C3%A9sum%C3%A9.pdf` and `100%_done%.pdf` are allowed: `_done` isn't letter-first and isn't defined. cmd's dynamic variables whose names start with two hex digits (`%DATE%`, `%CD%`) aren't caught; that is accepted.
- **A web address** under an export folder's tail, ending in `.one` or `.onepkg`, is protected unless its mapped local file exists under an export folder and sits inside a notebook there by the bounded walk. No local file found, it stays protected (fails closed). A cloud notebook's sections under an export folder's tail are therefore protected. That fails closed, and the shallow rule keeps such tails at least two segments deep.
- **Other changes:**
  - `ExportRootGuardTests` is renamed `LooseCopyProtectionTests`.
  - `ToolWarnings.ExportRootHoldsNotebooks` is removed: no code, tool contract or plugin doc uses it.
  - The stale wording is fixed in the spine, README, `Protection`, `ReadAccess` and `OpenPackageTool`.

### Strongest case against the by-type rule

| Case | Answer |
|---|---|
| A copy moved or renamed out of the export folders by hand | It stops counting. **Accepted gap**, as for any copy the user makes elsewhere; the README states it. Moving it out already lifted protection under the folder rule. |
| A loose `.one` dropped by hand into an export folder | Now protected: fine, it fails closed. |
| A `.onetoc2` dropped beside an exported `.one` to unprotect it | **Decided: accepted, not refused** (Phill, 2026-12-10, point 7). The server can't refuse a file-system action. Doing this is no stronger than moving or renaming the copy out, which already unprotects it. The model can't write a `.onetoc2` through any tool: `publish` writes only export formats, and a `.one` or `.onepkg` into a notebook's folder is refused. A shell command can; the plugin guard was never a defence against that (AD-6 Limits). Tested: `ExportRootGuardTests.ANotebookTocDroppedBesideAnExportedCopy_UnprotectsIt_AnAcceptedGapLikeMovingItOut`. |
| A notebook unpacked by hand from a `.onepkg` into an export folder | No longer protected. `open_package` always unpacks into the opened-copies folder, which stays folder-level. A hand unpack is the user's own copy. H1 keeps password-protected sections encrypted inside a notebook package, so only sections protected by location alone are plaintext there. |
| A cloud copy reported by web address | It counts only when its local file exists in the mapped OneDrive folder and is loose. If OneDrive dehydrates the file or it isn't synced locally, it stops counting. That is unmeasured; see E5 and the deferred row. |
| A shell-style path the model guesses | Refused, never expanded (decision 4). |
| OneNote itself writes a `.onetoc2` beside a loose copy when it opens one, which would unprotect it (Fable finding #1 on 8be02c8) | **Does not hold for a double-click open.** Measured 2026-12-10 by Phill, one run: he double-clicked an exported `Seed.one` in an export folder (a test folder on D:). OneNote opened it under Open Sections, and he closed it. Afterwards the folder held only `Seed.one` (modified by OneNote) and `Seed.pdf`; no `.onetoc2` was written. The copy stays loose, so it stays protected. Not measured: opening the copy's folder as a notebook (File > Open or `open_notebook`), which spine AD-7's O6 says writes a `.onetoc2` into any folder OneNote opens; that is the user making the folder a notebook. |

### Verify

- **Unit:** `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`.
- **Live, desktop app:**
  - "Save it in ~/Downloads" is refused, and Claude asks which folder, offering the full Downloads path.
  - "Save my Trip plans section as a PDF in my Downloads folder" approves Downloads, now with a closed notebook folder inside it, and the PDF lands.
  - A notebook kept in an export folder reads and writes with no warning.
  - A `.one` export of a protected section, double-clicked open in OneNote, can't be read without a grant.
