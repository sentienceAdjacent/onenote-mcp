---
id: 66
type: bug
title: "create_section_group refuses a dot that rename accepts"
parent: none
covers: []
after: []
assignee: ""
refined: false
hitl: true
risk: low
severity: P3
estimate: ""
tracker_id: 233
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/233
tracker_status: backlog
---

# create_section_group refuses a dot that rename accepts

## Description

`create_section_group` refuses a name that contains a dot ('.'), but `rename_hierarchy_object` accepts the same name for a section group. The two tools should follow the same rule. Which rule is right (allow the dot in both, or refuse it in both) is for Phill to decide, after checking what OneNote itself allows.

## Reproduction

1. In an MCP Test notebook, call `create_section_group` with a name that has a dot, for example "A.B".
2. Actual: refused.
3. Create a group with a plain name, then call `rename_hierarchy_object` to "A.B". It is accepted.

Seen in the v0.12.0-rc.1 integration run (2026-12-04).

## Acceptance Criteria

Expected: both tools give the same answer for the same name.

Verify:
- A unit test shows create and rename agree on a name with a dot.
- A live check in an MCP Test notebook shows OneNote handles the name (hitl).

## References

- Name rules for hierarchy writes in the spine

## Notes

- Filed 2026-12-04, not scheduled before v1.0.0 (Phill, Inbox, 2026-12-04).
- Scheduled before v1.0.0 in the backlog review (Phill, Inbox, 2026-12-04).
