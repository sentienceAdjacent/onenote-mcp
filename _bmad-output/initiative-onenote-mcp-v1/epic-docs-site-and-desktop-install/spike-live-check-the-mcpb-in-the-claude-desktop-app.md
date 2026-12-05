---
tracker_id: 239
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/239
tracker_status: backlog
id: 2
type: spike
title: "Live check: the .mcpb in the Claude desktop app"
parent: epic-docs-site-and-desktop-install
covers: [D6]
after: []
hitl: true
risk: medium
---

# Live check: the .mcpb in the Claude desktop app

## Description

Builds a .mcpb by hand from a release's exe and installs it in the desktop app on this PC, then answers every question in the design's live-check list: does the server start (the MSIX risk); do the permission and file-attach dialogs appear; do large results arrive whole; where the exe lives; what warning an unsigned bundle shows; and what is lost without the guide skill. Findings go in _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/spike-mcpb-live-check-findings.md, with the manifest that worked.

## Acceptance Criteria

Verify: The findings note answers every live-check question with what was seen, and Phill confirms the dialog results.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: If the dialogs don't appear, Phill decides whether the one-click path still leads (design, The .mcpb ticket).
