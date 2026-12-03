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

OneNote stores `color:#FF0000` as `color:red` and `#000000` as `black`, in light and dark mode, and `#FFFFFF` as `white` (2026-12-03, measured, `MCP Test Throwaway Content`; `white` was measured in dark mode only). The read-back compares the `style` attribute's text exactly (`PageWriteCheck.CompareAttributes`, `SameValue`), so the write warns `readBackDiffers` though the colour is the same. The warning says "OneNote didn't apply the attribute style", which is wrong here, and also for a colour that dark mode changed (ticket 59).

## Acceptance Criteria

Expected:

- The read-back compares `style` declaration by declaration, and colours by value (`red` = `#FF0000`, case ignored), so a named colour OneNote wrote back doesn't warn.
- A real `style` difference still warns, with wording that names the property and both values (for example "`color` sent `#538135`, read back `#7BB955`") instead of "didn't apply the attribute". `ReadBackDiff` carries only the attribute's name today (`PageWriteCheck.cs`, the two `AttributeDiffers` adds in `CompareAttributes`), so its shape changes to carry the property and the two values.
- **Protected section without a read grant:** the read-back gives counts only (`PageWrite.ReadBackWarnings` → `CountsOnly`). The new text quotes values from the page, so it is withheld there; counts only, as today.
- **Every place that says "didn't apply"** is reworded to cover "changed" as well: `PageWrite.cs` (the `AttributeDiffers` warning and `CountsOnly`'s "attribute(s) OneNote didn't apply"), `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (its description), `src/OneNoteMcp.Core/Results/ToolWarnings.cs` (`ReadBackDiffers`'s comment), `PageWriteCheck.cs` (`ReadBackDiffKind.AttributeDiffers`'s comment), and the guide skill (`plugin/skills/guide/`).
- **Edge cases, defined by the plan and tested:** a declaration only on one side; a property listed twice; values that are neither hex nor a name (`automatic`, `rgb()`, 3-digit hex).

Verify: unit tests on `PageWriteCheck`: `#FF0000` vs `red`, `#000000` vs `black`, `#ffffff` vs `white` give no diff; `#538135` vs `#7BB955` gives one naming `color` and both values; declaration order and spacing don't matter; the edge cases above give what the plan decides. A unit test on `PageWrite` with no read grant: counts only, no values.

## Boundaries

- Only the read-back's `style` comparison, its diff shape and its warning text.
- Which other colour names OneNote writes is unknown: use the CSS named colours, and test the three seen.
- Colours inside the text (span HTML) aren't compared, by `update_page_content` or by restore: the read-back compares attributes, not text (spine AD-7; `PageWriteCheck`'s `CompareAttributes`). A span colour OneNote changed gives no warning. Out of scope here.
- **The same bug next door, in or out is the plan's call:** `StyleIsItsQuickStyle` (the `color` vs `fontColor` check) and `SameQuickStyle` compare colours as text, ignoring case, so `red` vs `#FF0000` would differ there too. Recommended: in, using the same colour comparison.

## Prerequisite: spine note

Spine AD-7 lists the read-back's ratified normalisations (numbers and booleans; Phill, 2026-11-27, backlog 22). Comparing `style` per declaration and colours by value is a new one, to be recorded there.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `ReadBackDiff`, `CompareAttributes`, `SameValue`, `SameQuickStyle`, `StyleIsItsQuickStyle`
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `ReadBackWarnings`, `CountsOnly`
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs`, `src/OneNoteMcp.Core/Results/ToolWarnings.cs`
- Spine AD-7

## Notes

- Filed 2026-12-03 from spike 53. Evidence: spike 53's findings `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` (beside the spike 53 ticket, on branch `spike/backlog-53-font-colours`).
