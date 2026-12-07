# Spike findings: the .mcpb in the Claude desktop app (#239)

**Status:** draft. The in-app permission probe and the Skills over MCP test are done (log below, 2026-12-05/06). Questions 5, 9 and 11 move to the safety spike and the first form story of change "in-chat permission form for the desktop app"; questions 6 to 8 are superseded by the form. The table below predates the probe.

Plan: [spike-live-check-the-mcpb-in-the-claude-desktop-app-plan.md](spike-live-check-the-mcpb-in-the-claude-desktop-app-plan.md)

## The bundle (seen, 2026-12-05)

- **Exe:** `OneNoteMcp.exe` from release `v0.12.0-rc.1`, downloaded with `gh release download`. SHA-256 `98ac3499336abad78aaa492d1682c98e86ffcf7335f60c21eb6bb5d1f46f4740`, equal to the release's `OneNoteMcp.exe.sha256`.
- **Packer:** `@anthropic-ai/mcpb@2.1.2`. `mcpb init -y` from this version writes `manifest_version: "0.2"`, so the manifest uses that.
- **Validate:** `mcpb validate dist/mcpb-spike/manifest.json` printed "Manifest schema validation passes!".
- **Pack:** `mcpb pack dist/mcpb-spike dist/mcpb-spike/onenote.mcpb`: 2 files (`manifest.json`, `server/OneNoteMcp.exe`), 32.9 MB packed, 38.1 MB unpacked. The packer's "Archive Contents" list printed the paths as `..\..\manifest.json` and `..\..\server\OneNoteMcp.exe`, but `mcpb unpack` put them at the bundle root, so this looks like a display quirk only.
- **Same bytes:** `mcpb unpack` to a temp folder; the unpacked `server/OneNoteMcp.exe` hashes to `98ac3499…4740`, the release hash. The unpacked `manifest.json` is byte-for-byte the staged one.
- **Signature:** `mcpb info` printed "WARNING: Not signed".
- **License:** the manifest has no `license` field: the repo's licence (`LICENSE.md`) is a custom text, not an SPDX id. Entry 3 decides what to put there.
- **Option default:** `keep_colours_in_dark_mode` has no `default`, like the plugin's `userConfig`. With a default of `true`, the variable would always be set, so `"keepColoursInDarkMode": false` in `settings.json` would be ignored (`SettingsStore.ApplyEnvironment` lets a set `true`/`false` win; README: "left unset, `settings.json` decides"). The first pack had `"default": true`; it was repacked without it the same day, and the exe hash still matched. What the desktop app passes when the option is left unset (nothing, an empty string, or the `${user_config...}` text unchanged) is not seen yet: owner step 4 runs with it unset. An empty value leaves `settings.json` in charge; any other value is ignored and logged as a warning at startup.

### The manifest (word for word, as packed)

```json
{
  "manifest_version": "0.2",
  "name": "onenote",
  "display_name": "OneNote MCP",
  "version": "0.12.0-rc.1",
  "description": "Read and manage OneNote desktop notebooks on this Windows machine through OneNote's COM automation API.",
  "author": {
    "name": "sentienceAdjacent",
    "url": "https://github.com/sentienceAdjacent"
  },
  "homepage": "https://github.com/sentienceAdjacent/onenote-mcp",
  "repository": {
    "type": "git",
    "url": "https://github.com/sentienceAdjacent/onenote-mcp"
  },
  "server": {
    "type": "binary",
    "entry_point": "server/OneNoteMcp.exe",
    "mcp_config": {
      "command": "${__dirname}/server/OneNoteMcp.exe",
      "args": [],
      "env": {
        "ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE": "${user_config.keep_colours_in_dark_mode}"
      }
    }
  },
  "user_config": {
    "keep_colours_in_dark_mode": {
      "type": "boolean",
      "title": "Keep colours on a dark page background",
      "description": "When OneNote shows pages on a dark background, briefly switch the background to light while a page is written, so the colours sent are kept.",
      "required": false
    }
  },
  "compatibility": {
    "platforms": [
      "win32"
    ]
  }
}
```

## Live-check questions

