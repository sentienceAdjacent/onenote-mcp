---
id: 70
type: bug
title: "A timer test of left-over write records fails now and then in CI"
parent: none
covers: []
after: []
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# A timer test of left-over write records fails now and then in CI

## Description

`PendingWritesTests.AnOwnRecordThatCantBeDeleted_IsRetriedOnATimer_WithoutAnotherWrite_AndStopsBlocking` (tests/OneNoteMcp.Tests/PendingWritesTests.cs, from backlog 31) failed once in CI on 2026-12-06, on a commit that changed only docs (run 47661234739, attempt 1, branch story/254-permission-form). The same commit passed in the PR's own run and on the rerun.

The failing line is 414, `Assert.False(File.Exists(path))`: the other process already saw the record as no longer blocking (line 413 passed), but the file still existed when checked.

Inferred, not tested: either the code clears the blocking state before the delete has finished, or Windows had the delete pending (another handle, such as the indexer or antivirus, still open) when `File.Exists` ran. The fix is to find which, then make the test wait for the file to go too, or change the order in the code if the state is cleared too early.

## Acceptance Criteria

Verify: the cause is named in the plan; the test passes 200 runs in a row locally (`dotnet test --filter` in a loop) and in CI.

## Notes

- GitHub: #263.
- Filed 2026-12-06 at Phill's say-so (Inbox).
- Unknown: whether the product code (not just the test) has the race.
