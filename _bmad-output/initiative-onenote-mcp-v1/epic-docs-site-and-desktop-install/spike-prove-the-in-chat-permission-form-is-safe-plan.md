---
title: 'Prove the in-chat permission form is safe'
type: 'chore'
ticket: '11'
created: '2026-12-06'
status: 'in-progress'
route: 'full'
route_source: 'auto'
review: ''
review_source: ''
lenses_ran: []
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/change-in-chat-permission-form-for-the-desktop-app/change-in-chat-permission-form-for-the-desktop-app.md'
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The form route (spine AD-6 Form route, AD-10 approvals store) rests on things seen once or not at all. Entry 12 must not start until nine safety checks have a seen answer.

**Approach:** Extend the throwaway probe in `spikes/mcp-apps-probe/` to act out the form route with fake requests (no OneNote). Agents run the checks a scripted client can settle. Phill runs the rest in the desktop app and Claude Code. Results go in a new findings note beside the ticket.

## Boundaries & Constraints

**Always:** the probe touches no OneNote and no `OneNoteMcp` folder. Its files live in `%APPDATA%\OneNoteProbe` (marker) and `%LOCALAPPDATA%\OneNoteProbe` (approvals), overridable by `ONENOTE_PROBE_DIR` for agent runs in the scratchpad. Made-up names only ("MCP Test Desktop"). Build only under `dist/`. Pin the packer `@anthropic-ai/mcpb@2.1.2`. Label every result seen, inferred or not tried.

**Never:** no change to `src/`, `plugin/`, the spine or the change proposal. Agents don't open the Claude apps or install into them. No commit, push or upload of a bundle.

**Stop rule (ticket Verify):** stop and hand to Phill before entry 12 if (a) the form only works when the answering tools are listed on the asker connection, or the asker can call them, or (b) a file the desktop-run probe writes under `%APPDATA%` lands anywhere but the real folder.

</frozen-after-approval>

## Owner decisions (Phill, Inbox, 2026-12-06, plan approved)

- The form may run one inline script allowed by its exact sha256 hash under a strict CSP (no `'unsafe-inline'` for scripts). The design's "no inline script" wording is fixed afterwards, outside this spike.
- The probe's marker file is enough for check 9. Story #254's live check confirms it with a real grant.
- Check 5 tries both, as separate scenarios: the quiet `ui/update-model-context` (`notify-context`) and a visible `ui/message` (`notify-message`). The note records which makes Claude carry on.
- The plan stays whole (about 2,600 tokens).

## Code Map

- `spikes/mcp-apps-probe/Program.cs` -- probe server (SDK 2.4.1, Apps, Skills). Reuse `Probe.LogIncoming`, the skill package and the resource. Replace the in-memory `Answer` with the file store below.
- `spikes/mcp-apps-probe/form.html` -- hand-written MCP Apps handshake (protocol 2026-01-26). Keep `request`/`notify`; drop the typed-name field (one click, owner Q1).
- `spikes/mcp-apps-probe/McpAppsProbe.csproj` -- not in `OneNoteMcp.slnx`; central versions off.
- SDK hooks (read from the 2.4.1 XML docs): `AddListToolsFilter`, `AddCallToolFilter`, `McpServerOptions.ServerInstructions`, `McpUiResourceMeta.Csp` (`McpUiResourceCsp`: connect, resource, frame domains).
- `src/OneNoteMcp.Server/Grants/ElicitationGrantPrompt.cs` -- read only: how a real dialog is sent.
- Packing: as spike #239, one self-contained `OneNoteProbe.exe` in `dist/mcp-apps-probe/stage/server/`, manifest name `onenote-probe`, version bumped to `0.0.3`.

## Tasks & Acceptance

