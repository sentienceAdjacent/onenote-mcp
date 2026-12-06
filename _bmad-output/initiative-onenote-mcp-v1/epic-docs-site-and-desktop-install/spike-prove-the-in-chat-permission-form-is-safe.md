---
tracker_id: 253
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/253
tracker_status: backlog
id: 11
type: spike
title: "Prove the in-chat permission form is safe"
parent: epic-docs-site-and-desktop-install
covers: [D6]
after: [2]
hitl: true
risk: high
---

# Prove the in-chat permission form is safe

## Description

Before any build, checks the in-chat permission form's safety in the Claude desktop app and in Claude Code with a probe: the form works with the answering tools listed only on the answering connection, and Claude's connection can't call them; the content security policy holds against a hostile name; a forged approvals-file entry approves nothing in a process that didn't ask, or for another process's request; a request the form never fetched falls back to the terminal hint; the host tells Claude after the answer; whether the desktop chat uses the server's instructions; whether Claude Code shows a dialog with no field as plain Allow and Deny; whether the desktop app adds its own approve-this-tool click before request_permission; and where the desktop app's server keeps settings.json (one file listing after a grant), which a grant made in one app working in the other rests on. Findings go in a findings note beside this ticket.

## Acceptance Criteria

Verify: The findings note answers every check with what was seen, and Phill confirms them. If the answering tools can't be kept away from Claude's connection, or the settings file is redirected, the spike stops and Phill decides before entry 12 starts.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-in-chat-permission-form-for-the-desktop-app/change-in-chat-permission-form-for-the-desktop-app.md, §4.7
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-6 Form route
- findings — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md

## Notes

- Added 2026-12-06 by the approved change "in-chat permission form for the desktop app" (Phill, Inbox).
- Unknown: Whether the desktop app needs the answering tools listed on Claude's connection for the form to call them.
