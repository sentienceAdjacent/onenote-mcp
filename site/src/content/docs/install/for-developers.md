---
title: For developers
description: Other ways to install OneNote MCP - your own plugin marketplace, other MCP clients, and building from source - with links to the README.
---

Most people should use the [Claude desktop app](/install/desktop-app/) or [Claude Code](/install/claude-code/) pages. This page is for setting it up some other way. The [README](https://github.com/sentienceAdjacent/onenote-mcp#install) has the full detail for each.

**Tried with:** Claude Code without the plugin, with a 0.13.0-rc.1 build registered by hand, in December 2026. No other MCP client, and no team marketplace, has been tried and recorded.

## Your own marketplace

To pin a version, for example in a team plugin marketplace, add an `archive` entry named `onenote-com-mcp` that points at a release's `onenote-com-mcp-<ver>-win-x64.zip` and the hash from its `.sha256` file. You can host the zip yourself if you keep the same bytes. Releases before the rename hold a plugin with another name, which won't match the entry. See [Your own marketplace](https://github.com/sentienceAdjacent/onenote-mcp#your-own-marketplace).

## Other MCP clients

1. Download `OneNoteMcp.exe` and its `.sha256` from the [releases page](https://github.com/sentienceAdjacent/onenote-mcp/releases) (previews are listed as prereleases), check the hash, and put the exe in a folder of your choice.
2. Add it to the client's MCP config as a stdio server, for example `{ "mcpServers": { "onenote": { "command": "C:\\path\\to\\OneNoteMcp.exe" } } }`.
3. Restart the client.

Without the plugin, the server offers its usage guide as an MCP skill named `guide`, for clients that load skills over MCP. Each tool tells Claude Code it may return up to 500,000 characters; other clients may cut long results short, so lower `results.inlineMaxChars` in `%USERPROFILE%\.onenote-mcp\settings.json` and larger results come back in parts. See [Other MCP clients](https://github.com/sentienceAdjacent/onenote-mcp#other-mcp-clients) for the settings and their ranges.

## From source

With the .NET 10 SDK, clone the repo and run `dotnet publish src/OneNoteMcp.Server -c Release -r win-x64 -o publish`, then point your client at `publish\OneNoteMcp.exe` as above. In Claude Code without the plugin, register it with `claude mcp add --scope user onenote -- "C:\path\to\onenote-mcp\publish\OneNoteMcp.exe"` (with your own folder). See [From source](https://github.com/sentienceAdjacent/onenote-mcp#from-source), and the repo's `CLAUDE.md` for building and testing.

## Uninstalling

Purge first, with the exe's full path, then delete the exe and its MCP config entry. See [Your notes and privacy](/privacy/#uninstalling) and the README's [Uninstall](https://github.com/sentienceAdjacent/onenote-mcp#uninstall).

## For agents

An agent installing this for someone should follow [For agents](/for-agents/), which covers every route above with exact commands.
