---
id: 61
type: bug
title: "Restore doesn't check the styles it sent"
parent: none
covers: [R4]
after: [60]
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# Restore doesn't check the styles it sent

## Description

`restore_from_journal` re-reads the new page only to count binaries (`RestoredPage.Lost`), so a colour OneNote changed during the restore (dark mode, ticket 59) gives no warning (2026-12-03, measured: `#538135` restored as `#7BB955`, no warning). Ticket 59 keeps restore's colours when its setting is on, so this is lower priority. It still matters with 59's setting off, and for any other style OneNote changes.

## Acceptance Criteria

Expected:

- After a restore, the server compares the restored page's text styles with **the XML it sent**, not with the journal entry. Restore sends `RestoredPage.Build`'s output, which drops HTML blocks, files without a cache copy and objects held by reference, and may be the retry without files (`RestoreFromJournalUseCase`, the first `UpdatePageContentAsync` and the retry; `RestoredPage.Build`).
- Outlines and OEs are paired by position: `Build` removes every `objectID`, so the restored page shares no IDs with what was sent. `PageWriteCheck`'s `Walk` and `CompareAttributes` could be reused for this.
- An OE count that differs within an Outline is reported, as the read-back's `OeCountDiffers` is, and its OEs aren't compared.
- The read-back's existing exemption holds: a `style` equal to its quick style isn't a difference (`StyleIsItsQuickStyle`).
- Colours are compared by value, using ticket 60's comparison.
- **Warning code:** reuse `readBackDiffers` or add one. A new code changes the result envelope (AD-9), a public contract (AD-14); the plan decides.
- **A protected entry:** messages carry counts only, never values or page content (`RestoreFromJournalUseCase`'s summary; AD-21).

Verify: unit tests on captured XML: a restored page whose one line came back with another colour warns once, naming the line's position; an identical page gives no warning; a style equal to its quick style gives none; an Outline with another OE count is reported once; a protected entry gets counts only; the comparison is against the retry's XML when the retry ran.

## Boundaries

- Styles only; ink, images and files keep today's checks.
- Colours inside the text (span HTML) aren't compared, as for `update_page_content` (spine AD-7 compares attributes, not text). Out of scope.
- Whether a restore ever meets named colours in practice is unknown (inferred: an entry holds what OneNote stored, which may already be `red`).

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/RestoredPage.cs`: `Build`, `Lost`; `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs`
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `Walk`, `CompareAttributes`, `StyleIsItsQuickStyle`
- Spine AD-7, AD-9, AD-14, AD-21; tickets 59 and 60

## Notes

- Filed 2026-12-03 from spike 53. `after: [60]` because it uses 60's colour comparison; 59 only lowers its priority. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`).
