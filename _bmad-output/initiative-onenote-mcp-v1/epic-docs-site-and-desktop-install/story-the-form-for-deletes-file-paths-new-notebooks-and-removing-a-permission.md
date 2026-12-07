---
tracker_id: 255
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/255
tracker_status: backlog
id: 13
type: story
title: "The form for deletes, file paths, new notebooks and removing a permission"
parent: epic-docs-site-and-desktop-install
covers: [D6]
after: [12]
hitl: true
risk: medium
---

# The form for deletes, file paths, new notebooks and removing a permission

## Description

Adds the remaining kinds to the form route: the permanent-delete confirmation (the typed name stays), new file paths, the new-notebook folder (a folder chosen in the form earns the local auto-grant), and removing a permission (request_permission with kind revoke). Every message that today says to run a command in a terminal points to the form where the form route is on.

## Acceptance Criteria

Verify: In the desktop chat each of the four asks completes in the chat with no terminal; Deny gives each kind's refusal as the architecture says; the one-call approvals are consumed by the first matching call; unit tests cover each kind.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-in-chat-permission-form-for-the-desktop-app/change-in-chat-permission-form-for-the-desktop-app.md, §4.7
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-6 Form route, AD-7 Create and PageWrite

## Notes

- Added 2026-12-06 by the approved change "in-chat permission form for the desktop app" (Phill, Inbox).
- Unknown: None beyond entry 12's.
