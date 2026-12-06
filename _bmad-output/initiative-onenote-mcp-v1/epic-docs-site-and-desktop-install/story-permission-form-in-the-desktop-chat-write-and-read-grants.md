---
tracker_id: 254
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/254
tracker_status: backlog
id: 12
type: story
title: "Permission form in the desktop chat: write and read grants"
parent: epic-docs-site-and-desktop-install
covers: [D6]
after: [11, 15]
hitl: true
risk: high
---

# Permission form in the desktop chat: write and read grants

## Description

Moves the server to SDK 2.4.1 with MCP Apps and builds the form route for write and read grants: the asker and answerer roles, the approvals file and its lifecycle, request_permission plus the app-only get_permission_request and answer_permission, the static form, and the prompt member on grants. The write and read dialogs in Claude Code become one click (Allow, Deny; the read grant keeps its lifetimes). The plugin's guard hook also covers the approvals file. Takes the next minor version, with one tool-list snapshot per connection role. Live check in both apps, including the spike's (#239) open questions on large results and removal.

## Acceptance Criteria

Verify: In the desktop chat a write and a protected-section read each ask once in the chat and then go through; Deny refuses; in Claude Code the dialogs are one click; unit tests cover the lifecycle with fake connections; the live check answers #239's large-results and removal questions.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-in-chat-permission-form-for-the-desktop-app/change-in-chat-permission-form-for-the-desktop-app.md, §4.7
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-6 Form route

## Notes

- Added 2026-12-06 by the approved change "in-chat permission form for the desktop app" (Phill, Inbox).
- Unknown: What the safety spike (entry 11) finds.