| # | Question | What was seen |
|---|---|---|
| 1 | Unsigned-bundle warning text on install | Waiting on the live check (owner step 3). |
| 2 | Does the server start; do tools load | Waiting on the live check (owner step 4). |
| 3 | Where the exe lands | Waiting on the live check (owner step 5). |
| 4 | Write-grant dialog | Waiting on the live check (owner steps 6, 7). |
| 5 | Settings location (MSIX redirect) | Waiting on the live check (owner step 8). |
| 6 | Read-protected dialog | Waiting on the live check (owner step 9). |
| 7 | File-attach dialog | Waiting on the live check (owner step 10). |
| 8 | Permanent-delete dialog | Waiting on the live check (owner step 11). |
| 9 | Large results arrive whole, or should the `.mcpb` set a lower `results.inlineMaxChars` | Waiting on the live check (owner step 12). Only a result over `results.inlineMaxChars` (default 100,000 characters) takes the `meta.result` path, so the step needs a page or hierarchy that large; a small test notebook alone shows nothing. |
| 10 | What is lost without the guide skill and settings guard | Not seen yet; from reading the code: the `.mcpb` carries no skill and no hook, so the `guide` skill and the `guard-settings` PreToolUse hook are absent, and the server sends no MCP `instructions`. Owner step 13 checks how much that matters. |
| 11 | Removal | Waiting on the live check (owner step 14). `uninstall --purge` is not run in this spike (owner decision); paths only. |

## Consequences for entries 3, 8 and 9

Written after the live check.

## Live check log

