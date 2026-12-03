---
title: 'Do font colours shift lighter on the first write?'
type: 'spike'
ticket: '53'
created: '2026-12-03'
status: 'in-progress'
route: 'oneshot'
route_source: 'auto'
review: ''
review_source: ''
lenses_ran: []
review_loop_iteration: 0
baseline_revision: '3f10c8037c00c12b30d8433a1fdbf37525fbaed5'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Question:** In spike 46, the coloured line on Text and Styles (box 3, `color:#538135`) read back as `#7BB955` after its first write and after restore, with OneNote in dark mode. Does it happen in light mode, does the read-back flag it, and what should we do about it (leave it, document it, or file a bug)?

**Approach:** Run the same small set of writes twice, with OneNote in dark mode (as now) and then in light mode (Phill switches it). Only the throwaway notebook is used; no product code changes. The findings note beside the ticket records each measurement and a recommendation for Phill.

</frozen-after-approval>

## Runs (each in dark mode, then light mode)

Everything goes through the dev server (main) on `MCP Test Throwaway Content`:

1. **The original case (dark only):** resend box 3 of Run › Text and Styles exactly as read (it reads `#538135` today, 2026-12-03). Record the colour read back, and whether the write warned `readBackDiffers`. Resend once more to see whether the colour stays.
2. **A new line:** on a new page, "Backlog 53 check (dark)" or "(light)", write lines styled `color:#538135`, `#FF0000`, `#000000` and `#7BB955`. Record each colour read back, and the warnings.
3. **Restore:** `restore_from_journal` of run 1's first journal entry (it holds `#538135`) gives a new page. Record its colour. In light mode this restores the same dark-mode entry, so the same stored XML goes through both modes.

**Phill's step between the modes:** switch OneNote to light mode (File › Options › General › Office Theme, and in OneNote's View tab, turn off Dark Mode if it shows). I'll ask in the Inbox, with the location tree, when the dark runs are done. Switch back whenever you like afterwards.

## Implementation Notes

Oneshot: no code. Output: `spike-do-font-colours-shift-lighter-on-the-first-write-findings.md` beside the ticket, with a table (mode × run × colour sent × colour read back × warning) and a recommendation, as a :::question for Phill. A findings doc is a planning doc, so it gets a Fable review (model fable, effort low) before it's final.

Clean-up: the new pages and restored pages stay in Run for Phill to delete.
