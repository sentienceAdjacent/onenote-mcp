---
id: 34
type: bug
title: "A recording's Outline changes its hash on every read, so a write to that Outline is refused as stale"
parent: none
covers: [R3, R4]
after: []
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# A recording's Outline changes its hash on every read, so a write to that Outline is refused as stale

## Description

OneNote gives a `one:MediaFile` a new `pathCache` on every read. ElementHash excludes `pathCache` only on a `one:InsertedFile`, so a `one:MediaFile` inside an OE changes that OE's and its Outline's hash with no edit. Measured on 2026-11-28 (backlog 24, D184; one sitting, dev build 0.10.0-rc.1, a throwaway notebook): three reads 8 s apart with no edit differed only in `pathCache`, and the recording's OE and Outline hashes, and the `pageHash`, changed each time. A write to the recording's own Outline (`pathCache` and `pathSource` left out, one line of text changed) right after a fresh read answered `StaleWrite` naming that Outline; nothing was written. A title edit on the same page, same fresh basis, worked, and the other OEs' hashes didn't change, so only a write to the recording's own Outline is affected among the edits tried.

Who waits: anyone who edits the Outline that holds an audio recording.

## Acceptance Criteria

Expected: two reads that differ only in a `one:MediaFile@pathCache` give the same hashes, so a write to the recording's Outline on a fresh basis isn't refused as stale.

Verify: a unit test shows that two reads of a page that differ only in a `one:MediaFile@pathCache` give the same OE, Outline and page hash, and that the `one:MediaFile`'s other hashed attributes still change them; a test shows the read-back skips the same attribute as the hash (AD-7); AD-17 and the Deferred row say what was built; Phill's answer on a page-level `one:MediaFile` is a dated memlog line.

## Boundaries

- A write is never retried automatically (AD-7, AD-17).
- Only `one:MediaFile@pathCache` joins the exclusions; no other rule of ElementHash changes.
- No change to the file-path dialog for `pathCache` and `pathSource` (AD-7).

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-three-unverified-behaviours-reconnect-dropped-files-and-media-hashes-findings.md` — D184, the measurement
- `_bmad-output/initiative-onenote-mcp-v1/backlog/story-hash-page-level-images-ink-and-files.md` — backlog 5, the page-level hashes
- AD-17 (ElementHash) in the spine; `src/OneNoteMcp.Xml/ElementHash.cs` (`IsExcluded`), `src/OneNoteMcp.Xml/PageBasis.cs`

## Notes

- Filed 2026-11-28 from spike 24; Phill chose to file it and build it next session (Inbox, 2026-11-28).
- Open question: whether a page-level `one:MediaFile`, which has its own `objectID` but no element hash, then gets one. The 2026-11-19 departure (it isn't hashed) is pending Phill.
- Answered: yes, with `pathCache` excluded (Phill, Inbox, 2026-11-28). The page-level hash was built under this ticket; it settles the 2026-11-19 departure.
- Scope widened (Phill, Inbox, 2026-11-28): the `mediaLost` read-back warning, and the journal counting a `one:MediaFile` as uncopied. The Boundaries line that only the exclusion changes no longer bounds the ticket; a write is still never retried and the file-path dialog is unchanged.
