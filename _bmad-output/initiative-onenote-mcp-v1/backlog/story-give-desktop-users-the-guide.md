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

## Acceptance Criteria

Verify:
- A unit test shows the server's initialize result carries the `instructions` text, and that the text stays under a set length.
- A live check in the Claude desktop app, with the `.mcpb` installed, shows Claude following the instructions (hitl).

## References

- `plugin/skills/guide/SKILL.md` (the plugin's guide)
- docs/superpowers/specs/2026-12-04-docs-site-design.md
- https://modelcontextprotocol.io/extensions/skills/overview

## Notes

- Filed 2026-12-05 from the `.mcpb` spike planning; scheduled before v1.0.0 (Phill, Inbox, 2026-12-05).
- Later: serve the full guide as a skill over MCP once Claude supports the extension.
