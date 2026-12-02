---
id: 56
type: bug
title: "Permanently deleting a recycled section is refused as a stale write"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# Permanently deleting a recycled section is refused as a stale write

## Description

`permanently_delete_hierarchy_object` on a section already in the recycle bin fails with `StaleWrite` (2026-12-02, measured, integration test `P8_RecycledSection_Publishes_ThenLeavesTheRecycleBin`, v0.11.0-rc.1, serial run, and again run alone). The test passed in the 2026-11-15 sitting, so this is likely a regression (inferred). The basis is the section's date read after the soft delete; the tool's own re-read seems to see a different date for the recycled section (inferred, not yet traced).

## Acceptance Criteria

Expected: a recycled section with an unchanged basis is backed up, published and removed from the recycle bin, as on 2026-11-15.

Verify: `P8_RecycledSection_Publishes_ThenLeavesTheRecycleBin` passes alone and in a serial run; a unit test pins whatever date or ID mismatch caused the refusal.

## Boundaries

- A truly changed recycled section must still be refused as stale.
- Don't loosen the basis check to make the test pass; find what moved.

## References

- `tests/OneNoteMcp.Integration/PermanentDeleteIntegrationTests.cs`: `P8_RecycledSection_Publishes_ThenLeavesTheRecycleBin`
- The permanent-delete write and its basis check (AD-7, AD-17 in the spine)
- git history between the 2026-11-15 sitting and v0.11.0-rc.1

## Notes

- Filed 2026-12-02 from the serial integration run against v0.11.0-rc.1 (spike 46's findings doc, section on the integration run, on branch `spike/backlog-46-page-content`). Phill approved filing it (Inbox, 2026-12-02).
- Measured: two failures (serial run and alone).
