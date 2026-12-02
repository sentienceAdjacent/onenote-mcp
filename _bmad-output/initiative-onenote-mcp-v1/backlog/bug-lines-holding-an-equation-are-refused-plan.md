---
title: 'Lines holding an equation are refused'
type: 'bugfix'
ticket: '48'
created: '2026-12-02'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick', 'security']
review_loop_iteration: 0
baseline_revision: 'c06794b4b7ee49066565ea3691d6f9c4f3ef3949'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** OneNote stores an equation in a `one:T` as an HTML conditional comment, `<!--[if mathML]><math xmlns="http://www.w3.org/1998/Math/MathML" …>…</math><![endif]-->` (measured again 2026-12-02 on Run's "Math and ink" page: `display="block"`, `mn`/`mo` elements). The HTML check refuses all comments, so a line holding an equation can't be changed or copied, and the page can't be restored from the journal (spike 46).

**Approach:** Recognise exactly OneNote's MathML conditional-comment form and check its inside against a strict MathML allowlist (presentation elements, a few attributes, no URLs or resource-loading markup), instead of refusing it as a comment. Everything else about comments stays refused.

## Boundaries & Constraints

**Always:** the same rule in `update_page_content` and `restore_from_journal`; plain comments, other conditional comments, `<!DOCTYPE`, CDATA-in-comment tricks, and MathML carrying `href`, `src`, `xlink:*`, `url(`, `<semantics>`/`<annotation-xml>` with non-MathML content, or any non-MathML element stay refused; entity-decode stages checked as today.

**Never:** edit or re-serialise the equation (OneMore's lesson: keep it byte for byte); touch ink or Ink to Math.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Line with equation, other text changed | captured form + changed text | Written, equation bytes unchanged | none |
| Copy of an equation line | captured form in a new OE | Written | none |
| Restore of a page with equations | journal entry | Restored, equations intact | none |
| New equation | MathML conditional comment not on the page | Written (same allowlist) | none |
| Plain / other comment | `<!-- x -->`, `<!--[if IE]>…` | Refused as today | `InvalidArgument` |
| Hostile MathML | `href`, `xlink:href`, `<maction>` with URL, `<annotation-xml encoding="text/html">`, non-MathML element, nested comment | Refused | `InvalidArgument` |

**Decisions (Phill, Inbox, 2026-12-02):** Q1 -- new equations are allowed under the same strict check; plan approved.

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/HtmlStopgap.cs` -- `IsRefused` and the comment handling (`CommentEnd`); add a MathML-comment recogniser with an element/attribute allowlist.
- `src/OneNoteMcp.Xml/PageWriteScan.cs` -- `HtmlProblems` (unchanged texts already skipped).
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` `HtmlRefusal`; `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs` `Gate` (shared).
- `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs` (says a comment is refused); guide `page-writes.md`.
- Tests: `PageWriteSecurityTests.cs` (comment refusals), `UpdatePageContentToolTests.cs`, `RestoreFromJournalToolTests.cs`.
- Spine AD-7 "HTML" bullet and the double-decoding Deferred row.

## Tasks & Acceptance

**Execution:**
- [x] `HtmlStopgap.cs` -- MathML conditional-comment recogniser + allowlist (MathML 3 presentation elements; attributes such as `display`, `mathvariant`, `stretchy`, `fence`, `separator`, `form`, `lspace`, `rspace`, `accent`, `linethickness`, `columnalign`, `rowspacing`, `columnspacing` -- final list from OneNote's own output and MathML 3 presentation markup)
- [x] tests -- every matrix row; existing comment refusals stay
- [x] tool description, guide, spine HTML bullet

**Acceptance Criteria:**
- [x] Given Run's "Math and ink" page, when a line holding an equation is changed, a copy added, and the page restored, then each succeeds and the equation shows in OneNote (Phill looks).

## Implementation Notes

Captured live form (Run "Math and ink", 2026-12-02; use verbatim as a fixture): `<!--[if mathML]><math xmlns="http://www.w3.org/1998/Math/MathML" display="block"><mn>1</mn><mo>+</mo><mn>1</mn><mo>=</mo><mn>2</mn></math><![endif]-->`


Live check (2026-12-02, onenote-dev on this build), passed: on Phill's quadratic-formula page and Run's "Math and ink" page, an equation line changed, a copy added, each page restored, and a new equation (e^(iπ)+1=0) written; Phill confirmed all display properly; the quadratic formula's markup came back byte for byte. Second captured form (now a test fixture): `<!--[if mathML]><math xmlns="http://www.w3.org/1998/Math/MathML" display="block"><mi>x</mi><mo>=</mo><mfrac><mrow><mo>−</mo><mi>b</mi><mo>±</mo><msqrt><msup><mi>b</mi><mn>2</mn></msup><mo>−</mo><mn>4</mn><mi>a</mi><mi>c</mi></msqrt></mrow><mrow><mn>2</mn><mi>a</mi></mrow></mfrac></math><![endif]-->`

## Plan Change Log

## Review Triage Log

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