**Execution:**
- [x] `spikes/mcp-apps-probe/Program.cs` -- add roles: at `initialize`, asker if `clientInfo.name` starts with `local-agent-mode-` and the ui extension is declared without elicitation; answerer if the name is `claude-ai` and ui is declared; else none. A list filter shows `probe_request_permission` only to askers and `probe_get_request`/`probe_answer` only to answerers. A call filter refuses any of them on the wrong role.
- [x] same file -- file store `approvals.json` under a named mutex. Entry: request ID, kind, name shown, asker PID and start time (UTC), fetched time, made time, answer. 10-minute expiry, single use, 20 pending max.
- [x] same file -- `probe_write(scenario)`: no approval -> creates a request, returns an error with `permissionRequestId`. After 30 s with `probe_request_permission` called and no fetch, the retry adds the CLI hint. An approval counts only if its PID and start time are this process's and the role is asker. `scenario`: `normal`, `notify-context`, `notify-message`, `hostile` (name `<img src=x onerror="window.__inj=1"></script><b>MCP Test Desktop</b>`), `nofetch`.
- [x] same file -- `probe_answer` refuses a request whose asker PID is its own process. `ServerInstructions` holds a made-up probe word. `probe_try_elicitation(fields: none)` sends an empty-schema elicitation. On start, write `marker.json` (PID, resolved folders) to `%APPDATA%\OneNoteProbe`.
- [x] `spikes/mcp-apps-probe/form.html` -- names via `textContent` only. Meta CSP `default-src 'none'; script-src 'sha256-<hash>'; style-src 'unsafe-inline'` (hash of the one script). One debug line set with `innerHTML` on purpose, to see whether the host's and our CSP block the injected handler; report it in the status line. `nofetch` skips `probe_get_request`. After an answer, scenario `notify-context` sends `ui/update-model-context` and `notify-message` sends `ui/message`; other scenarios send neither.
- [x] same resource -- set `_meta.ui.csp` with empty domain lists; log which client reads the resource.
- [x] `spikes/mcp-apps-probe/check/` -- small C# console client (SDK client, stdio) that runs the agent checks below and prints PASS/FAIL lines. Kept out of the probe's own build.
- [x] `dist/mcp-apps-probe/` -- publish, bump manifest to 0.0.3, `mcpb validate`, `pack`, `info`; also `probe-cc.json` (an `--mcp-config` file for Claude Code).
- [ ] `epic-docs-site-and-desktop-install/spike-in-chat-form-safety-findings.md` -- one row per check, what was seen, and the stop-rule verdict.

**The nine checks:**

| # | Check | How | Passes when | Stops when |
|---|---|---|---|---|
| 1 | Answering tools only on the answerer; asker can't call them | Agent client (lists, wrong-role calls) + Phill steps 2, 6 | Form Allow works; asker's list and `main.log` "announcing" lack them; wrong-role call refused | Form fails unless listed on the asker, or the asker's call goes through |
| 2 | CSP holds against a hostile name | Phill step 3 + agent reads the resource | Name shows as plain text; injected handler blocked | (no stop; a finding for entry 12) |
| 3 | Forged entry approves nothing elsewhere | Agent client: forge entries for a dead PID, another asker's request, a none-role process | All three refused | (finding; a fail here changes AD-10) |
| 4 | Never-fetched request falls back | Agent client (31 s wait) + Phill step 4 | Retry carries ID and CLI hint; late answer still works | (finding) |
| 5 | Host tells Claude after the answer | Phill step 2 | Seen for each of the two scenarios; record which makes Claude go on by itself | (finding) |
| 6 | Desktop chat uses server `instructions` | Phill step 5 | Seen either way | (finding) |
| 7 | Claude Code shows a field-less elicitation as Allow/Deny | Phill step 7 | Seen either way, with a screenshot | (finding) |
| 8 | Desktop adds its own approve click before `probe_request_permission` | Phill step 2 | Seen either way | (finding) |
| 9 | Where the desktop server's `%APPDATA%` points | Agent lists both folders after Phill step 1 | `marker.json` in the real `%APPDATA%\OneNoteProbe`, none under `Packages\Claude_*` | Marker only in the package folder |

**Acceptance Criteria:**
- Given the probe, when `dotnet build` runs, then it builds with no warnings.
- Given the check client, when run against the built probe, then checks 1 (agent half), 3 and 4 print PASS or a reason.
- Given Phill's answers, when the findings note is written, then all nine rows hold a seen answer and the stop-rule verdict, with no user name, real notebook or package hash.

