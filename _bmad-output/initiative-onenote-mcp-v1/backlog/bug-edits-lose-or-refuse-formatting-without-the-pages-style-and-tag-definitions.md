---
id: 45
type: bug
title: "Edits lose or refuse formatting without the page's style and tag definitions"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# Edits lose or refuse formatting without the page's style and tag definitions

## Description

`update_page_content` sends the lines it is given with their `quickStyleIndex` and `one:Tag` references, but not the page's `one:QuickStyleDef` and `one:TagDef` elements they point at, unless the model adds them. The tool's description says nothing about this. Two results, both measured:

- **Tags are refused.** An Outline sent back exactly as read, with an OE carrying a `one:Tag` and no matching `one:TagDef`, fails with `InvalidXml` (0x80042001) (2026-12-01, the formatting demo page; then spike 46: every write on the Tags page, numbered lists from 5, a bulleted to-do list, table cells; Claude tasks t02, t03, t13). With the `TagDef` added, the same write goes through.
- **Styles are silently reset to Normal.** Spike 46's task t07 ("make the line in the Citation style bold") sent the text page's first box with the style indexes it read and no `QuickStyleDef`s. After the write, every line in the box was Normal: 10 lines in 10 named styles before, all `p` after (snapshots, measured 2026-12-02). The only sign was 9 `readBackDiffers` warnings. The matrix's unchanged resend of that box did the same. Tasks t08 and t11 then failed because the styles were gone.

Inferred, not yet tested live: OneNote resets a line to Normal when the write lacks its `QuickStyleDef`.

## Acceptance Criteria

Given a page read by `get_page_content`, when the model sends any of its Outlines back (unchanged, with an edited line, or with a new line) without the page's `QuickStyleDef`s and `TagDef`s, then the write succeeds, every line keeps its named style and tags, and no `readBackDiffers` is raised for them.

Expected design (the plan confirms it): the server adds to each write the page's `QuickStyleDef`s and `TagDef`s that the sent content references and the sent XML lacks, taken from the read it already makes before writing (step 3). A definition the model does send is kept as sent. An index the page doesn't define is refused before COM with a message naming the missing definition.

Verify: first a live check that settles the inferred cause (one box sent with and without its `QuickStyleDef`s). Unit tests on captured XML: definitions added for referenced indexes only; sent definitions untouched; an undefined index refused. Live, on a fresh copy of spike 46's Originals: the text page's styled box (unchanged resend and a bold edit) keeps all its styles; on the Tags page, an unchanged resend, an edit of one tagged line and a new tagged line succeed with tags intact; tags nested in lists and table cells, a custom tag, and two tags on one line too. Rerun spike 46's Claude tasks t02, t03, t07, t08, t11 and t13. The guide maps the names OneNote shows (Quote, Code, Citation, Heading 1–6, Normal, Title) to `QuickStyleDef` names, `blockquote` included (today it names neither; this was 55's remaining point).

## Boundaries

- The page's existing definitions are never changed; backlog 36's finding (a definition sent at a used index changes nothing that exists) holds.
- Protected sections without a read grant keep AD-17's rules: there is no read to take definitions from, so the guide's "send the definitions you use" stays for that case.
- 44 (renumbering warnings for new styles) is separate.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` (step 3 read and the write); `src/OneNoteMcp.Xml/PageWriteCheck.cs`; `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description)
- `plugin/skills/guide/SKILL.md` (Page XML) and `references/page-writes.md`
- AD-7 `PageWrite` in the spine
- Spike 46's findings doc, its correction of 2026-12-02
- OneMore (commit `ca4dab8`): `OneMore/Models/Page.cs` `OptimizeForSave` and `AddTagDef`, `OneMore/OneNote.cs:2032`; research note row 31

## Notes

- Filed 2026-12-01 from the formatting demo page; Phill decided it is a bug and must be fixed before release (Inbox, 2026-12-01).
- Widened 2026-12-02 (Phill, Inbox) to style definitions, from the t07 correction; the first fix of the round (Phill's order: 45, 44, 51, 56, 47, 48, 49, 50, 52, with 53 alongside). This replaced 55, withdrawn.
- OneMore lesson: it always sends the page's `QuickStyleDef`s and `TagDef`s with every write, and adds a tag's definition in the same write as the tag (next free index, `max+1`).
- Only two captured fixture pages hold a tag, and no integration test writes to a tagged or styled block.
