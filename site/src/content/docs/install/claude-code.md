---
title: Install in Claude Code
description: Install OneNote MCP in Claude Code with two commands, and check that it works.
---

In Claude Code, OneNote MCP comes as a **plugin**. Two commands install it, and the guide that teaches Claude to use it well comes with it.

**You need:** Windows 10 or 11, the OneNote desktop app that comes with Microsoft 365 (open in a window while you use Claude), and Claude Code.

**Tried with:** Claude Code on Windows, in December 2026. Installing the plugin was tried under its earlier name, `onenote` (release 0.11.0-rc.1); an install under the new name isn't recorded yet. Its permission questions were tried with release 0.13.0-rc.1. Claude Code 2.1.337 showed the questions as this site describes them.

## Install

1. In Claude Code, type these two commands, one after the other:

   ```text
   /plugin marketplace add sentienceAdjacent/plugins
   /plugin install onenote-com-mcp@sentienceadjacent
   ```

   The first adds the list of plugins this project publishes. The second installs OneNote MCP from it, with the program it needs, checked against the release. Nothing else needs installing.

2. **Restart Claude Code**, so it loads the new tools.

3. **Try it.** Make sure OneNote is open, then ask Claude: **list my OneNote notebooks**. Claude should list them.

The same list also offers `onenote-com-mcp-guide`. That one is for the Claude desktop app's chats; don't install it in Claude Code, which already has the guide.

## The first time Claude changes a notebook

Claude can read your notebooks straight away, except password-protected sections. The first time it wants to change a notebook, a question appears in the terminal, with **Accept** and **Decline**. See [Permissions](/permissions/) for what each question means. If no OneNote tools appear, see [No OneNote tools after installing](/troubleshooting/#no-onenote-tools-after-installing).

## Updating

Claude tells you once when a newer version is out. To update, type:

```text
/plugin marketplace update sentienceadjacent
```

Then restart Claude Code.

## Moving from the old name or the old list

Earlier versions of the plugin were called `onenote`. The new one installs beside it rather than replacing it, so remove the old one first:

1. Type `/plugin uninstall onenote@sentienceadjacent`.
2. Type `/plugin marketplace update sentienceadjacent`, then `/plugin install onenote-com-mcp@sentienceadjacent`.
3. Restart Claude Code.

Your permissions, settings and recovery copies carry over: don't use the uninstall steps' purge for this. If you set "Keep colours on a dark page background" for the old plugin, set it again for the new one.

If you once added the project itself, `sentienceAdjacent/onenote-mcp`, as a plugin list, remove that first: type `/plugin uninstall onenote-mcp@onenote-mcp` and then `/plugin marketplace remove onenote-mcp`.

## Uninstalling

Remove it in the right order, so no copies of your notes are left behind: see [Your notes and privacy](/privacy/#uninstalling).
