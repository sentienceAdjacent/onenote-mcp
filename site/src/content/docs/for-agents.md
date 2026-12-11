---
title: For agents
description: How an AI agent installs OneNote MCP for a person, checks it works, and reports a bug for them.
---

This page is for an AI agent (Claude Code, or another coding agent) that has been asked to install OneNote MCP for someone, or to report a problem with it. A person can read it too: it says what the agent will do.

OneNote MCP is a local MCP server. It runs as `OneNoteMcp.exe` on the person's Windows PC and drives their OneNote desktop app through OneNote's COM automation API. The project is at https://github.com/sentienceAdjacent/onenote-mcp; its README is the full reference.

## Before you start

Stop and tell the person if any of these checks fails.

1. **Windows.** The OS must be Windows.
2. **OneNote desktop.** `ONENOTE.EXE` must exist, normally at `C:\Program Files\Microsoft Office\root\Office16\ONENOTE.EXE`. The "OneNote for Windows 10" Store app doesn't work.
3. **OneNote is open in a window.** `Get-Process ONENOTE | Where-Object MainWindowHandle -ne 0` must return it. Minimised is fine. Don't start OneNote yourself; ask the person.
4. **Not elevated.** `([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrator')` must print `False`. The server and OneNote must run at the same level.

## Download from the newest release

Some routes need a file from a release. Before 1.0 every release is a prerelease, so `/releases/latest` finds nothing: take the newest from the list. In PowerShell, with `$folder` set to a folder the person chooses:

```powershell
$release = (Invoke-RestMethod 'https://api.github.com/repos/sentienceAdjacent/onenote-mcp/releases?per_page=1')[0]
foreach ($name in 'onenote-com-mcp.mcpb', 'onenote-com-mcp.mcpb.sha256') {   # or 'OneNoteMcp.exe', 'OneNoteMcp.exe.sha256'
    $asset = $release.assets | Where-Object name -eq $name
    if (-not $asset) { throw "Release $($release.tag_name) has no $name." }
    Invoke-WebRequest $asset.browser_download_url -OutFile (Join-Path $folder $name)
}
```

Then check the file against its hash. Replace `<file>` with the file's name; it must print `True`:

```powershell
(Get-FileHash (Join-Path $folder '<file>') -Algorithm SHA256).Hash -eq (Get-Content (Join-Path $folder '<file>.sha256')).Split(' ')[0]
```

## Remove the old name first

Earlier releases called the plugin and the desktop extension `onenote`. If the person has either, remove it first, or both stay installed side by side. Never purge it: their permissions and recovery journal carry over to the new install.

- Claude Code plugin: run `claude plugin uninstall onenote@sentienceadjacent`.
- Claude desktop app: ask the person to remove the old "OneNote MCP" extension in **Settings > Desktop app > Extensions**.

## Install by one route

Pick the route for the app the person uses.

### Claude Code: the plugin

Run these in a shell:

- `claude plugin marketplace add sentienceAdjacent/plugins`
- `claude plugin install onenote-com-mcp@sentienceadjacent`

Or the person types `/plugin marketplace add sentienceAdjacent/plugins` and then `/plugin install onenote-com-mcp@sentienceadjacent` in Claude Code. Ask them to restart Claude Code so the tools load. The plugin carries the usage guide; don't also install `onenote-com-mcp-guide` in Claude Code.

### Claude desktop app: the extension

