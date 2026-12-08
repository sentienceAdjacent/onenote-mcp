---
tracker_id: 297
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/297
tracker_status: backlog
id: 6
type: story
title: "Guide, docs, permission-form wording and the 0.14 contract"
parent: epic-efficient-page-edits
covers: [P6]
after: [5]
hitl: false
risk: low
---

# Guide, docs, permission-form wording and the 0.14 contract

## Description

Updates the guide (plugin and guide-plugin copies), the README and the site pages features-and-limits, for-agents and permissions for the new tool and reads (change §4.9). Rewords the permission-form text so it says the form should appear in the chat and, if the user doesn't see it, to give the grant command: PermissionTools.cs:35 (request_permission's description), the copies in FormRouteWords.cs (lines 20, 24, 33, 38, 47, 56, 60, 64, 67, 74 as of 2026-12-07) and SKILL.md:34. Notes the wrong desktop update step (README l.277, l.423; site install/desktop-app.mdx and others) and fixes it once the real place is known. Checks the contract snapshot is 0.14.

## Acceptance Criteria

Verify: The named permission-form strings no longer state the form as shown and name the grant command; claude plugin validate --strict passes on the staged plugin; the guide, README and site name only shipped tools and options; the desktop update step is correct or still marked open.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-efficient-page-edits/epic-efficient-page-edits.md
- change proposal — _bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md, §4.9
- architecture — _bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md, AD-14

## Notes

- Added 2026-12-08 by the approved change "efficient page edits" (Phill).
- Unknown: The desktop app's real update step for the guide plugin (O4, tested separately).
