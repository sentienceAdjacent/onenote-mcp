---
id: 61
type: bug
title: "Restore doesn't check the styles it sent"
parent: none
covers: [R4]
after: [59]
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# Restore doesn't check the styles it sent

## Description

`restore_from_journal` re-reads the new page only to count binaries (`RestoredPage.Lost`), so a colour OneNote changed during the restore (dark mode, backlog 59) gives no warning (2026-12-03, measured: `#538135` restored as `#7BB955`, no warning). Lower priority once 59 is built, since 59 keeps restore's colours.

## Acceptance Criteria

Expected: after a restore, the server compares the restored page's text styles with the entry's, pairing Outlines and OEs by position (a restored page shares no IDs with the entry), and warns when a style differs.

Verify: unit tests on captured XML: a restored page whose one line came back with another colour warns once, naming the line's position; an identical page gives no warning.

## Boundaries

- Styles only; ink, images and files keep today's checks.
- Uses 60's colour comparison when that is built.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/RestoredPage.cs`: `Lost`; `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs`

## Notes

- Filed 2026-12-03 from spike 53. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`).
