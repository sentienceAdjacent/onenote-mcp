---
title: 'Line breaks inside tags and existing links no longer refuse a write'
type: 'bugfix'
ticket: '2'
created: '2026-12-07'
status: 'built'
live_check: 'pending'
baseline_revision: '667cde334e4d98ecb0dd7bf8d282c43addca50c4'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** OneNote returns `one:T` HTML with line breaks inside tags (`<span\nstyle='…'>`), so a caller who resends an unchanged line on one line makes it look changed, and an unchanged-looking line holding OneNote's own refused link form (`onenote:#…&amp;base-path=…`) is refused. Editing any other part of a line that holds such a link is refused too.

**Approach:** (spine AD-7, change §4.4, Q7/Q8) A `one:T` also counts as unchanged when, on the same OE `objectID`, its HTML equals the read's after whitespace runs inside start tags are collapsed to one space, where both tag scans agree. An `onenote:` href equal to a real link's href in the same OE on the read passes the link-form check; every other check, hidden-character refusal included, still applies.

## Boundaries & Constraints

**Always:** bytes sent are never changed; exact equality stays "unchanged" (today's rule); without a read grant nothing is unchanged or existing; step 4's re-check uses the same code (`PageWrite.HtmlRefusal` with step 3's read); a refused text still reports its cause (#265).

**Never:** no change to the path/link dialog (`NewLinkTargets`, `LinkTargets`), `HTMLBlock` keys, hierarchy writes or COM; no live OneNote run in this build; no real notebook data in fixtures.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Resent on one line | read `<span\nstyle=…>` + `<a\nhref="onenote:#…&amp;amp;base-path=…">`, sent with spaces, same OE | passes (0 refused) | none |
| Link line edited | same OE, link kept, other text changed | passes | none |
| Link moved | same href sent in another OE | refused, OneNoteLinkForm | InvalidArgument |
| New disallowed link | different `onenote:#…&base-path=` href in same OE | refused | InvalidArgument |
| Existing link with control/Cf char | read and sent both hold U+0001/U+202E in href, text edited | refused | InvalidArgument |
| No read grant | readXml null | every text counts as new | as today |
| Scans disagree | quoted `>` in a start tag, whitespace differs | counts as changed | as today |
| Equation text unchanged | exact equality | unchanged | none |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/HtmlStopgap.cs` -- `Tokenize` (:932) HTML5-style scan, returns start tags only; `NaiveTags` (:906) regex `NaiveTag` start tags; `Refusal(string)` (:166) → `RefusalOfText` → `RefusalOfStage` → `Refusal(Tag)` (:444, href check :477 via `IsAllowedUrl`); `ReadLinkTargets` (:304) is the read-side "both scans" pattern to mirror; `TrimmedUrl`, `HasHidden`, `FullyDecoded`, `Stages` to reuse.
- `src/OneNoteMcp.Xml/PageWriteScan.cs` -- `HtmlScan` (:250) and `TextKey` (:335): the unchanged-text exemption and per-text `Refusal`; `HtmlRefusalCause` enum (:30).
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `HtmlRefusal` (:730) caller; no change needed. :574 calls `HtmlProblems(xml, null)` (unchanged behaviour).
- `tests/OneNoteMcp.Tests/PageWriteSecurityTests.cs` :933 existing HtmlProblems test style; `FakeGateway.ReadFixture("synthetic/…")` loads fixtures.
- Evidence: `tests/OneNoteMcp.Tests/Fixtures/mcp-test/page/nested-Basic.xml` (captured from the test notebook) holds `<span\nstyle='font-weight:bold'>`: the break replaces the space between tag name and first attribute.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/HtmlStopgap.cs` -- add `ComparableText(string) : string?` (whitespace runs outside quoted values inside start tags → one space, null when the two scans' start-tag spans differ or on regex timeout); let `Tokenize` report start-tag spans; add `ReadHrefs(string)` (raw `onenote:` href values of `a` tags both scans see); add `Refusal(string, IReadOnlyCollection<string> existingHrefs)` threading per-stage existing values into `Refusal(Tag)`, which skips `IsAllowedUrl` for a matching href but refuses a hidden character (OneNoteLinkForm).
- [x] `src/OneNoteMcp.Xml/PageWriteScan.cs` -- `HtmlScan`: exempt on exact key or normalised key; build objectID → read hrefs and pass the sent T's OE set to `Refusal`.
- [x] `tests/OneNoteMcp.Tests/Fixtures/synthetic/line-breaks-in-tags-Basic.xml` -- synthetic page modelled on the captured form.
- [x] `tests/OneNoteMcp.Tests/HtmlUnchangedTextTests.cs` -- the matrix rows above plus unit tests of `ComparableText`.

**Acceptance Criteria:**
- Given the fixture page resent with its tags on one line, when `HtmlProblems(sent, read)` runs, then it is (0, 0).
- Given the matrix's refusal rows, when checked, then each is refused with a cause.
- Given `dotnet build OneNoteMcp.slnx -warnaserror` and `dotnet test tests/OneNoteMcp.Tests`, then both pass.

## Implementation Notes

- `HtmlStopgap`: `Tokenize` gained optional `startTags` and `quotedValues` span lists; `ComparableText`, `ReadHrefs`, `Refusal(string, IReadOnlyCollection<string>)` added; `Refusal(string)` now delegates with no existing hrefs. An existing href (per decoding stage, decision 5) skips `IsAllowedUrl` and is refused as `OneNoteLinkForm` when `HasHiddenInLink` finds a hidden character after `TrimmedUrl`, in its fully percent-decoded form, or it doesn't stop decoding (decision 6).
- `PageWriteScan.HtmlScan`: `TextKey` became `OeId`; exact key or `ComparableText` key exempts; per-OE read hrefs go to `Refusal`.
- Not in the code map: `OneNoteMcp.Xml.csproj` gained `InternalsVisibleTo OneNoteMcp.Tests` (as Core and Com have) so the tests reach the internal `HtmlStopgap`; `Fixtures/manifest.json` gained the new fixture's entry (`FakeGatewayTests.Manifest_EveryFileExists_AndEveryFileIsListed` requires it). The fixture is CRLF, like the captured `nested-Basic.xml`.
- Verified 2026-12-07: `dotnet build OneNoteMcp.slnx -warnaserror` 0 warnings 0 errors; `dotnet test tests/OneNoteMcp.Tests` 6657 passed, 4 skipped, 0 failed. Disabling the hidden-character check made the 4 hidden-character cases fail (reverted).

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens; 2 findings: high 0, medium 0, low 2, false 0, maybe-false 0):

| # | Finding | Verdict | Route | Evidence / action |
|---|---------|---------|-------|-------------------|
| 1 | Story's real-page capture not done; fixture is hand-written; a test name calls it "captured" | low | patch + pending live check | The build may not touch OneNote (hard rule), so the capture is the pending live check in Verification. Patched: test renamed to `Fixture_HoldsTheLineBreakFormSeenInNestedBasic_AndTheRefusedLinkForm`. |
| 2 | Spine/change say "inside a tag"; code collapses start tags only (and not inside quoted values) | low | defer | Deliberate decisions 2 and 3: refuses more, never less; no sample shows breaks in end tags or values. Deferred: reconcile the spine wording with the live capture. |

## Design Notes

Decisions (b293, 2026-12-07; plan pre-approved by Phill for tonight, no one to ask):

1. **No live capture.** The build may not touch OneNote. The line-break form comes from the captured fixture `mcp-test/page/nested-Basic.xml` (`<span\nstyle='font-weight:bold'>`: LF in place of the space after the tag name). The new fixture is synthetic, built on that form, with an `<a\nhref="onenote:#…&amp;amp;base-path=https://…">` link. Recorded line-break form: **between tag name and first attribute, LF (CRLF in the file, LF after XML parsing)**. Confirming it on a real page with a link is the pending live check.
2. **Whitespace only outside quoted values.** The spine leaves a break inside a quoted value to be worded from a sample; there is none, so a quoted value compares exactly (refusing more is the safe failure). If the live check finds breaks inside long href values, that is a follow-up.
3. **Start tags only.** `NaiveTags` never sees end tags, so the scans can't agree on them; end tags compare exactly.
4. **Exact equality stays unchanged.** Disagreeing scans only remove the normalised match; texts with equations (whose inner tags only the plain scan sees) keep today's behaviour.
5. **Existing href per decoding stage.** At text stage k a sent href matches when it equals the read raw href decoded k times (clamped to its last stage), so "equals" is as-read, before the entity stages.
6. **Hidden-character check on existing links:** `HasHidden` on each stage of the value after `TrimmedUrl`, and on its fully percent-decoded form (undecodable → refused); cause `OneNoteLinkForm`.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (live, hitl, pending for the main session):**
1. On a test-notebook page, add a line with bold text and a pasted OneNote page link (cloud notebook, so it reads as `onenote:#…&base-path=…`), and a second long link.
2. `get_page_content`; record exactly where OneNote put line breaks inside `<a`/`<span` tags (between attributes, or inside a quoted value such as a long href).
3. Resend the Outline with those tags on one line: expect success, no InvalidArgument.
4. Edit other text on the link's line, keep the link: expect success.
5. Move the link to another line: expect InvalidArgument (onenote: link form).
6. If step 2 shows a break inside a quoted value, report it: decision 2 then needs a follow-up.

**Live check (2026-12-08, main session, combined build of #299/#300/#301): PASSED.** Page in a cloud notebook with bold text and two pasted page links (OneNote pastes each as a web link plus an `onenote:` link with base-path).
- Step 2: OneNote put a CRLF between the tag name and the first attribute in every `<a` (4) and `<span` (3) tag; no break inside any quoted value. Decision 1's recorded form holds; decision 2 needs no follow-up.
- Step 3: the Outline resent with those tags on one line: ok.
- Step 4: other text edited on the `onenote:` link's line, link kept: ok.
- Step 5: the `onenote:` link moved to another line: InvalidArgument (onenote: link form), nothing written.