1. Download and check `onenote-com-mcp.mcpb` and `onenote-com-mcp.mcpb.sha256` as above.
2. You can't install it yourself. Open the folder for the person with `explorer.exe $folder`, and ask them to:
   1. open **Settings > Desktop app > Extensions** in the Claude desktop app and drag `onenote-com-mcp.mcpb` onto that page (double-clicking the file doesn't work);
   2. accept the warning that the extension isn't signed;
   3. quit the app fully and start it again.
3. Ask them to add the usage guide: **Customize > Plugins**, **Add > Add marketplace**, enter `sentienceAdjacent/plugins`, then add **onenote-com-mcp-guide**. A note that 1 plugin was skipped is expected: the same marketplace lists the Claude Code plugin, a zip the desktop app doesn't install. To update it later: open **Customize > Plugins**, open **OneNote MCP guide** and choose **Update**.

The site's [desktop app page](/install/desktop-app/) has the same steps in plain words, to share with the person.

### Any other MCP client, or Claude Code without the plugin

Use the exe on its own: download and check `OneNoteMcp.exe` and `OneNoteMcp.exe.sha256` as above. Or build it: check that `dotnet --list-sdks` lists a 10.0 SDK, then run `git clone https://github.com/sentienceAdjacent/onenote-mcp`, `cd onenote-mcp` and `dotnet publish src/OneNoteMcp.Server -c Release -r win-x64 -o publish`; the exe is `publish\OneNoteMcp.exe`.

Register it:

- Claude Code: `claude mcp add --scope user onenote -- "<folder>\OneNoteMcp.exe"`
- Another client: a stdio server entry in its MCP config, such as `{ "mcpServers": { "onenote": { "command": "<folder>\\OneNoteMcp.exe" } } }`.

Ask the person to restart the client. A client other than Claude Code may cut long results short: see the README's [Other MCP clients](https://github.com/sentienceAdjacent/onenote-mcp#other-mcp-clients) for the setting that fixes that.

## Check that it works

After the person has restarted the client, call `get_hierarchy` through the client's own tools (the default scope, `notebooks`, is enough). It should list their notebooks. For the Claude desktop app, ask the person to type "list my OneNote notebooks" in a new chat there.

Don't start `OneNoteMcp.exe` yourself to check it: the test is that the client loads it.

## What you must never do

- **Never grant a permission.** Permissions to write, delete for good or read a password-protected section are the person's alone. Never run `OneNoteMcp grant`, and never edit `%USERPROFILE%\.onenote-mcp\settings.json` (or the old `%APPDATA%\OneNoteMcp\settings.json`). When a call fails for want of a permission, follow the error's instructions, which ask the person.
- **Never purge.** `OneNoteMcp uninstall --purge` deletes the person's permissions and the recovery journal that holds copies of their notes. Only the person runs it.

## Uninstalling, when the person asks

Give the person these steps, in this order. Purge comes before removal, because removing the program also removes the exe that purges.

1. **Quit** every client that uses OneNoteMcp. For the Claude desktop app, first switch the extension off in **Settings > Desktop app > Extensions**, then quit the app fully.
2. **Purge**, in a terminal, with the full path of the exe they installed. It asks them to type `purge`, and exits with 1 if a client still holds its log open (quit it and run purge again).
   - Plugin (the newest `<version>` folder): `& "$env:USERPROFILE\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp\<version>\OneNoteMcp.exe" uninstall --purge`
   - Claude desktop app: `& "$env:APPDATA\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote-com-mcp\server\OneNoteMcp.exe" uninstall --purge`
   - The exe on its own: `& "<folder>\OneNoteMcp.exe" uninstall --purge`
3. **Remove the program.**
   - Plugin: `claude plugin uninstall onenote-com-mcp@sentienceadjacent`, from the same terminal.
   - Claude desktop app: start the app and remove the extension in **Settings > Desktop app > Extensions**.
   - The exe on its own: delete it and its MCP config entry (`claude mcp remove --scope user onenote` in Claude Code).

## Reporting a bug or asking for a feature

**Never put note content in a report.** Reports are public. Leave out page text, notebook, section and page names, and anything else from the person's notes, and describe the problem in your own words with made-up names. Error codes and tool names are fine.

There are two ways to report:

- **If you have GitHub access**, file the issue yourself: with `gh issue create --repo sentienceAdjacent/onenote-mcp`, using the label `bug` or `request`, or through the repo's [issue forms](https://github.com/sentienceAdjacent/onenote-mcp/issues/new/choose). Say which app and which release of OneNote MCP you used.
- **Otherwise**, draft the report, show it to the person, and give them a link to the site's [report form](/send-a-report/) that fills it in. They read it, pass the check and press Send. Never send it for them: the form never sends by itself.

### The pre-filled link

Start from `https://onenote-com-mcp.sentienceadjacent.com/send-a-report/#` and add the fields after the `#` as `name=value` pairs joined with `&`. URL-encode each value (as `encodeURIComponent` does: a space is `%20`, a line break `%0A`, `&` is `%26`).

| Field | What it holds | Limit |
|---|---|---|
| `kind` | `bug` or `request`. Any other value is ignored. | |
| `title` | One line that sums it up. | 120 characters |
| `body` | For a bug, what happened; for a request, what they'd like and why. | 5,000 characters |
| `steps` | Bugs only: the steps that make it happen again. | 3,000 characters |
| `version` | The OneNote MCP version, if known. | 40 characters |
| `name` | A name or handle for public credit, only if the person wants one. | 60 characters |

Every field is optional in the link; the person fills in the rest. A value over its limit is cut, and the form says so. For example (made-up values):

`https://onenote-com-mcp.sentienceadjacent.com/send-a-report/#kind=bug&title=Search%20misses%20a%20new%20page&body=I%20asked%20Claude%20to%20find%20a%20page%20I%20made%20today%20and%20it%20found%20nothing.&version=0.12.0`

The values stay after the `#`, so the browser never sends them to a server until the person presses Send. Like any report, the link must hold **no note content**: the person reads every field, and the report goes public when they send it.

See the [open bugs](/bugs/) first: it may already be reported.
