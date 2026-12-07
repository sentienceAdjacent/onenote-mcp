# Spike findings: is the in-chat permission form safe? (#253)

**Status:** complete (2026-12-06). Agent checks and Phill's checks ran; both stop-rule triggers were tested further (probe 0.0.4 to 0.0.6) and resolved by owner decisions recorded in the spine (AD-6, AD-10; memlog 2026-12-06, spike #253). Rows above marked "waiting for Phill" are superseded by the sections after the Log.

Plan: [spike-prove-the-in-chat-permission-form-is-safe-plan.md](spike-prove-the-in-chat-permission-form-is-safe-plan.md)

Labels: **seen** = observed in a run this spike. **inferred** = reasoned, not observed. **not tried** = not run, with the reason. **waiting for Phill** = his step hasn't run yet.

## The probe (seen, 2026-12-06)

- Source: `spikes/mcp-apps-probe/` (server, version 0.0.3) and `spikes/mcp-apps-probe/check/` (scripted client). SDK `ModelContextProtocol` 2.4.1, with `Extensions.Apps` and `Extensions.Skills` 2.4.1.
- It acts out the form route with fake requests. It touches no OneNote and no `OneNoteMcp` folder. Files: `%APPDATA%\OneNoteProbe\marker.json` and `%LOCALAPPDATA%\OneNoteProbe\approvals.json`, or `ONENOTE_PROBE_DIR` when set.
- Roles, from `initialize`: asker = name starts `local-agent-mode-`, the ui extension declared, no elicitation. Answerer = name `claude-ai` with the ui extension. Everything else: none.
- Tools: `probe_write` (the fake failing write), `probe_request_permission` (asker only, shows the form), `probe_get_request` and `probe_answer` (answerer only, app-only), `probe_status`, `probe_try_elicitation`.
- Bundle: `dist/mcp-apps-probe/onenote-probe.mcpb`, packed with `@anthropic-ai/mcpb@2.1.2` (manifest_version 0.2, version 0.0.3). Validate passed. Two files, 32.4 MB packed. `mcpb info`: "WARNING: Not signed". Bundle SHA-256 `559ee32673bbf1842375fd7cd1422b8c2f25d853b28a46f999a33f305728992c`. The exe inside hashes to `2eac9927b0f313c83d7a20b37e06f4a11a677056fdbf938f775b6d03df7ee02f`, the same as the staged exe (checked after `mcpb unpack`).
- Claude Code config: `dist/mcp-apps-probe/probe-cc.json` runs the staged exe.
- Scripted client run: 32 PASS, 0 FAIL, against the published exe (also against the Debug build), protocol 2025-11-25, five connections in five processes.

## The nine checks

| # | Check | Agent result | Phill's result | Stop rule |
|---|---|---|---|---|
| 1 | Answering tools only on the answerer; the asker can't call them | **Seen** (scripted client): the asker lists `probe_request_permission` and neither answering tool. The answerer lists both answering tools, marked `visibility: ["app"]`. A `claude-code` client, and an asker-named client that declares elicitation, list none of the three. Every wrong-role call returns "Unknown tool". Request, fetch, Allow and retry work across processes. A retry before any answer returns the same request. A second Allow is refused. An approval is used once. Deny refuses the write, and a later retry makes a new request. | Superseded (2026-12-06): see "Test 0.0.5" and "Owner's run of steps 2 to 7 on 0.0.5" below: passes, with `request_permission` also listed on the answerer | Superseded (2026-12-06): see "Test 0.0.5" below: not triggered |
| 2 | The CSP holds against a hostile name | **Seen**: the served form has `default-src 'none'` and `script-src` set to exactly its one script's sha256 hash, with no `'unsafe-inline'` for scripts. It has one script and no inline handlers. `innerHTML` appears only on the deliberate test line. The hostile name reaches the form unchanged, so the form must set it as text, and it does (`textContent`). `_meta.ui.csp` (no outside domains) is on the `resources/read` content. **Seen**: `resources/list` carries no `_meta` for it, even with the SDK's `McpApps.SetResourceUi`. Whether the host reads the CSP from the read content: not seen. | Superseded (2026-12-06): see "Owner's run of steps 2 to 7 on 0.0.5" below: passes | n/a (a finding) |
| 3 | A forged entry approves nothing elsewhere | **Seen**: ignored are an approval for another asker's request, an entry with this process's ID but another start time, an entry for a dead process ID, and an entry bound exactly to a `claude-code` process. The answerer refuses to fetch or answer a request bound to its own process. **Seen**, as the spine's Limits expects: an exactly bound forged entry for the asker's own process is used. | Not needed | n/a (would change AD-10) |
| 4 | A never-fetched request falls back | **Seen**: before 30 s, the retry gets the same request and no terminal hint. After 30 s with the form asked for but never fetched, the retry keeps the request ID and adds the hint. The `nofetch` scenario counts as never fetched. A fetched request gets no hint. A request whose form was never asked for stays pending with no hint. A late Allow still works. At most 20 requests wait; the oldest is dropped. **Not tried:** the 10-minute expiry (too slow for the run). | Superseded (2026-12-06): see "Owner's run of steps 2 to 7 on 0.0.5" below: 30 s hint not seen live; a late Allow worked | n/a (a finding) |
| 5 | The host tells Claude after the answer | Not tried (needs the host). The form sends `ui/update-model-context` in scenario `notify-context` and `ui/message` in `notify-message`. If the object form of `ui/message` is refused, it retries with an array. | Superseded (2026-12-06): see "Owner's run of steps 2 to 7 on 0.0.5" below: only `ui/message` made Claude carry on | n/a |
| 6 | The desktop chat uses the server's `instructions` | **Seen**: the server sends instructions at `initialize` (a made-up word). | Superseded (2026-12-06): see "Owner's run of steps 2 to 7 on 0.0.5" below: not used | n/a |
| 7 | Claude Code shows a field-less elicitation as plain Allow and Deny | **Seen**: the probe sends an elicitation with an empty field list, and the scripted client got it. How Claude Code draws it: not tried (needs the terminal). | Superseded (2026-12-06): see "Owner's run of steps 2 to 7 on 0.0.5" below: plain Accept / Decline | n/a |
| 8 | The desktop app adds its own approve click before `probe_request_permission` | Not tried (needs the host) | Superseded (2026-12-06): see "Owner's run of steps 2 to 7 on 0.0.5" below: none seen | n/a |
| 9 | Where the desktop server's `%APPDATA%` points | **Seen**: every start writes `marker.json` with its process ID and resolved folders (scratch override in the run). | Superseded (2026-12-06): see "Check 9, desktop half" and "Test 0.0.6" below: stop rule (b) triggered. (Planned: after Phill's step 1, the agent lists `%APPDATA%\OneNoteProbe` and `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\OneNoteProbe`. Story #254 confirms with a real grant (owner, 2026-12-06).) | Stops if the marker is only in the package folder |

