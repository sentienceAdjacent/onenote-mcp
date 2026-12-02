---
id: 57
type: story
title: "Run the integration tests one at a time"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# Run the integration tests one at a time

## Description

xUnit runs test classes in parallel by default, and the integration project never turns it off. Classes then clash over the same OneNote and test notebooks: the first v0.11.0-rc.1 run failed widely, and the serial run (`-- xUnit.ParallelizeTestCollections=false`) gave 617 passed, 8 failed (2026-12-02, measured). Two of those 8 (P4 and the cross-notebook merge) passed when rerun alone, so some flakiness may remain.

## Acceptance Criteria

Expected: `ONENOTE_MCP_INTEGRATION=1 dotnet test tests/OneNoteMcp.Integration` runs serially with no extra arguments.

Verify: the integration project turns off parallel collections (for example an `xunit.runner.json` copied to the output, or an assembly attribute); the test log shows one test running at a time; the unit test project is unchanged.

## Boundaries

- Integration project only; unit tests keep running in parallel.
- No test changes beyond the setting.

## References

- `tests/OneNoteMcp.Integration/OneNoteMcp.Integration.csproj`
- CLAUDE.md "Build, test, run" (the integration command)

## Notes

- Filed 2026-12-02 from the serial integration run against v0.11.0-rc.1 (spike 46's findings doc, section on the integration run, on branch `spike/backlog-46-page-content`). Phill approved filing it (Inbox, 2026-12-02).
