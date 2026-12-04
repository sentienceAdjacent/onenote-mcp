---
title: 'Clear the throwaway notebook's leftovers before the package-export test'
type: 'feature'
ticket: '58'
created: '2026-12-04'
status: 'built'
baseline_revision: '2a274c521bf010547b11cfccf6c60181c93a885c'
route: 'oneshot'
review: 'none'
---

## Intent

Clear the leftover protected and probe sections from the local throwaway notebook, and write down the pre-run checklist for a full integration run. Approved by Phill in the Inbox on 2026-12-04 (Q1 a: the checklist goes in a new `tests/OneNoteMcp.Integration/README.md`, linked from CONTRIBUTING.md; Q2 a: delete the 40 and 43 live-check pages first).

## Done

- `tests/OneNoteMcp.Integration/README.md` is the pre-run checklist: which notebooks must be open, the hand-made sections, which protected sections to unlock or lock, the throwaway with no protected section, the steps needed mid-run (the pause file, Vault-lock pauses, modal-dialog tests run alone, quick filing, showing a page), and OneNote's add-in password option. CONTRIBUTING.md links to it.
- The OneNote side, done by Phill: he emptied the throwaway notebook's recycle bin, which held the three locked protected sections that made the test fail, and is removing its 15 live probe sections.
- The 40 and 43 live-check pages in the test notebook were deleted through the server: five soft deletes and two permanent deletes in the protected probe section.

## Verification

2026-12-04, Phill present: the throwaway reads with no encrypted section, recycle bin included, and `TheThrowawayNotebook_ExportsAsAPackage_WithNoRefusal` passed when run alone (`ONENOTE_MCP_INTEGRATION=1`, `--filter`).

## Notes

- Ctrl+Alt+L locks every protected section, so the checklist says to unlock the others again after a Vault-lock pause.
- Found in passing: `permanently_delete_hierarchy_object` rejects a page basis that includes `elementHashes` with `InvalidArgument`, although its input schema lists the field. Passing `{lastModifiedTime, pageHash}` works.
