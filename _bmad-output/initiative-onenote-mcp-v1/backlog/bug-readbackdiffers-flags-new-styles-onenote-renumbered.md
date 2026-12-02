---
id: 44
type: bug
title: "readBackDiffers flags styles OneNote renumbered"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
---

# readBackDiffers flags styles OneNote renumbered

## Description

An `update_page_content` write that adds new `QuickStyleDef`s and new content using them succeeds, but warns `readBackDiffers` ("OneNote didn't apply the attribute quickStyleIndex") on every new OE whose index OneNote changed: about 50 warnings on one page (2026-12-01, measured once, local throwaway notebook, the formatting demo page Phill asked for). OneNote doesn't keep the sent indexes. It numbers new styles in the order the content first uses them (body text sent as 3 became 1, h1 sent as 1 became 2, h2 became 3), and each OE keeps the style it was sent with, matched by name. Existing styles too (spike 46, 2026-12-01, measured): on a hand-made page, the first write to a box, sending every line with the `quickStyleIndex` it was read with, made OneNote renumber the box's existing styles: 9 `readBackDiffers` ("didn't apply the attribute quickStyleIndex") and 27 changed element hashes, the same on an unchanged resend of that box and on Claude's "make this line bold" task. Later writes to the box were clean. So the write did what was asked, and the warnings say it didn't. A model reading them may think the write half-failed and send it again.

## Acceptance Criteria

Expected: `readBackDiffers` compares a `quickStyleIndex` by the style it names (the `QuickStyleDef` name, from the sent XML and the read-back), not by the raw index, so a renumbered style, new or existing, raises no warning and a real style change OneNote ignored still does.

Verify: unit tests on captured XML: new styles renumbered in first-use order, and existing styles OneNote renumbers on a first write, give no `readBackDiffers`; a changed `quickStyleIndex` on an existing OE that OneNote ignored still warns; an index naming no sent or existing style is handled as the plan decides. Live: the demo-page write from the notes, repeated on a new page, gives no `quickStyleIndex` warning.

## Boundaries

- No change to what is written; only the warning.
- Other read-back checks unchanged.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` (the read-back compare), `src/OneNoteMcp.Core/Results/ToolWarnings.cs`
- AD-7 `PageWrite` in the spine
- Backlog 36's finding: a `QuickStyleDef` sent at a used index changes nothing that exists, and gets a new index when new content uses it

## Notes

- Filed 2026-12-01 from the formatting demo page; Phill decided it is a bug and must be fixed before release (Inbox, 2026-12-01).
- TagDefs weren't renumbered in that write (sent 0–4, kept 0–4); whether they can be is open.
- Widened 2026-12-01 (Phill, Inbox) to existing styles, from spike 46's findings; this replaced a filed bug 54 that misread the same evidence as Claude rewriting the box.
