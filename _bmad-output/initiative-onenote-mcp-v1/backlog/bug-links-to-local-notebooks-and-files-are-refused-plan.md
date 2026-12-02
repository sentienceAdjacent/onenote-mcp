---
title: 'Links to local notebooks and files are refused'
type: 'bugfix'
ticket: '47'
created: '2026-12-02'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick', 'security']
review_loop_iteration: 0
baseline_revision: '57cd9f0e5ee9ce0f34d17a1b336cf48d5e53e994'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The HTML allowlist refuses every link to a local notebook (`onenote:///C:/…/X.one#…`, and the relative `onenote:Section.one#…&base-path=…` form OneNote's section Copy writes) and every `file:///` link. So a line holding a link OneNote itself made can't be changed or copied, and its page can't be restored from the journal (spike 46, measured 2026-12-01). Phill decided: allow links already on the page and new local-notebook and file links.

**Approach:** Widen `HtmlStopgap`'s link rules to accept local-drive `onenote:` links (absolute and relative `base-path` forms) and local-drive `file:///` links, keeping every other check (control characters, entity-decode stages, traversal, hidden parameters, `HTMLBlock`). The open questions below set which targets count as local and whether new `file:///` links need the user's confirmation.

## Boundaries & Constraints

**Always:** the same rules in `update_page_content` and `restore_from_journal` (shared `HtmlRefusal`); web, mail and cloud `onenote:` links unchanged; the existing security tests in `PageWriteSecurityTests` keep passing except the ones this ticket deliberately reverses, each replaced by a test stating the new rule.

**Never:** allow `one:HTMLBlock`, other tags, attributes, CSS or comments beyond today's; touch `navigate_to_url`'s refusal of local links; follow or open any link.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Local notebook link, changed line | `onenote:///C:/Users/…/Notebook/Section.one#Page&section-id={…}&page-id={…}` | Written | none |
| Relative copied form | `onenote:Section.one#Page&section-id={…}&base-path=C:/…/Notebook` | Written | none |
| File link, changed line, link already on the page | `file:///C:/…/x.docx`, same href in the read | Written, no dialog | none |
| New file link | `file:///C:/…/x.docx` not on the page | Confirmation dialog; declined → WriteNotGranted | dialog |
| Network target | `onenote:///\\host\share\…`, `file://host/…`, `base-path=\\host\…` | Allowed; new ones need the confirmation dialog | dialog |
| Restore of a page holding local links | journal entry with the links above | Restored (no dialog step in restore) | none |
| Bypass attempts | entity- or percent-encoded `file:`, control characters, `..`, hidden parameters | Refused as today | `InvalidArgument` |

**Decisions (Phill, Inbox, 2026-12-02):**
- Q1: network shares count too: `onenote:` and `file:` links to UNC/network targets are allowed (Claude's concern on record: clicking one makes Windows contact that server and can send the user's sign-in).
- Q2: a new `file:///` link (an href not already on the page read) needs the user's confirmation, through the same dialog new file paths get; restore never asks.
- Q3: any new link whose target is a network share, `file:` or `onenote:`, also needs that confirmation; a new local-drive `onenote:` link never asks.
- Plan approved ("Approve and continue").

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/HtmlStopgap.cs` -- `IsRefused(string)` (:99) refuses any `file:` anywhere via `FileUrl` (:39, :110); `IsAllowedUrl` (:159-178); `IsAllowedOneNoteLink` (:195-222) with `OneNoteLink` (:66), `OneNotePathMarker` (:73, refuses `base-path`, `//`, `file:`, `..`, drive letters), `OneNoteParameter` (:77), host check (:229).
- `src/OneNoteMcp.Xml/PageWriteScan.cs` -- `HtmlProblems` (:159-170, unchanged texts on the same OE are skipped), `NewFilePaths` (the path-dialog scan; extend for new `file:///` hrefs if Q2 says dialog).
- `src/OneNoteMcp.Core/Access/FilePathGate.cs` `Canonical` -- refuses UNC, mapped network, device, relative paths; reuse for `file:///` targets.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `CheckHtml` (:662), `HtmlRefusal` (:675-693), `RefusedHtmlUserAction` (:452), `Unconfirmed` (:696-712, the path dialog).
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs` `Gate` (:302-319) -- same `HtmlRefusal`, no dialog step.
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` :35 -- the description's list of allowed links.
- `tests/OneNoteMcp.Tests/PageWriteSecurityTests.cs` -- `file:` refusals (:225-227, :266), local/relative/network `onenote:` refusals (:269-310).
- Spine AD-7 "HTML" (:247-250), "File paths are user-gated" (:239-246), restore rule (:475-476).

## Tasks & Acceptance

**Execution:**
- [x] `HtmlStopgap.cs` -- accept local-drive `onenote:` absolute and relative forms and local-drive `file:///` links (local drives and network shares); keep all decode-stage and bypass checks
- [x] `PageWriteScan.cs` / `PageWrite.cs` -- per Q2: new `file:///` targets (not already an href on the page read) and new network-share `onenote:` targets go through the existing confirmation dialog (a link-specific canonical form: `FilePathGate.Canonical` refuses UNC today, so network targets need their own normalisation, not that gate's refusal); restore allows them
- [x] `PageWriteSecurityTests.cs` + new tests -- every matrix row; reverse only the refusals this ticket allows
- [x] tool description, `RefusedHtmlUserAction`, guide (`plugin/skills/guide/references/page-writes.md`), spine AD-7 HTML and file-path bullets

**Acceptance Criteria:**
- Given the Links page in "Run", when a line holding each local link kind is changed, a copy added, and the page restored from the journal, then each succeeds and the link still opens its target in OneNote (Phill clicks one of each).

## Implementation Notes

- `HtmlStopgap.LocalLink` takes the new forms before the old backslash refusal: `file:///X:/…` and `file://host/share/…` (no backslash, `&`, query or fragment); `onenote:///` + a drive or `\\host\share` path (either separator) with an optional fragment of a title or OneNote parameter then OneNote parameters only (no `base-path`); the relative `onenote:<relative>#…&base-path=<drive or UNC>` form with exactly one `base-path`. The value must be sent exactly (nothing stripped); paths decode in one round, keep their separators, and have no empty/`.`/`..` segment or `: ? # * " < > |`/control. A host is ASCII letters, digits and hyphens in dot-separated labels (so dotted names and IPv4 addresses pass, and are dialog-gated as network shares); `@`, a port, and the `?` or `.` of a device path are refused. Drive letters are ASCII only (no Kelvin sign), and a target with a control, invisible or text-direction character is refused in every link. Fragment-only `onenote:#…&base-path=…` stays refused.
- The text-level `file:` refusal became a count check: at every decoding stage, every `file:` must sit in an `a` href, as both the tokenizer and the plain scan count them.
- New-link gating (Q2, Q3): `PageWriteScan.NewLinkTargets` (page-wide, by kind and decoded path, case-insensitive; all new without a read grant; the read side counts only real `a` hrefs in the HTML as returned, `HtmlStopgap.ReadLinkTargets`, never escaped text) and `LinkTargetGate` (file links, UNC `onenote:` links and `onenote:` links to a drive not known to be local ask, failing closed when the drive type can't be read, and the dialog marks such a drive "(network drive)"; local-drive `onenote:` never). They ride `FilePathsUnconfirmed` (new `Links`) into the same dialog, whose text names each target and warns about network sign-in; step 4 re-checks. A target with hidden characters is refused by the HTML check (`InvalidArgument`, `RefusedHtmlUserAction`); `LinkUserAction` stays as a backstop in the gate.
- Reversed tests: `onenote:///C:\x\s.one#p` moved from refused to allowed; `AnExistingTextWithALocalLink_…` second half now expects the write with no dialog; `HtmlProblems_…`'s fixture link became an `img` (still refused).

### Live acceptance check (2026-12-02, onenote-dev on this branch's build, "Links" page in "Run")
- Lines holding each local link kind changed (absolute onenote:///, both relative base-path forms, file:///): ok, no dialog. A copy of the absolute link added: ok, no dialog. A new file:/// link (C:\Windows\win.ini): the confirmation dialog asked, Phill accepted, written. Restore of the page from the journal: ok as a new page; OneNote rewrote the relative base-path links there to absolute onenote:///C:\… form (seen in Phill's screenshot). Phill clicked the links on both pages: all open their targets.

## Plan Change Log

## Review Triage Log

### Pass 1 (quick + security lenses, Fable on the spine, 2026-12-02)

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | Live-page hrefs in tests hold a real file name and a Cloudflare account ID | high | patch | Copied from the main session's capture; never committed (branch had no commits) |
| 2 | Read-side LinkTargets decodes up to 5 rounds: escaped link text counts as an existing link, new link skips the dialog | medium | patch | Verified by the security lens on a scratch build (3 repros) |
| 3 | IgnoreCase drive/host regex accepts the Kelvin sign as k | medium | patch | Verified: onenote:///K:/… (U+212A) allowed as local |
| 4 | IsNetworkDrive fails open for links | medium | patch | Returns false on exceptions; was harmless for the path gate |
| 5 | Mapped-drive link shown with no network hint | low | patch | ElicitationGrantPrompt text mentions only \\server |
| 6 | Invisible/bidi characters refused only on new targets | low | patch | LocalLink checks char.IsControl only |
| 7 | Step 1 vs step 4 "already on the page" may differ | maybe-false | patch (verify) | Fable read; to settle with a test |
| 8 | Local path that is a junction to a share skips the dialog | low | defer | Needs link resolution per click target; rare; deferred-work entry |
| 9 | Doc comment backslashes; plan note on hosts | low | patch | — |
| 10 | Spine: restore exception unnamed, hidden-char sentence too broad, memlog entry, two file: rules missing | low | Fable findings → Phill | — |

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
