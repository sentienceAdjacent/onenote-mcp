---
id: 68
type: story
title: "Give desktop users the guide"
parent: none
covers: [R7]
after: []
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
tracker_id: 251
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/251
tracker_status: backlog
---

# Give desktop users the guide

## Description

The Claude Code plugin ships a `guide` skill that tells Claude how to use the tools: tool choice, reading OneNote's page XML, safe edits and undo, and what to do on each error. A desktop app user who installs `onenote.mcpb` doesn't get it: the desktop chat didn't load a skill served over MCP (spike #239, 2026-12-06). Entry 14 of the docs-site epic (#256) now covers the server's `instructions` text and the guide served as a skill over MCP, so this ticket keeps only the uploadable guide.

The guide ships as a skill a desktop user can upload: `onenote-guide.zip`, a desktop edition of the plugin's guide (no plugin-only tool names or Claude Code commands, and the in-chat permission form's flow), attached to each release and linked from the docs site's Install page. Claude's help pages (read 2026-12-05) say a skill is uploaded as a ZIP holding its folder under Customize → Skills, with code execution on.

## Acceptance Criteria

Verify:
- The release workflow attaches `onenote-guide.zip`, with the skill folder at the ZIP's top level, and the Install page links it.
- A live check in the Claude desktop app, with the `.mcpb` installed, shows the uploaded skill loading and Claude following it (hitl).

## References

- `plugin/skills/guide/SKILL.md` (the plugin's guide)
- docs/superpowers/specs/2026-12-04-docs-site-design.md
- https://modelcontextprotocol.io/extensions/skills/overview

## Notes

- Filed 2026-12-05 from the `.mcpb` spike planning; scheduled before v1.0.0, with the uploadable skill added (Phill, Inbox, 2026-12-05).
- Trimmed 2026-12-06 to the uploadable guide only (Phill, Inbox): the instructions text and the skill over MCP moved to #256.
