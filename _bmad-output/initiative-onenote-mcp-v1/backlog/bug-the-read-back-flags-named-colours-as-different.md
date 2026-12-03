---
id: 60
type: bug
title: "The read-back flags named colours as different"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# The read-back flags named colours as different

## Description

OneNote stores `color:#FF0000` as `color:red`, `#000000` as `black` and `#FFFFFF` as `white`, in light and dark mode (2026-12-03, measured, `MCP Test Throwaway Content`). The read-back compares the `style` attribute's text exactly (`PageWriteCheck.CompareAttributes`, `SameValue`), so the write warns `readBackDiffers` though the colour is the same. The warning says "OneNote didn't apply the attribute style", which is wrong here, and also for a colour that dark mode changed (backlog 59).

## Acceptance Criteria

Expected: the read-back compares `style` declaration by declaration, and colours by value (`red` = `#FF0000`, case ignored), so a named colour OneNote wrote back doesn't warn. A real `style` difference still warns, with wording that names the property that differs (for example "`color` sent `#538135`, read back `#7BB955`") instead of "didn't apply the attribute".

Verify: unit tests on `PageWriteCheck`: `#FF0000` vs `red`, `#000000` vs `black`, `#ffffff` vs `white` give no diff; `#538135` vs `#7BB955` gives one naming `color`; declaration order and spacing don't matter.

## Boundaries

- Only the read-back's `style` comparison and its warning text.
- Which other colour names OneNote writes is unknown: use the CSS named colours, and test the three seen.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `CompareAttributes`, `SameValue`
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: the `AttributeDiffers` warning text

## Notes

- Filed 2026-12-03 from spike 53. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`).
