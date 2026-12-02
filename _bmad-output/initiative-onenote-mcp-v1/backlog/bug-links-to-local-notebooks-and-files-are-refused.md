---
id: 47
type: bug
title: "Links to local notebooks and files are refused"
parent: none
covers: [R4]
after: []
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# Links to local notebooks and files are refused

## Description

A line holding a link OneNote itself made to a local notebook or a file can't be changed, and its page can't be restored (2026-12-01, measured, local throwaway notebook `MCP Test Throwaway Content`, hand-made pages, server at v0.11.0-rc.1 with the spike branch's test code, one run). Hand-made links of the form `onenote:///C:/…/X.one#…` (links to a local notebook, section, page and paragraph) and `file:///C:/…/x.doc` make the HTML check refuse, with `InvalidArgument` ("new or changed text(s) whose HTML page writes don't accept yet"), any change to the `one:T` holding them: changing the line, or adding a copy of it. `restore_from_journal` of a page holding one is refused with `InvalidArgument` too. Web links (`https`, `http`) pass. So a page with an ordinary pasted link to another local page can't be edited on that line, and can't be undone from the journal.

OneNote's own section Copy also rewrites local `onenote:///` links to a relative form, `onenote:Section.one#…&base-path=…` (seen in the same sitting); the fix must handle both forms.

**Phill's decision (Inbox, 2026-12-01):** the fix allows links already on the page AND new links to local notebooks and files.

**Concern on record (Claude):** a planted `file:///` link opens the file when it is clicked. **Open option, for Phill to decide in the plan:** new `file:///` links get the same user confirmation dialog file paths already get.

## Acceptance Criteria

Expected: a `one:T` holding a local `onenote:` link (absolute `onenote:///…` or the relative `onenote:Section.one#…&base-path=…` form) or a `file:///` link can be changed, copied and added by `update_page_content`, and a journal entry holding one restores, under whatever confirmation the plan decides for new `file:///` links. Everything else the HTML allowlist refuses today stays refused.

Verify: unit tests on captured XML for each link form (local notebook, section, page and paragraph links, the relative copied form, `file:///`), each as an unchanged resend, a changed line, a new line, and a restore; plus the plan's confirmation rule for new `file:///` links. Live: on the hand-made links page in `MCP Test Throwaway Content`, change a line holding each kind, add one, and restore the page from the journal; each succeeds and the links still open the same target in OneNote.

## Boundaries

- Web, mail and cloud `onenote:` links keep today's rules; `one:HTMLBlock` stays refused.
- The other allowlist rules (tags, attributes, CSS, comments, entities) are unchanged here; equations are backlog 48.
- Whether new `file:///` links need the user's confirmation is Phill's call in the plan; the build doesn't decide it.
- `navigate_to_url`'s own refusal of local links (AD-7 `AppState`) is out of scope.

## References

- parent — none (standalone backlog leaf)
- `src/OneNoteMcp.Xml/HtmlStopgap.cs`: `IsRefused`, the `FileUrl` pattern, the `onenote:` allowlist pattern and the pattern that refuses an `onenote:` link naming a notebook file (`base-path`, a drive, `//`, `file:`)
- `src/OneNoteMcp.Xml/PageWriteScan.cs`: `HtmlProblems`, `HasRefusedHtml`
- `src/OneNoteMcp.Core/Writes/PageWrite.cs`: `UpdatePageContentWrite.CheckHtml` and `HtmlRefusal` (shared with restore)
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs`: `Gate`, which runs `HtmlRefusal` with no read to compare against
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (the description lists the three allowed link kinds)
- AD-7 `PageWrite` validation, "HTML" (the `one:T` allowlist) and "File paths are user-gated", in the spine

## Notes

- Filed 2026-12-01 from spike 46; Phill approved filing it (Inbox, 2026-12-01). Evidence: the spike's findings doc `spike-does-page-content-survive-edits-of-real-onenote-pages-findings.md` (beside the spike 46 ticket, on branch `spike/backlog-46-page-content`).
- Measured: the refusals and the passing web links above. Seen: OneNote's Copy rewriting local links to the relative `base-path` form. Inferred, not measured: an unchanged resend of such a line passes, because the HTML check skips text unchanged on the same OE (`PageWriteScan.HtmlProblems`).
- OneMore (commit `ca4dab8`, 2026-12-02 review): its TechNote "Hyperlinks" documents the local `onenote:///\\HOST\...\name.one#Page&section-id=…&page-id=…` form and `OneMore/Helpers/OneNoteLinkParser.cs` parses it; nothing on OneNote rewriting links on write, nothing on `file:///`. Research note row 33.
