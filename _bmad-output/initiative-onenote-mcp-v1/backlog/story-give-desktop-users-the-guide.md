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

The Claude Code plugin ships a `guide` skill that tells Claude how to use the tools: tool choice, reading OneNote's page XML, safe edits and undo, and what to do on each error. The server itself sends no MCP `instructions`, so a desktop app user who installs `onenote.mcpb` gets none of that guidance. The server should send a short `instructions` text when it connects: the core rules from the guide, and a pointer to the full guide.

MCP's "Skills over MCP" extension (`io.modelcontextprotocol/skills`, SEP-2640 Final, extension still beta) could later serve the whole guide from the server. On 2026-12-05 Claude's support for it couldn't be confirmed, and the official C# SDK had none. That stays a later step.

Until then, the guide also ships as a skill a desktop user can upload: `onenote-guide.zip`, a desktop edition of the plugin's guide (no plugin-only tool names or Claude Code commands), attached to each release and linked from the docs site's Install page. Claude's help pages (read 2026-12-05) say a skill is uploaded as a ZIP holding its folder under Customize → Skills, with code execution on.

## Acceptance Criteria

Verify:
- A unit test shows the server's initialize result carries the `instructions` text, and that the text stays under a set length.
- The release workflow attaches `onenote-guide.zip`, with the skill folder at the ZIP's top level, and the Install page links it.
- A live check in the Claude desktop app, with the `.mcpb` installed, shows Claude following the instructions, and the uploaded skill loads (hitl).

## References

- `plugin/skills/guide/SKILL.md` (the plugin's guide)
- docs/superpowers/specs/2026-12-04-docs-site-design.md
- https://modelcontextprotocol.io/extensions/skills/overview

## Notes

- Filed 2026-12-05 from the `.mcpb` spike planning; scheduled before v1.0.0, with the uploadable skill added (Phill, Inbox, 2026-12-05).
- Later: serve the full guide as a skill over MCP once Claude supports the extension.
