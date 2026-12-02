---
id: 53
type: spike
title: "Do font colours shift lighter on the first write?"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
---

# Do font colours shift lighter on the first write?

## Description

A paragraph style `color:#538135` came back `color:#7BB955` after the first `update_page_content` of its box, and after `restore_from_journal`; later writes keep `#7BB955` (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code, one run). Inferred, not checked: OneNote's dark-mode colour adjustment (the PC runs OneNote in dark mode). The question: does the shift happen in light mode, and if it's dark mode, what should the server or the guide do about it?

## Acceptance Criteria

Verify: a findings note beside this ticket saying whether the shift happens with OneNote in light mode (the same page, first write and restore), whether the read-back flags it, and a recommendation (leave it, document it, or file a bug) for Phill to decide.

## Boundaries

- Throwaway notebook only (`MCP Test Throwaway Content`).
- No product code change in this spike.
- Phill switches OneNote's colour mode; the spike doesn't change OneNote's settings.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/PageWriteCheck.cs`: `CompareReadBack`, `CompareAttributes` and `StyleIsItsQuickStyle` (what the read-back compares in `style`)
- `src/OneNoteMcp.Xml/RestoredPage.cs`: `Build` (restore sends the stored XML as is)
- AD-4 (raw XML is the content contract) and AD-7 `PageWrite` read-back in the spine

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the colour change on first write and on restore, and later writes keeping it, once. Inferred: the dark-mode cause. Not recorded: whether the write warned `readBackDiffers` for it.
- OneMore (commit `ca4dab8`, 2026-12-02 review): TechNote "Colors" says the XML always holds light-mode colours and switching modes never rewrites it; a colour entered in dark mode is stored converted. `#538135` is in its palette table (`UI/ColorPicker/ColorPalette.cs`), and its dark-mode counterpart there is `#6CAA46`, not the `#7BB955` we read back, so a plain dark-mode swap doesn't explain it (read). Research note row 35.