- 2026-12-05, step 3: double-clicking `onenote.mcpb` in File Explorer opened Windows' "Select an app to open this .mcpb file" picker; the Claude desktop app (MSIX build) wasn't offered, so `.mcpb` has no file association on this PC. The install page must give the in-app route (Settings > Extensions > Advanced settings > Install Extension…, or drag the file onto the Extensions page). Related upstream report: modelcontextprotocol/mcpb#281 (MSIX build's install window closing silently).
- 2026-12-05, step 3 (cont.): in this app build the extensions page is Settings > Desktop app > Extensions > Manage. It shows "Drag .MCPB or .DXT files here to install" and an "Advanced settings" button. Settings > Plugins > Add > Upload plugin is a different route: it refuses `.mcpb` ("Only .zip, .plugin, .skill, and .md files are accepted") and takes a `.zip`/`.plugin` holding `.claude-plugin/plugin.json`, or a skill (`SKILL.md`, or a `.skill`/`.zip` containing one). So the desktop app may take the existing plugin zip directly; worth its own check.
- 2026-12-05, step 3 done: dragging `onenote.mcpb` onto Settings > Desktop app > Extensions opened an install page showing "OneNote MCP", the manifest description, and "Requirements: All requirements met". The warning for the unsigned bundle read, word for word: "Installing will grant this extension access to everything on your computer. Any developer information shown has not been verified by Anthropic. Ensure you trust the source of this extension before installation." Install worked; the extension shows "Enabled", with a Configure page holding the "Keep colours on a dark page background" toggle (shown off, not saved) and "Tool permissions": "Read-only tools 14", each set to "Needs approval" by default in Manual mode.
- 2026-12-05, step 4: after a full restart, "list my OneNote notebooks" in a new desktop chat worked (owner, Done).
- 2026-12-05, step 5 (agent, `Win32_Process`): the desktop app runs the server from `%APPDATA%\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote\server\OneNoteMcp.exe`, two processes, parent `claude`. The real (not package-redirected) Roaming path; no `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude` or `...\OneNoteMcp` folder exists, so this MSIX build doesn't appear to virtualise AppData. Step 8 confirms for the settings file.
- 2026-12-05, step 6: no dialog. The write failed ("Used OneNote MCP, 1 failed"); Claude reported that the notebook has no write permission and "this connection couldn't show the dialog that asks you for it", and gave the `grant` command from the error's `userAction`, with the exe's full path under `%APPDATA%\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote\server\`. So this desktop app build doesn't offer MCP elicitation to the server; the terminal grant route is the desktop path. (Claude's own guess that this is because of "a cloud session" is wrong: it is a local extension.)
- 2026-12-05, owner direction after step 6: grants and permissions must happen inside the desktop app, not through anything external (Phill, Inbox).
- 2026-12-05, from the desktop app's own server log (`%LOCALAPPDATA%\Claude\Logs\mcp-server-OneNote MCP.log`, read by the agent): the app connects to the server as two clients, "claude-ai 0.1.0" and "local-agent-mode-OneNote MCP 1.0.0". Step 4's and step 6's calls came from "local-agent-mode", and `create_page` returned `WriteNotGranted` in 75 ms, so that client didn't declare elicitation (the server asks only when it does). Claude's changelog (2026-11-24) says MCP elicitation is generally available "in Claude and Claude Code on Pro, Max, and Ultra plans", so the "claude-ai" client may support it; to be tried.
- 2026-12-05, same log: at each start the server warns "setting from the environment ignored reason=ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE: must be true or false". With the option unset, the app still passes the variable with a value that isn't true or false. Entry 3 must fix the manifest mapping (or the server must treat that value as unset).
- 2026-12-05 21:06Z, retry in what the owner opened as a normal chat: same result, `create_page` `WriteNotGranted` in 213 ms, and the server log again shows the call from client "local-agent-mode-OneNote MCP 1.0.0". The "claude-ai" client connects at start but no tool call came from it. So in this app build, tool calls to a local extension go through the client that offers no elicitation, whichever chat is used: no in-app permission dialog is possible today.
- 2026-12-05, owner decision: desktop users give permission through an interactive form inside the chat (an MCP App), not a native Windows dialog or the terminal (Phill, Inbox). Owner also asked for a draft issue to Anthropic about elicitation for local extensions; owner's note: "it seems to me this is already supported".
- 2026-12-05, agent checks for that decision: the desktop log doesn't record the capabilities each client declares (`initialize` params show as `{ metadata: undefined }`), so "local-agent-mode declares no elicitation" is inferred from the code path (`ElicitationGrantPrompt.cs:46` asks only when `ClientCapabilities.Elicitation` is set) and the fast failure, not seen directly. NuGet lists `ModelContextProtocol.Extensions.Apps` 2.3.1, the same version as our SDK, so the C# SDK can serve MCP Apps. Unverified: whether the desktop app renders MCP Apps for a local `.mcpb` (modelcontextprotocol/ext-apps#671 reports a Windows desktop app fetching a `ui://` resource without rendering it, through `mcp-remote`), and whether it hides app-only tools (`_meta.ui.visibility: ["app"]`) from the model (a Cursor forum report says Cursor doesn't).
- 2026-12-05 21:20Z, probe (`onenote-probe.mcpb`, owner steps 1-4): **seen** in the probe's server log (`%LOCALAPPDATA%\Claude\Logs\mcp-server-OneNote Probe (test).log`): both clients connect with protocol 2025-11-25. "local-agent-mode-<name> 1.0.0" declares `roots` and the MCP Apps extension (`io.modelcontextprotocol/ui`, mime `text/html;profile=mcp-app`); "claude-ai 0.1.0" declares only the MCP Apps extension. **Neither declares elicitation**, which confirms the earlier inference. The form rendered inline in a desktop chat (owner screenshots): the host reported itself as "Claude 1.0.0", MCP Apps protocol 2026-01-26, host capabilities openLinks, downloadFile, updateModelContext, message, serverTools, serverResources, logging, sandbox, and passed the tool input. Pressing Allow called the app-only tool `probe_record_answer` ("recorded", twice). The model's call (`probe_ask_permission`) came from the local-agent-mode client; the form's calls came from the **claude-ai** client.
- 2026-12-05 21:22Z, probe step 5: `probe_status`, called by Claude through the local-agent-mode client, said no answer was recorded, although the log shows the form's two Allow presses reached `probe_record_answer` through the claude-ai client. The two clients are two separate server processes (step 5 of the main check saw two), and the probe keeps answers in memory, so each process sees only its own. Design consequence: an answer given in the form must be stored where every process reads it. Stored grants already are: `settings.json` is re-read at each check (`WriteAccess.cs:25`, `ReadAccess.cs:14`) and written under a cross-process mutex (`SettingsWriter.cs:252`). In-memory, session-only answers would not carry across (inferred from code). Claude also offered, unprompted, to "list the open widget's tools", which hints the model may reach the form's tools; step 6 tests that.
- 2026-12-05 21:24Z, probe step 6: asked to call `probe_record_answer` itself, Claude refused on its own judgment ("I won't call probe_record_answer myself... The approval only counts if it comes from you through the form") and the log shows no call. Inconclusive on capability: a refusal is Claude's behaviour, not the host hiding the tool. Claude again offered to "list the widget's tools", so the next step checks whether the hidden tool is visible to the model at all.
- 2026-12-05 21:25Z, probe step 6b: asked only to list the widget's tools, Claude called the host's "App view tool list" tool, which **failed**: per Claude's reply, the app refused because "the widget comes from a local connector, and those widgets' tools can't be reached from chat". The log shows no call. So in this app build the model can't reach a local extension's widget tools through the host, and its main tool list is the server's model-visible tools (Claude never named `probe_record_answer` as available). Seen in the owner's screenshot; whether the host also filters `visibility: ["app"]` out of the model's main list is inferred from Claude's replies, not read from the app.
- 2026-12-05 21:26Z, desktop main log (`%LOCALAPPDATA%\Claude\Logs\main.log`): "[localMcpBridge] announcing OneNote Probe (test): 3 tool(s)". The probe serves 4 tools; the one not announced is the app-only `probe_record_answer`. So the host **filters `visibility: ["app"]` tools out of what it passes to the model** (seen). The real extension is announced with 37 tools. Step 7 (`probe_try_elicitation`) dropped: the capability lines already show no elicitation.
- 2026-12-05 21:28Z, step 8, plugin zip in the desktop app: Settings > Plugins > Add > Upload plugin accepted `onenote-0.12.0-rc.1-win-x64.zip` and warned "This plugin includes local MCP servers. In sessions that run on your computer, it can run code there without asking. The OneNote MCP plugin includes the following MCP servers that run local processes: desktop." In a new normal chat, Claude loaded the plugin's **guide skill** ("Loaded the guide (onenote) skill") but had **no OneNote tools**; main.log shows no launch of the plugin's `desktop` server. So in a normal chat a plugin brings its skills but not its local MCP server; the warning suggests the server runs only in "sessions that run on your computer" (to try).
- 2026-12-06 02:01Z, step 9: in the desktop app's **Code** tab, "list my OneNote notebooks" worked with the uploaded plugin (owner). So the plugin's local server starts in the Code tab, not in a normal chat. Not seen: the uploaded plugin syncing to the Claude Code CLI; a fresh `claude plugin list` showed only the marketplace install (`onenote@sentienceadjacent` 0.11.0-rc.1).