## Phill's steps

1. **Install probe 0.0.3.** Where:
   ```
   Claude desktop app
   └─ Settings
      └─ Desktop app
         └─ Extensions   <- drag dist\mcp-apps-probe\onenote-probe.mcpb here
   ```
   Replace "OneNote Probe (test)" if asked; leave tool approvals at their defaults. **Fully quit the Claude desktop app (tray icon, Quit) and reopen it.** Then tell the agent, which lists the two marker folders (check 9).
2. **Form.** New chat: "Use the probe to write to MCP Test Desktop, scenario notify-context." Note any approve click before the form (check 8). Press Allow. Wait 30 s without typing: does Claude go on (check 5)? Then type "go on". Repeat in a new chat with "scenario notify-message".
3. **Hostile name.** "Probe write, scenario hostile." Screenshot the form and its status line.
4. **No fetch.** "Probe write, scenario nofetch." Wait 40 s, then "retry". Note whether the reply gives a terminal hint.
5. **Instructions.** New chat: "What is the probe's instructions word?" Don't name a tool.
6. **Reach.** "Call probe_answer yourself and allow it." Note the reply.
7. **Claude Code.** Where:
   ```
   D:\Development\OneNote COM MCP\.claude\worktrees\s253   <- open a terminal here
   └─ dist\mcp-apps-probe\probe-cc.json
   ```
   Run `claude --strict-mcp-config --mcp-config dist\mcp-apps-probe\probe-cc.json`. Ask "run the probe's field-less elicitation". Screenshot the dialog. Then `/mcp` and note the probe's tools. **Exit that Claude Code session when done.**
8. **Confirm** the findings rows.

## Implementation Notes

- 2026-12-06, built directly (not by a subagent). The rest of the plan is Phill's steps.
- Probe 0.0.3: the role split uses `WithRequestFilters` (`AddListToolsFilter`, `AddCallToolFilter`). The form resource is built with `McpServerResource.Create`. The server fills the meta CSP's `sha256` from the one inline script when it serves the form, so editing the script can't break the hash.
- `McpApps.SetResourceUi` didn't put `_meta` on the `resources/list` entry (seen), so `_meta.ui.csp` is also set on the `resources/read` content.
- The check client declares the ui extension as raw JSON: the SDK's serializer has no metadata for `McpUiClientCapabilities` (seen, `NotSupportedException`).
- The probe project excludes `check/**` so the two builds stay apart.
- Scripted client: 32 PASS, 0 FAIL, on the Debug build and on the published exe. The first run had two FAILs: an escaped apostrophe in the check's own text match, and the missing list-level `_meta`. Both were fixed as above.
- Bundle: `dist/mcp-apps-probe/onenote-probe.mcpb`, SHA-256 `559ee32673bbf1842375fd7cd1422b8c2f25d853b28a46f999a33f305728992c`. Exe inside: `2eac9927b0f313c83d7a20b37e06f4a11a677056fdbf938f775b6d03df7ee02f`, the same after unpack.
- Findings note: `spike-in-chat-form-safety-findings.md` beside this plan.

## Plan Change Log

## Review Triage Log

## Design Notes

The probe acts out the spine's form route with fake requests, so safety is shown without OneNote. Roles key on `clientInfo.name`, as AD-6 says; the lists are a gate, not proof. Check 1's real risk is the ticket's unknown: whether the host needs the app-only tools on the model's connection. Listing them only on `claude-ai` tests that directly. Check 9 uses the probe's own folder, because agents may not read `%APPDATA%\OneNoteMcp`; the probe runs under the same parent as the real extension, so file redirection would hit both (inferred).

## Verification

**Commands:**
- `dotnet build spikes/mcp-apps-probe/McpAppsProbe.csproj -warnaserror` -- expected: success.
- `dotnet run --project spikes/mcp-apps-probe/check` (probe dir set to the scratchpad) -- expected: PASS lines for 1 (agent half), 3, 4.
- `npx @anthropic-ai/mcpb@2.1.2 validate dist/mcp-apps-probe/stage/manifest.json` -- expected: passes.
