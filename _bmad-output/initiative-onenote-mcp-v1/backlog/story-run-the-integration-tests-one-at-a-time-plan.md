---
title: 'Run the integration tests one at a time'
type: 'feature'
ticket: '57'
created: '2026-12-04'
status: 'built'
baseline_revision: '2a274c521bf010547b11cfccf6c60181c93a885c'
route: 'oneshot'
review: 'none'
---

## Intent

Turn off xUnit's parallel test collections in the integration project only, so the classes stop clashing over the one OneNote. Approved by Phill in the Inbox on 2026-12-04, together with 58.

## Done

- `tests/OneNoteMcp.Integration/xunit.runner.json` sets `parallelizeTestCollections: false`. The csproj copies it to the output folder. The unit tests are unchanged.

## Verification

2026-12-04, measured with `diagnosticMessages` on in a copy of the output folder: xUnit's start line reads `parallel mode = none` with the file, and `parallel mode = collections [16 threads]` with the setting flipped. The offline run gave 692 tests, 140 skipped, 0 failed. The build is clean with `-warnaserror`.
