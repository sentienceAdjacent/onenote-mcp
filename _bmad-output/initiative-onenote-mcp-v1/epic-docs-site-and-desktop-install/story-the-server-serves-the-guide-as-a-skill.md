---
tracker_id: 256
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/256
tracker_status: backlog
id: 14
type: story
title: "The server serves the guide as a skill"
parent: epic-docs-site-and-desktop-install
covers: [D6]
after: [12]
hitl: true
risk: low
---

# The server serves the guide as a skill

## Description

The server serves the guide as an MCP skill (Skills over MCP, ModelContextProtocol.Extensions.Skills), unless the plugin sets ONENOTE_MCP_PLUGIN=1, so the guide never shows twice. The server's instructions carry the guide's few must-know rules for clients that load neither. The guide gains the form flow, with the same text in the plugin and the server.

## Acceptance Criteria

Verify: In Claude Code without the plugin, /skills lists the server's guide; with the plugin it lists only the plugin's; a unit test checks the instructions text and its length.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-in-chat-permission-form-for-the-desktop-app/change-in-chat-permission-form-for-the-desktop-app.md, §4.7
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-15
- findings — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md

## Notes

- Added 2026-12-06 by the approved change "in-chat permission form for the desktop app" (Phill, Inbox).
- Unknown: Whether the desktop chat uses the server's instructions (the spike checks it).
- Overlaps backlog 68 (#251), which planned the instructions text and a later skill over MCP; Phill decides how #251 changes.
