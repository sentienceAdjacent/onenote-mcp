---
title: Your notes and privacy
description: What OneNote MCP keeps on your PC, the one thing it sends over the internet, and how to remove it all from each Claude app.
---

OneNote MCP runs on your own PC and talks to the OneNote app there. It has no account, no server of its own and no cloud service, and it never sends your notes anywhere. Claude sees what it reads, as with anything else you show Claude.

## What it keeps on your PC

Everything it keeps is in one folder, `.onenote-mcp`, in your Windows user folder (`C:\Users\<your name>\.onenote-mcp`, also written `%USERPROFILE%\.onenote-mcp`). Both Claude apps use the same folder.

| What | Where, inside `.onenote-mcp` | Holds your notes? |
|---|---|---|
| **Settings and permissions**: which notebooks Claude may change or delete in, which protected sections it may read, and your choices | `settings.json` | No: names and places of notebooks and sections, not their content |
| **Recovery copies**: a copy of each page before Claude changes or deletes it, kept 30 days, so you can [get it back](/undo-and-recovery/); and backups of sections deleted for good | `journal` (or the folder you chose for it), with `backups` and `files` inside | **Yes** |
| **Waiting permission questions** (desktop app), each gone after 10 minutes | `approvals.json` | No: names and places only |
| **Logs**, for fixing problems | `logs` | No: IDs and error codes only |
| **Copies of OneNote packages** Claude opened for you | `opened` | **Yes** |
| **Small records** while a change is being made, and while OneNote's page background is briefly switched | `pending-writes`, `dark-mode-switch.json` | No |

Files Claude **exports** for you (PDFs, Word files and so on) go to `Documents\OneNote Exports`, or a folder you chose. They're yours: uninstalling never removes them.

Older versions kept these files in `OneNoteMcp` folders under `%APPDATA%` and `%LOCALAPPDATA%`. A newer version copies your settings over, and leaves older recovery copies where they were.

## What leaves your PC

One thing: **a check for updates.** When it starts, and once a day after that, OneNote MCP asks GitHub whether a newer release is out. It sends no notes, no notebook names and nothing about you; GitHub sees your internet address, as with any web page you visit. If there is a newer version, Claude tells you once. Nothing is downloaded or installed.

To turn it off, see [A newer version is out](/troubleshooting/#a-newer-version-is-out): in each app it's one switch called "Check for updates".

## Files Claude Code keeps

When a result is too big to show in full, Claude Code itself may save it to a file in its own folder, `.claude\projects` in your Windows user folder, under the project and chat it came from. Those files belong to Claude Code, not to OneNote MCP, and they can hold note content. Uninstalling OneNote MCP doesn't remove them: delete them there if you need to.

## Uninstalling

Removing the extension or plugin leaves OneNote MCP's folder behind, recovery copies of your notes included. Its own **purge** command removes them, and it needs the program to run, so **purge before you remove the program**.

### Claude desktop app

1. In **Settings > Desktop app > Extensions**, switch the OneNote MCP extension **off**. Then quit the app fully, so it doesn't start OneNote MCP again.
2. Open PowerShell (press the Windows key, type `powershell`, press Enter), paste this line and press Enter:

   ```powershell
   & "$env:APPDATA\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote-com-mcp\server\OneNoteMcp.exe" uninstall --purge
   ```

   It lists what it will remove and asks you to type `purge`.
3. Start the app again and remove the extension in **Settings > Desktop app > Extensions**.

### Claude Code

1. Quit every Claude Code window or terminal that is using OneNote MCP.
2. In PowerShell, run purge with the plugin's program. Replace `<version>` with the newest folder name you find there:

   ```powershell
   & "$env:USERPROFILE\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp\<version>\OneNoteMcp.exe" uninstall --purge
   ```

   It lists what it will remove and asks you to type `purge`.
3. From the same window, remove the plugin: `claude plugin uninstall onenote-com-mcp@sentienceadjacent`. Don't start Claude Code first: that would start OneNote MCP again.

### If purge doesn't finish

- If it says another copy of OneNote MCP is still running, or a log is still in use, quit the Claude app or window still using it and run purge again.
- It skips copies of OneNote packages that OneNote still has open, and says which: close them in OneNote and run it again.
- It removes only OneNote MCP's own files, and prints each one. It never removes your notebooks, your exports or the program itself (that's the last step).

Set it up another way? See [For developers](/install/for-developers/#uninstalling).
