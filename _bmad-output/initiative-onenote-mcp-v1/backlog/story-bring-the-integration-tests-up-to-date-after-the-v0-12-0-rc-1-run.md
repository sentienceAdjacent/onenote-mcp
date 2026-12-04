---
id: 64
type: story
title: "Bring the integration tests up to date after the v0.12.0-rc.1 run"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# Bring the integration tests up to date after the v0.12.0-rc.1 run

## Description

The integration run against v0.12.0-rc.1 (2026-12-04) passed 646 of 690 tests. There was no product regression: the failures are tests that are out of date, plus one OneNote flake. This story fixes the tests. Phill chose this (Inbox, 2026-12-04).

- P7 (permanent delete test): it should expect `ReadNotGranted` first, then grant read in the temporary settings and expect success. This follows backlog 38 and AD-21.
- P4 and L10 (hierarchy and soft-delete tests): take the basis date from the settled-date helper, as P8 already does.
- Merge sections test: replace the fixed 2 second wait with a settle helper, and print the result code before the assert, so a failure says why.
- The hierarchy read test over MCP: allow the other locked sections. It wrongly expects the vault section to be the only locked one.

The cross-notebook merge error `0x8004201F` (three times) is a OneNote flake already seen in spike 3.1. It is not fixed here.

## Acceptance Criteria

Expected: the tests above match how the product behaves today, with no product code changed.

Verify: `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests` are green. The live rerun of these tests happens in the next sitting, not here.

## Boundaries

- Test code only. No product change.
- No live OneNote run in this story.

## References

- `tests/OneNoteMcp.Integration` (the permanent delete, soft delete, merge sections and hierarchy read test classes)
- Backlog 38 (read grants), AD-21

## Notes

- Filed 2026-12-04 from the v0.12.0-rc.1 integration run. The next sitting also covers quick filing (warn when the picker opens), the page move test, P5 and L9.
