---
tracker_id: 246
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/246
tracker_status: backlog
id: 9
type: story
title: "Home, install, agent and privacy pages"
parent: epic-docs-site-and-desktop-install
covers: [D1, D3, D2]
after: [1, 3, 12, 13, 14]
hitl: true
risk: medium
---

# Home, install, agent and privacy pages

## Description

Fills Home (early-preview and licence lines), Install for the desktop app and Claude Code, For developers, For agents, and Your notes and privacy with uninstall and purge for each app. It adds GET /api/release, which the download button uses to find the newest release's onenote-com-mcp.mcpb, prereleases included, and the CI check that the README's agent section and the site's install commands agree. Each install path says which apps it was tested with. It merges once the release candidate carrying onenote-com-mcp.mcpb (cut after #275) is published.

## Acceptance Criteria

Verify: Someone new to the tool follows each install path from Home to a working get_hierarchy; an agent given only the For agents page installs it; the CI check fails when the README and the site disagree.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: None beyond the release candidate cut after entry 3 (Phill, 2026-12-05).
