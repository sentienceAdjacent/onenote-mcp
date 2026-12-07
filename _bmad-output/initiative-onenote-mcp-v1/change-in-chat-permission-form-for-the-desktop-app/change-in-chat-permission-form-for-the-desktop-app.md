# Change: in-chat permission form for the desktop app

Status: approved by Phill (Inbox, 2026-12-06), after the owner's picks and three Fable reviews; applied to the spine 2026-12-06. The ticket changes (§4.7) wait on his pick before anything goes on GitHub.
Trigger: spike "Live check: the .mcpb in the Claude desktop app" (#239), findings in `epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md`.
Owner goals (Phill, Inbox, 2026-12-05): (1) installing one way should work in the other; (2) no failed write sends the user elsewhere: permission is asked once, in chat, when needed; (3) as simple as possible for users.

## Owner decisions (Phill, Inbox, 2026-12-06)

- Q1: one click (Allow, Deny) in the form, which names the notebook and its location. The terminal dialogs for the write grant and the read grant also switch to one click (no typed name); the read grant keeps its lifetimes list. ("I found it super tedious in the terminal too.")
- Permanent deletes keep the typed name, in both apps (it can't be undone; 5.6 decision kept).
- Q2: all six asks work in the desktop chat before 1.0: write grant, read grant, permanent-delete confirmation, file paths, new-notebook folder, and removing a permission (new).
- Q3: the plugin stays as it is; `onenote.mcpb` ships beside it (not wrapped), because the plugin's guard hook runs the exe from the plugin folder and the form didn't render through a plugin.
- Q4: fix every confirmed Fable finding in the redraft.
- Other harnesses (Phill, 2026-12-06): wanted, but backlogged; the docs must say explicitly which harnesses each feature was tested with.
- Before the redraft: test Skills over MCP (SEP-2640) in the desktop app and Claude Code with the probe (spike #239), since a server-served guide could make the desktop app one install.

## 1. Issue summary

Every permission the server asks for is an MCP elicitation dialog: the write grant (AD-6), the read grant for a password-protected section (AD-21), the one-call permanent-delete confirmation (AD-6), the acceptance of new file paths (AD-7 `PageWrite`) and the folder choice of `create_notebook` (AD-7 `Create`). These are the code's five `ElicitAsync` sites (`ElicitationGrantPrompt.cs`, four; `ElicitationNotebookLocationPrompt.cs`, one). Without elicitation each returns an error whose `userAction` names the terminal command (built by `GrantCli`), or `NotSupported`.

The Claude desktop app's normal chat doesn't declare elicitation. Seen in the probe (2026-12-05/06), from the server's own log of each client's `initialize`:

- A local `.mcpb` extension connects as two clients, each its own server process. `local-agent-mode-<name> 1.0.0` declares roots plus the `io.modelcontextprotocol/ui` extension (mime `text/html;profile=mcp-app`) and carries the model's tool calls. `claude-ai 0.1.0` declares the ui extension only and carries the form's calls. Protocol 2025-11-25. Neither declares elicitation.
- An MCP App form (a tool whose `_meta.ui.resourceUri` names an HTML resource) renders inline, twice so far. Its Allow button called an app-only tool (`visibility: ["app"]`) through `claude-ai`. The host hid that tool from the model ("announcing ... 3 tool(s)" for 4), its "App view tool list" refused, and Claude declined to call it.
- A Claude Code plugin uploaded in the desktop app brings its skill to a normal chat but doesn't start its `.mcp.json` server there; the Code tab starts it. A plugin whose `mcpServers` points at an `.mcpb` starts in a normal chat, but its form didn't render.
- Skills over MCP (SEP-2640), served by our C# SDK (`ModelContextProtocol.Extensions.Skills` 2.4.1): loaded in an interactive Claude Code session, not in the desktop chat (owner, 2026-12-06).

So a desktop-chat user today can read, but can't write without a terminal.

Goal 1, stated plainly: the desktop app still needs two installs, the `.mcpb` for the tools and the form, plus the plugin upload if the user wants the guide in chat. That is an Anthropic limit, raised in the issue draft. Both installs share one set of permissions (pending the spike's settings check), and Claude Code stays one install.

## 2. Impact analysis

- **Spine:** AD-6 (how a grant is created; "No tool can create a grant"; the permanent-delete confirmation; the plugin guard; Limits), AD-7 (step 1.3 and 1.4 outcomes without elicitation; `Create` folder choice and its automatic grant), AD-21 (the read-grant dialog, its outcomes, `once` grants), AD-10 (Prevents; a new shared file; "Only grant writers"), AD-14 (new tools and a settings member: a minor version), AD-15 (the server also serves the guide as a skill), AD-16 (the form's logic behind the test seam), AD-19 (purge removes the new file). AD-9 gains no new error code.
- **Epic "Docs site and desktop install":** entry 3 (#240) is unchanged in scope (the plugin isn't wrapped). Four entries are added (below). Entries 8 and 9 describe the form, and list exactly which apps each feature was tested in. Entry 2 (#239) hands its open questions on: settings location to the safety spike, large results and removal to the first form story's live check.
- **v1.0.0:** adds four entries before 1.0, and one backlog entry (other harnesses) after it.
- **Code:** Server gains MCP Apps and Skills (SDK 2.3.1 to 2.4.1, with `ModelContextProtocol.Extensions.Apps` and `.Skills`), one HTML resource, one model-visible tool and two app-only tools, each listed only on its connection role. Core gains an approvals store, an approval lifecycle and one-click grant dialogs. `GrantCli`'s text gains the form route. `SettingsStore` gains one optional member. The guard hook covers the new file.
- **No change** for a client that declares elicitation, apart from the one-click write and read dialogs the owner chose.
- **PRD:** none. **UX:** the form is new (sketch below); its words follow the dialogs.

## 3. Recommended approach

Direct adjustment: amend the spine, add four entries and one backlog entry, adjust three. Alternatives weighed:

- *Wait for Anthropic to add elicitation to local extensions:* no date, and the desktop chat is the simple install the site leads with. The issue goes to Anthropic anyway.
- *Only the write and read grants:* rejected by the owner (Q2: all six).

Effort: one spike and three stories, each with a live check. Risk: medium. It's a new client surface and a grant path that isn't elicitation, so a safety spike goes first.

## 4. Detailed change proposals

### 4.1 AD-6, How a grant is created

**Changed bullet** (elicitation, one click). Replace "in which the user types the notebook's name ... ("the name typed in the grant dialog didn't match this notebook"; Phill, 2026-11-12, 2.6 plan Q2)" with:

> - Through an MCP elicitation dialog that names the notebook, its location and what the write does, with Allow and Deny (Phill, Inbox, 2026-12-06, superseding the typed name of 2.6 plan Q2: "We already show the notebook name"). No text is typed. AD-7 step 1 raises the dialog itself when the client declares elicitation. If the user declines or cancels, the write returns `WriteNotGranted`, retryable, with `userAction` naming the CLI, as today. If the client can't show a dialog or a form, it returns `WriteNotGranted` with `userAction` naming the CLI. Time spent waiting on the dialog doesn't count against the pipeline deadline.

**New bullet**, after it:

> - Or through the **in-chat form**, when the client doesn't declare elicitation but the form route is on for it (Form route, below). The write returns `WriteNotGranted`, retryable, with a `permissionRequestId` and a `userAction` to call `request_permission` with it, wait for the user's answer, and retry the same call. `request_permission` creates no grant or approval (for `kind: revoke` it makes a request). Its result renders the form, which shows the same words as the dialog, with Allow and Deny. The form's answer goes to `answer_permission`, an app-only tool, which applies the approval lifecycle (below) and writes the grant exactly as the dialog would. The grant's `grantedVia` stays `elicitation`, so every released reader accepts it, and a new optional member `prompt: "form"` records the route (`SettingsStore` accepts it; older readers ignore unknown members, AD-10).

**Changed bullet.** "No tool can create a grant." becomes:

> - No tool the model can call creates a grant. `answer_permission` is app-only, refused on the connection that created the request, and refused where the form route is off.

**Changed bullet** (permanent delete). "Declined, cancelled, mismatched or no elicitation is `PermanentDeleteNotGranted`" becomes "Declined, cancelled or mismatched, in the dialog or the form, is `PermanentDeleteNotGranted`, retryable; a client with neither dialog nor form gets a `userAction` naming the CLI." The typed name stays for permanent deletes, in both (owner, 2026-12-06). The lasting permanent-delete grant stays CLI-only, so the model can never cause a lasting permission for a permanent delete. A desktop user confirms each permanent delete in the form instead and never needs the terminal.

**New: Form route.**

> - **Form route** (spike #239; Phill, Inbox, 2026-12-06). Two connection roles, each decided once, from the client's `initialize`:
>   - **Asker:** a client that declares the `io.modelcontextprotocol/ui` extension with `text/html;profile=mcp-app`, doesn't declare elicitation, and whose `clientInfo.name` is on the asker list (today `local-agent-mode-*`, the Claude desktop app's chat connection). It lists `request_permission` and nothing else of the form's.
>   - **Answerer:** a client whose `clientInfo.name` is on the answerer list (today `claude-ai`, the desktop app's form connection: seen) and which declares the ui extension. Only it lists and accepts `get_permission_request` and `answer_permission`, and only for a request made by another process.
>   - Everywhere else none of the three tools is listed, and the outcomes are today's. A host that runs the model and the form on one connection fails closed.
>   - `clientInfo.name` is self-declared, so the lists are a compatibility gate, not proof. Safety rests on the model's connection never being offered the answering tools. The spike checks that the form still works when they are never listed on the asker. Each list grows only after a live check, and the docs name the apps the form was tested in.
>
> | Tool | Visible to | Listed on | Does |
> |---|---|---|---|
> | `request_permission` | model | asker | renders the form for a pending request, or makes a revoke request |
> | `get_permission_request` | app only | answerer | returns the request's words for the form |
> | `answer_permission` | app only | answerer | applies the user's Allow or Deny |
> - **The form** is a static HTML resource with a strict content security policy and no inline script. It fetches the request's words from the server (`get_permission_request`, app-only) and sets every value with `textContent`, never as markup. Names pass through `DialogText.Shown` as today; a unit test feeds a name with markup.
> - **Approval lifecycle.**
>   - *A request records:*
>     - its ID, kind and tool, and the asking process's ID and start time;
>     - the target's key (notebook or section) and the words shown, names included as `DialogText.Shown` made them;
>     - for a delete, the object's ID and shown name;
>     - for files, the page ID and the canonical path set;
>     - for a folder, the OneDrive list offered, since the answer is an index into it (AD-7 line 303);
>     - whether the form has fetched it, and when it was made.
>
>     It expires 10 minutes after it is made and is single-use.
>   - *A request is made* by the failed call itself (write, read, delete, files, folder), or by `request_permission` with `kind: revoke`. Otherwise `request_permission` only renders the form for an existing request.
>   - *At answer time,* the answering process re-checks per kind. For a write, read, delete or files request, the notebook or section must still be open at the same key, and for a delete the object's name must still match. For a folder request, the folder checks run again and the offered OneDrive list must still hold. For a revoke, the entry must still exist at that key; the notebook needn't be open, since removing a stale grant is the main use. A COM failure there (OneNote not running, a modal dialog, a timeout) or `SettingsInvalid` refuses the answer. The form shows why, and the request stays pending until it expires.
>   - *A one-call approval* (delete, files, folder) and a form `once` read grant are valid for 5 minutes from the answer (`readGrants.onceMinutes` for `once`). They are consumed by the first call that matches:
>     - a delete: tool, object ID, and a re-read name equal to the one shown; otherwise refused, and asked again;
>     - files: page ID and the same canonical path set, so a re-serialised payload still matches;
>     - a folder: the same arguments; every folder check (AD-7 line 301) runs again, and a failing folder is `InvalidArgument`, with nothing created.
>   - *Retries and repeats.* A retry before any answer returns the same pending request; it never makes a second one. A second Allow returns "already answered". An answer after expiry is refused. At most 20 requests are pending; a new one past that drops the oldest.
>   - *If the form never opened:* when `request_permission` was called for a request and the form hasn't fetched it within 30 seconds, the next retry gets an error that still carries the request ID and adds the CLI `userAction` ("if no permission form appeared in the chat, …"). The request stays answerable until it expires, so a late form still works. A retry before `request_permission` was ever called just returns the pending request. A host that runs the server but doesn't render the form (as through a plugin, findings step 10) never leaves the user without a route.
>   - *Deny,* per kind:
>     - write: `WriteNotGranted`, retryable;
>     - read: `ReadNotGranted`, retryable;
>     - delete: `PermanentDeleteNotGranted`, retryable;
>     - files: `WriteNotGranted`, retryable, with today's declined `userAction`;
>     - folder: `Cancelled`, not retryable, as the dialog's decline (line 302);
>     - revoke: nothing changes.
>
>     A later retry makes a new request.
>   - *Lasting grants* (write; read with `hours` or `untilRevoked`) are written to `settings.json` at answer time.
> - **Removing a permission** (owner, Q2): `request_permission` also takes `kind: revoke` with a grant from `list_grants`. The form names it, and Allow removes it, as `grant --revoke` would.

**Changed bullet** (the plugin guard): add "and from writing the approvals store, or naming it in a shell command (AD-10)".

**Limits (added):**

> - The form route rests on the host hiding app-only tools from the model, and on the model and the form using different connections. Both were seen on one host and one version, and are re-checked before each host joins the list.
> - The approvals store grants access only in a process whose connection is an asker (Form route), and only for a request that process made: an approval is bound to the asking process's ID and start time. Every other process ignores its approvals, so a forged entry approves nothing there. A well-formed forged entry for the asker's own request would still work. On the desktop nothing guards the file (below), and the README says so. Every process does read its live form `once` windows for the fail-closed "landing on a granted key" refusals (lines 321, 336, 527, 986; 4.4b), so a rename in Claude Code can't land a section on a key the desktop app honours. In Claude Code the file is guarded like `settings.json`.
> - An elicitation hook can now accept a one-click dialog with no field to fill. That's already possible for any dialog, so the AD-6 Limits line on hooks is extended to say so.
> - A form revoke on a `settings.json` with duplicate keys is refused (`SettingsInvalid`); the CLI revoke still runs there (line 179) and stays the way out, in a terminal.
> - The desktop app runs no plugin hook. Nothing there guards `settings.json`, the journal or the approvals store from another extension that can write files; the README says so.
> - Uninstalling (`uninstall --purge`) stays a terminal step. It isn't a failed write, and the docs say so.

### 4.2 AD-7

- Step 1.3 and 1.4 outcomes, and `PageWrite` new file paths: "A client without elicitation: `WriteNotGranted` with `retryable: false` ..." becomes:

  > A client without elicitation where the form route is on: `WriteNotGranted`, retryable, with a `permissionRequestId`; the form lists each canonical path. With neither: as today, `retryable: false` with the inline `one:Data` or insert-it-yourself `userAction` (story 2.13).

- `Create` folder choice (line 302): "A client without elicitation gets `NotSupported`" becomes:

  > A client without elicitation where the form route is on gets `WriteNotGranted`, retryable, with a `permissionRequestId`. The form offers the same choice as the dialog: a local folder (prefilled the same way) or one of the OneDrive folders offered. The retry, with the same arguments, creates in the chosen place, and every folder check runs again on it. A folder chosen in the form counts as "the user chose the location", so the local automatic grant applies on AD-7's three conditions (Phill, 2026-11-13). With neither dialog nor form, `NotSupported` as today.

### 4.3 AD-21

- Line 948, the dialog: replace "and asks the user to type the section's name; the field's hint shows the name, so it can be copied" with "with Allow and Deny (Phill, Inbox, 2026-12-06)". The lifetimes list stays as written.
- Line 949, the answer check: replace with:

  > **The answer check:** the lifetime field gets a new name on every request, and the server reads it only from the field it named in that request. A lifetime that isn't one of the offered options grants `once`, never more. Accept with no lifetime grants `once`.

- Line 950, outcomes: "a decline, a cancel, a mismatch, or a client without elicitation" becomes "a decline or a cancel returns `ReadNotGranted`, retryable, with `userAction` naming the CLI, as today. A client without elicitation where the form route is on gets `ReadNotGranted`, retryable, with a `permissionRequestId` (AD-6 Form route); the form offers the same lifetimes. With neither: `userAction` naming the CLI."
- Line 943, `once`: append "A `once` grant made through the form is kept in the approvals store (AD-10) with its window, because the process that answered isn't the one that reads. Only an asker process honours it for access; every process reads it for the landing refusals (AD-6 Limits). It can't be revoked."
- Line 952: "`once` grants are never stored" becomes "`once` grants made by the dialog are never stored; `list_grants`, in every process, also lists live form `once` grants from the approvals store, marked `prompt: form`, with the note that they apply in the desktop chat only."
- Line 953: "No tool can create a read grant" becomes "No tool the model can call creates a read grant (AD-6 Form route)".

### 4.4 AD-10

- Prevents: "(AD-21's in-memory `once` grant is the one exception ...)" becomes "(AD-21's `once` grant made by a dialog is the one exception: it holds only in the process that asked)".
- "Only grant writers (elicitation, CLI, the `Create` auto-grant, `grant --revoke`)" becomes "Only grant writers (the dialog, the form's `answer_permission`, the CLI, the `Create` auto-grant, `grant --revoke` and the form's revoke)".
- **New bullet**, the approvals store:

  > `%LOCALAPPDATA%\OneNoteMcp\approvals.json`: the form route's pending requests and one-call approvals. Owned by one Core type, read and written under `Local\OneNoteMcp.Settings` with the same read-modify-write as `settings.json`. Expired entries are dropped on every write. It holds kinds, keys, names and paths, never page content. Only an asker process reads it for access; every process reads its live `once` windows for the landing refusals and for `list_grants`.

- `settings.json` grant entries gain an optional `prompt` member (`"form"`); `schemaVersion` stays 1, because released readers ignore unknown members (story 1.20 test).

### 4.4b Other spine lines

- AD-6 line 179: after "`grant --revoke` removes a grant." add "So does the form's revoke, where the form route is on (Form route)."
- AD-10 line 639: "only `grant --revoke` removes one" becomes "only `grant --revoke` or the form's revoke removes one".
- AD-21 line 945: "stored until `grant --revoke`" becomes "stored until revoked, by the CLI or the form".
- The landing refusals, AD-7 lines 321 and 336 and AD-21 line 986: each "live `once` window" includes the approvals store's live form windows, in every process (AD-6 Limits).
- AD-7 line 527: "a `SectionKey` holding a read grant" becomes "a `SectionKey` holding a read grant, or a live form `once` window in the approvals store".
- AD-21 line 976 (journal entries listed under a read grant) is access: it honours form `once` windows in asker processes only.

### 4.4c AD-9, AD-14 and Stack

- AD-9: no new code. The envelope's error gains an optional `permissionRequestId`. Outcomes that change, only where the form route is on:
  - `create_notebook` without elicitation: `NotSupported` becomes `WriteNotGranted`, retryable;
  - new file paths: `retryable: false` becomes retryable;
  - read, write and permanent-delete refusals carry a `permissionRequestId`.
- AD-14: a minor version (the next minor after the current release).
  - New tools: `request_permission`, plus the two app-only tools, listed per connection role.
  - New optional members: `permissionRequestId` in errors, `prompt` on `list_grants` rows.
  - The tool-list snapshot test (line 740) gains one snapshot per role: elicitation client, asker, answerer, neither.
- Stack (line 1068): `ModelContextProtocol` 2.3.1 becomes 2.4.1. Add `ModelContextProtocol.Extensions.Apps` and `ModelContextProtocol.Extensions.Skills` 2.4.1; their `MCPEXP` experimental diagnostics are suppressed by name in the Server project only.

### 4.5 AD-15, AD-16 and AD-19

- AD-15: unchanged packaging (owner, Q3). The plugin keeps its own exe and `.mcp.json` server `desktop`, and `onenote.mcpb` ships beside it (entry 3, #240).
- AD-15, **new bullet**:

  > The server also serves the guide as an MCP skill (SEP-2640, `ModelContextProtocol.Extensions.Skills`), so a Claude Code user who adds the server without the plugin gets it. The plugin sets `ONENOTE_MCP_PLUGIN=1` in its server's environment, and with it the server doesn't serve the skill, so the guide never shows twice. The server's `instructions` carry the guide's few must-know rules for clients that load neither, such as the desktop chat. Whether the desktop app uses them is a live-check item.

- AD-16: the form route's decisions (route on or off, lifecycle, connection check) live in Core behind the test seam and are unit-tested with fake connections.
- AD-19: `uninstall --purge` also removes `approvals.json`.

### 4.6 What the user sees (sketch)

```
┌ OneNote ─────────────────────────────────────────────┐
│ Allow Claude to change the notebook "Trip plans"?    │
│ C:\Users\…\Documents\OneNote Notebooks\Trip plans    │
│ Claude asked to: add a page to section "Ideas".      │
│ This lasts until you remove it.                      │
│                                      [Deny] [Allow]  │
└──────────────────────────────────────────────────────┘
Allowed. Claude will carry on.
```

The other forms use the same frame, with these words:

- **Read:** "Allow Claude to read the password-protected section "Budget" in "Trip plans"?" Then a list: "Just now (5 minutes)", "For 1 hour", "For 8 hours", "For 24 hours", "For 7 days", "Until you remove it". Then [Deny] [Allow].
- **Permanent delete:** "Delete the page "Old notes" in "Trip plans" for good? This can't be undone. Type the page's name to confirm." Then a text box and [Cancel] [Delete for good].
- **Files:** "Let Claude attach these files to the page "Receipts"?" Then each full path on its own line, and [Deny] [Allow].
- **New notebook:** "Where should Claude create the notebook "Recipes"?" Then a folder box prefilled with the default, the OneDrive folders as choices, and [Cancel] [Create here].
- **Remove a permission:** "Stop Claude changing the notebook "Trip plans"?" Then [Keep it] [Remove].

After the answer, the form tells the model through the host (`ui/update-model-context` or `ui/message`, both in the host's capabilities), so the user doesn't have to type "done". This is a live-check item.

### 4.7 Tickets

- **Entry 3 (#240):** unchanged.
- **New, after entry 3: spike "Prove the in-chat form is safe".** Before any build, in the desktop app and in Claude Code, it checks:
  - the form works with the answering tools listed only on the answerer, and the asker can't call them;
  - the content security policy holds against a hostile name;
  - a forged store entry approves nothing in a non-asker process, or for another process's request;
  - a never-fetched request falls back;
  - the host tells the model after the answer;
  - whether the desktop chat uses the server's `instructions`;
  - whether Claude Code shows a field-less elicitation as plain Allow and Deny;
  - whether the desktop app adds its own "approve this tool" click before `request_permission`;
  - **where the desktop app's server keeps `settings.json`** (one file listing after a grant), which "a grant made in one app works in the other" rests on.

  If the answering tools can't be kept off the asker, or the settings file is redirected, the spike stops and the owner decides before any story starts. hitl.
- **New story: "Permission form in the desktop chat: write and read grants".** SDK 2.4.1 and MCP Apps; the form route; the approvals store; `request_permission`, `answer_permission` and `get_permission_request`; the one-click write and read dialogs in Claude Code too; the `prompt` member; the guard hook. Live check in both apps, including #239's open questions on large results and removal. hitl.
- **New story: "The form for deletes, file paths, new notebooks and removing a permission".** The three one-call kinds, revoke, and every `GrantCli` message routed to the form where it's on. hitl.
- **New story: "The server serves the guide as a skill".** Skills package, `ONENOTE_MCP_PLUGIN`, server `instructions`, and the guide's text for the form flow (same text in the plugin and the server). Live check in Claude Code with and without the plugin. hitl.
- **Backlog: "Work in other MCP apps".** Other harnesses, after 1.0 (owner, 2026-12-06).
- Entries 8 and 9 come after the new stories and list the apps each feature was tested in. Entry 10's `after` gains the new entries. Entry 2 (#239): its open questions move to the first new story; the owner marks it done or dropped.

## 5. Implementation handoff

Scope: moderate (a spine amendment plus backlog changes). After the owner approves this proposal, the main session applies the spine text; `bmad-ticket` applies the ticket changes once the owner picks them, with nothing on GitHub before that. Each entry is built with `bmad-build`.

Success means all of these hold:

- In the desktop chat, with only `onenote.mcpb` installed, a write to an ungranted test notebook asks once in the chat with one click, writes after Allow, and never mentions a terminal. The same holds for the other five asks.
- Claude Code's dialogs are one click (typed name kept for permanent deletes) and otherwise unchanged.
- A grant made in one app works in the other on the same PC.
- The docs name the apps each feature was tested in.
