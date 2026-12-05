---
tracker_id: 240
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/240
tracker_status: backlog
id: 3
type: story
title: "Release workflow ships onenote.mcpb, and the README gains it"
parent: epic-docs-site-and-desktop-install
covers: [D6, D3]
after: [2]
hitl: false
risk: medium
---

# Release workflow ships onenote.mcpb, and the README gains it

## Description

Adds onenote.mcpb to the release workflow from entry 2's manifest: a pinned packer, the same exe bytes, its version from Directory.Build.props, its .sha256, and both verify steps. Adds the .mcpb route and the desktop-app purge steps to the README, using the install path from entry 2's findings. It makes 'For agents installing this' self-contained with absolute links, and drops 'recommended' from Claude Code.

## Acceptance Criteria

Verify: A release-candidate run attaches onenote.mcpb and its .sha256 and passes both verify steps; the README sections read correctly on GitHub.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: The packer version to pin, and whether the manifest schema has changed since entry 2.