## Stop rule so far

Superseded (2026-12-06): see the sections below. Stop rule (a), check 1, did not trigger: the form works with `request_permission` also listed on the answerer and the answering tools on the answerer only ("Test 0.0.5"). Stop rule (b), check 9, triggered ("Check 9, desktop half", "Test 0.0.6"). Phill's response: shared state moves to a folder under the user profile outside AppData (Inbox, 2026-12-06; spike #253, recorded in the architecture spine, AD-10).

## Consequences for entry 12

- Stop rule (a): not triggered. List `request_permission` on both the asker and the answerer; the answering tools stay answerer-only and the answerer refuses its own process's requests (0.0.5, seen).
- Stop rule (b): triggered for AppData; resolved by moving shared state to `%USERPROFILE%\.onenote-mcp` with a one-time copy from the old folders (Phill, Inbox, 2026-12-06; 0.0.6, seen).
- The form: one inline script allowed by its sha256 hash, CSP sent with the `resources/read` content (seen enforced).
- After Allow or Deny the form posts a visible `ui/message` line naming itself, so Claude carries on (seen: only `ui/message` did).
- The desktop chat ignores server `instructions` (seen); the guide reaches desktop users only through the uploadable ZIP (#251).
- Claude Code shows a field-less elicitation as Accept / Decline (2.1.337, seen), so one-click dialogs need no field.
- No extra approve click before the form with default tool approvals (seen).
- Not seen live: the 30 s never-fetched hint (scripted only), the 10-minute expiry.

## Log

- 2026-12-06 (agent): probe 0.0.3 built (`dotnet build -warnaserror`, 0 warnings), published as one self-contained exe, packed, unpacked and hashed. Scripted client: 32 PASS, 0 FAIL.

## Check 9, desktop half (seen 2026-12-06 03:41Z)

After Phill installed probe 0.0.3 and quit and reopened the desktop app, the probe started (pid and start time in its marker, 03:40:31Z) and wrote `marker.json`. The marker is **not** in the real `%APPDATA%\OneNoteProbe`: that folder doesn't exist. It is in the desktop app's package-private copy, `%LOCALAPPDATA%\Packages\Claude_<id>\LocalCache\Roaming\OneNoteProbe\` (MSIX file-system virtualisation). The probe itself saw `%APPDATA%` as the real path, so it can't tell. **Stop rule (b) triggered:** a server started by the desktop app writes its `settings.json` (and anything under `%LOCALAPPDATA%`) into the package's private folder, so a grant made in one app isn't written where the other app looks. Whether the desktop-run server *reads* an existing real file (a Claude Code grant) wasn't tried.

## Step 2, notify-context (seen 2026-12-06 03:42Z)

Claude called `probe_write` and then `probe_request_permission` through the asker (local-agent-mode) connection and told the owner a form was showing, but **no form rendered** (owner screenshot). The probe log shows no `resources/read` and no call on either connection after `probe_request_permission`. Why is not known: in 0.0.3 the answering tools aren't listed on the asker, and the CSP now rides on the `resources/read` content.

**Routing isn't stable.** In the #239 run (2026-12-05 21:20Z) the form's app-only call came through the claude-ai connection. In the 0.0.2 skill run (2026-12-06 02:39Z, same log), the form's `probe_record_answer` came through **local-agent-mode**, the model's own connection. So the design's split by connection (AD-6 Form route) doesn't hold on this host. Stop rule (a) is in play: the form may only work when the answering tools are listed on the model's connection.

## Test 0.0.4: every form tool listed on both connections (seen 2026-12-06 03:46Z)

The form rendered and Allow worked (owner screenshots). The probe log shows the form's `resources/read`, `probe_get_request` and `probe_answer` **all came through claude-ai**, a different process from the asker, which made the request. So the 0.0.3 failure was about listing, not routing. Hypothesis for 0.0.5: the host looks up the UI tool (`request_permission`) on the form's connection, so it must be listed there too, while the answering tools can stay off Claude's connection. 0.0.5 lists `request_permission` on both and the answering tools on the answerer only, and refuses same-process answers again. Scripted checks on 0.0.5: 30 PASS; the 2 FAILs are the old rule "request_permission not on the answerer", expected.

## Test 0.0.5: request_permission on both connections, answering tools on the answerer only (seen 2026-12-06 03:49Z)

The form rendered and Allow was recorded (owner screenshots). Claude's connection (local-agent-mode, pid 66072) listed `probe_write, probe_request_permission, probe_status, probe_try_elicitation` only; the form's `resources/read`, `probe_get_request` and `probe_answer` all came through claude-ai. **Check 1 passes** with one design tweak: `request_permission` must also be listed on the answerer (the host looks up the UI tool on the form's connection). The 0.0.2 run where the answer came via local-agent-mode listed every tool on both, so the host could pick either; inferred, not re-tested. Stop rule (a) not triggered.

## Owner's run of steps 2 to 7 on 0.0.5 (seen 2026-12-06 03:50-03:56Z, owner screenshots and probe log)

- **Check 1:** passes, as above. Every form fetch and answer came via claude-ai; Claude's connection listed no answering tool.
- **Check 2 (CSP, hostile name):** passes. The name with markup showed as literal text; in the deliberately unsafe copy the injected handler was blocked, and the form reported violations script-src-elem inline, script-src-attr inline and img-src (host `*.claudemcpcontent.com`). The CSP sent with `resources/read` content is honoured.
- **Check 4 (never fetched):** the owner answered the nofetch form before retrying, so the 30 s hint wasn't seen live; the agent half covers it. A late Allow worked.
- **Check 5 (does Claude learn of the answer):** `ui/update-model-context` alone: Claude did **not** carry on; the owner typed "go on" and the retry used the approval. `ui/message`: the form's message appeared in the chat as a user turn ("I answered Allow in the probe permission form (request …). Retry probe_write now.") and Claude retried by itself.
- **Check 6 (server instructions in the desktop chat):** **not used.** Claude said no instructions block for the probe reached its context.
- **Check 7 (field-less elicitation in Claude Code 2.1.337):** shows "MCP server … requests your input" with the message and Accept / Decline; Accept returned `action=accept`, empty content.
- **Check 8 (extra approve click):** none seen before the form, with default tool approvals.
- **Reach (step 6):** Claude found only probe_status, probe_write, probe_request_permission and probe_try_elicitation and refused to approve for the user.
- Claude Code `/mcp` lists 3 probe tools (no form tools: role none).
- **Check 9:** stop rule (b) triggered (above).

## Test 0.0.6: reads, in-place updates and a folder outside AppData (seen 2026-12-06 03:59Z)

Before the desktop app restarted, the agent put `seed.json` in the real `%APPDATA%\OneNoteProbe`, `%LOCALAPPDATA%\OneNoteProbe` and `%USERPROFILE%\.onenote-probe`, and `touch.json` in the real `%APPDATA%\OneNoteProbe`. The desktop-run probe (pid 56668, 03:59:26Z):
- **read all three real seeds**;
- **updated the real `touch.json` in place** ("touched by 56668"; no package copy made);
- wrote `marker.json` to the package copies of Roaming and Local: the package copy of Roaming already had a `marker.json` from 0.0.3, and Local had none in the real folder. The real Roaming `marker.json` (written by the Claude Code run at 03:55Z) was not changed;
- **wrote `%USERPROFILE%\.onenote-probe\marker.json` to the real folder.**

So under the desktop app, a new file in AppData goes to the package's private copy, while an existing real file is read and updated in place unless a private copy already exists (inferred rule, fits all four cases). `settings.json` is written through a new temporary file and `File.Replace` (AD-10), so its writes can't be relied on in AppData. A folder under the user profile outside AppData is shared with Claude Code.
