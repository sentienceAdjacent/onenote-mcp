---
id: 67
type: bug
title: "A local link that is really a junction to a network share skips the link dialog"
parent: none
covers: []
after: []
assignee: ""
refined: false
hitl: true
risk: medium
severity: P2
estimate: ""
tracker_id: 234
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/234
tracker_status: backlog
---

# A local link that is really a junction to a network share skips the link dialog

## Description

A new `onenote:` or `file:` link whose path is on a local drive is treated as local, so the confirmation dialog for network links is skipped. When that path is (or passes through) a junction or symbolic link that points to a network share, the link really reaches the network, and the user is never asked. `LinkTargetGate` decides by the drive letter's type alone (`DriveInfo.DriveType`); `FilePathGate.Canonical` resolves links for file paths, but the link gate doesn't use it.

## Reproduction

1. On a local drive, make a folder junction or symbolic link that points to a network share.
2. In an MCP Test page, add a `file:` link through that local path with `update_page_content`.
3. Actual: no confirmation dialog; the link is written as local.

Found by the quick review of backlog 47 (2026-12-02).

## Acceptance Criteria

Expected: a link whose path resolves through a junction or symbolic link to a network location asks, as a network link does. A path that can't be resolved asks too (fails closed, as the drive check does today).

Verify:
- Unit tests: a local path through a link to a UNC target asks; a plain local path doesn't; a path that can't be resolved asks.
- A live check with a real junction to a share shows the dialog (hitl).

## References

- `src/OneNoteMcp.Core/Writes/LinkTargetGate.cs` (`IsNotLocalDrive`)
- `FilePathGate.Canonical`
- `deferred-work.md`, "Backlog 45 style and tag definitions (2026-12-02)" section, backlog 47 note

## Notes

- Filed 2026-12-04 from the backlog review; scheduled before v1.0.0 (Phill, Inbox, 2026-12-04).