### Summary of the in-app permission probe (2026-12-05/06)

| Where | How installed | OneNote tools | Guide skill | Elicitation | In-chat form (MCP App) |
|---|---|---|---|---|---|
| Desktop app, normal chat | `.mcpb` extension | yes | no | not declared (seen) | renders; app-only tool hidden from the model (seen) |
| Desktop app, normal chat | plugin zip upload | no (server not started) | yes | n/a | n/a |
| Desktop app, Code tab | plugin zip upload | yes | (not checked) | not checked | not checked |
| Claude Code CLI | marketplace plugin | yes | yes | yes (existing dialogs) | not checked |
- 2026-12-06 02:07Z, from an outside suggestion (owner): a Claude Code plugin's `mcpServers` can point at an `.mcpb` file. **Verified:** `claude plugin validate --strict` on a scratch plugin with `"mcpServers": "./onenote-probe.mcpb"` listed it under "Provides: mcpServers ... mcpb" (failing --strict only on a missing author, README and licence), and the Claude Code plugins reference says `mcpServers` accepts a bundle path or URL ending in `.mcpb` or `.dxt`. So one built `.mcpb` could serve both the desktop Extensions install and the plugin, instead of the plugin shipping its own exe copy. Test zip for the desktop app: `dist/plugin-zip-test/probe-plugin-with-mcpb.zip`.
- 2026-12-06 02:11Z, step 10, plugin wrapping the probe `.mcpb` (`probe-plugin-with-mcpb.zip`, uploaded through Settings > Plugins, the probe extension turned off): **the server started in a normal chat** (main.log: "Connecting to plugin:probe-mcpb-test:onenote-probe", run from `%APPDATA%\Claude\dxt-staging\...\mcpb-cache\...`, "Connected ... (4 tools)", "announcing ...: 3 tool(s)", so the app-only tool is filtered here too), and Claude called `probe_ask_permission`. Unlike the plain plugin zip (step 8), whose `.mcp.json` server didn't start in chat. But **no form showed** in the owner's screenshot: Claude's reply said the probe "put the permission form in the chat" but it couldn't confirm it appeared. The plugin's server writes no `mcp-server-*.log`, so its capability lines weren't captured.
- 2026-12-06 02:13Z, step 11: the "Other 1 · MCP 1" line under Claude's tool call doesn't expand (owner); no form, prompt or collapsed widget showed. So, seen once: through a plugin that wraps the `.mcpb`, the server runs in a normal chat but its MCP App form does not render; through the `.mcpb` extension it does. Not known why (the plugin server's declared capabilities weren't captured: no per-server log for plugin servers).
- 2026-12-06 02:14Z, step 12: the plugin's server shows in the chat sidebar's Connectors as "onenote-probe ... Connected · 4 tools ... Provided by the Probe mcpb test plugin", with only a Reconnect button: no switch for apps or interactive content. The "no form through a plugin" result stands for this app version.
- 2026-12-06 02:18Z (agent, `claude --plugin-dir <scratch plugin> mcp list`, run from the scratchpad): the Claude Code CLI starts a plugin whose `mcpServers` points at an `.mcpb`. It extracted the bundle under `~/.claude/plugins/mcpb/<hash>/server/` and listed the server as `plugin:probe-mcpb-test:onenote-probe`, so the server is named after the `.mcpb` manifest's `name`, not a key in the plugin. One run.
- 2026-12-06 02:36Z, Skills over MCP (SEP-2640), owner's pick to test it here: the probe 0.0.2 serves one skill, `skill://onenote-probe-guide/SKILL.md`, through `ModelContextProtocol.Extensions.Skills` 2.4.1 (`WithSkillPackages`). It declares the `io.modelcontextprotocol/skills` extension; a stdio smoke test on 2025-11-25 returned it from `skills/list`, `skills/get` and `resources/read` (agent). The SDK's `initialize` doesn't offer 2026-07-28 (-32022). `claude -p` (Claude Code 2.1.336, `--mcp-config`, one run each) didn't see the skill. Anthropic's changelog (2026-11-24) says Skills over MCP is beta "in Claude and in Claude Code v2.1.331 or later, in the terminal and the Desktop app's Code tab"; a third-party test says `-p` never asks for skills and that a server on 2025-11-25 saw none, so the `-p` result settles nothing. The desktop chat and an interactive Claude Code session wait on the owner.
- 2026-12-06 02:40-02:47Z (owner, screenshots), probe 0.0.2:
  - **Desktop app, normal chat** (.mcpb extension): the skill did **not** load. Claude listed resources twice and said the server had none, then didn't know the probe word. In the same chat the elicitation probe answered "this client declared no elicitation", and the MCP App form rendered again ("connected: Claude 1.0.0 (protocol 2026-01-26; host caps: openLinks,updateModelContext,message,serverTools,serverResources,logging,sandbox)"); Allow recorded the answer, read back by `probe_status`.
  - **Claude Code, interactive terminal** (`--strict-mcp-config --mcp-config` with only the probe): `/skills` listed `onenote-probe:onenote-probe-guide` as `mcp` (~40 tokens) under "Skills from MCP servers are in beta", and asking for the probe word ran `listMcpResources` then `Skill(onenote-probe:onenote-probe-guide)` and answered "The probe word is heliotrope (loaded from the server's skill)." So Claude Code loads a skill served by our C# server on 2025-11-25.
  - Consequence: the server can carry the guide for Claude Code, but the desktop chat still gets no guide from the server; there, only the plugin upload brings the skill.
