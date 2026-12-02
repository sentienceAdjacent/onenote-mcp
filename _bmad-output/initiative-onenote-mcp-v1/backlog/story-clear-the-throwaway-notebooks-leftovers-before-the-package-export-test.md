---
id: 58
type: story
title: "Clear the throwaway notebook's leftovers before the package-export test"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
---

# Clear the throwaway notebook's leftovers before the package-export test

## Description

`TheThrowawayNotebook_ExportsAsAPackage_WithNoRefusal` asserts the local throwaway notebook holds no protected section, but earlier probes left one (a locked, password-protected section) plus many old probe sections (2026-12-02, measured, serial run against v0.11.0-rc.1). The failure is the test's environment, not the export. Three other failures in that run came from locked protected sections the tests expected unlocked (L4 cloud, HierarchyReadTools over the MCP Test notebook, the Vault test): environment too.

## Acceptance Criteria

Expected: the package-export test runs against a throwaway with no protected section, and a pre-run checklist says which protected sections must be unlocked.

Verify: Phill removes (or moves out) the leftover protected and probe sections from the throwaway; the export test passes; the integration test notes list the sections to unlock before a full run (Vault, the locked probe section, the cloud protected section) and the quick-filing dialog step.

## Boundaries

- Phill does the OneNote side; agents don't touch OneNote.
- The test's no-protected-section assertion stays.

## References

- `tests/OneNoteMcp.Integration/PublishIntegrationTests.cs`: `TheThrowawayNotebook_ExportsAsAPackage_WithNoRefusal`
- `tests/OneNoteMcp.Integration/TestNotebook.cs` (throwaway adoption)

## Notes

- Filed 2026-12-02 from the serial integration run against v0.11.0-rc.1 (spike 46's findings doc, section on the integration run, on branch `spike/backlog-46-page-content`). Phill approved filing it (Inbox, 2026-12-02).
