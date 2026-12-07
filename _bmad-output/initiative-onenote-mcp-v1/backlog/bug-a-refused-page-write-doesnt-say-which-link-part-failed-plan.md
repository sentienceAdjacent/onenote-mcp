---
title: 'A refused page write names the HTML cause it found and its fix'
type: 'bugfix'
ticket: '71'
created: '2026-12-06'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: ['{project-root}/CLAUDE.md']
baseline_revision: '24380c2de5e90cc6e2be49cb6a18c1b6fba00f3a'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** When the HTML stopgap refuses a `one:T`, the `InvalidArgument` message (`UpdatePageContentWrite.HtmlRefusal`) lists every kind of thing it refuses, not the one it found. In story #255's live check Claude wrote a link whose visible text was its `file:///` URL, got the generic refusal, tried four variants and wrongly concluded a full path as link text is refused (GitHub #265).

**Approach:** The scan reports the first cause it hits in each refused text, and the refusal message names each distinct cause with its fix, in fixed wording. The rule itself is unchanged: every text refused before is refused now, and every text allowed before is allowed now.

## Boundaries & Constraints

**Always:** `HtmlStopgap.IsRefused(text)` returns exactly what it returns today for every input (same checks, same order, a regex timeout still refuses). Messages hold only counts and fixed wording: never a tag name, attribute name, URL, path or any other text from the page. The message keeps the phrase "whose HTML page writes don't accept yet". `RefusedHtmlUserAction` and `HtmlProblems`' signature stay as they are.

**Never:** loosen or tighten any stopgap rule; change `LinkTargets`/`ReadLinkTargets`; touch the `one:HTMLBlock` refusal; edit existing test expectations in `PageWriteSecurityTests`.

## I/O & Edge-Case Matrix

| Scenario | Input (one new one:T) | Message names |
|---|---|---|
| file: URL as link text | `<a href="file:///C:/a/b.txt">file:///C:/a/b.txt</a>` | file: outside a link's href; fix: show the path or a name |
| Backslash in file: href | `<a href="file:///C:\a\b.txt">x</a>` | backslash in a file: link; fix: use / |
| Other bad file: href | `<a href="file:///C:/a/b.txt?x">x</a>` | file: link form; fix: file:///C:/... or file://server/share/... |
| Bad onenote: href | `<a href="onenote:///C:/a/../b.one">x</a>` | onenote: link form; fix: as OneNote writes it |
| Other bad href | `<a href="ftp://h/x">x</a>` | link not http/https/mailto; fix: absolute web or mail URL or drop the link |
| Disallowed tag | `<img src="https://h/x.png">` | tag outside the list |
| Disallowed attribute | `<span class="x">t</span>` | attribute outside the list |
| Backtick in value | `<span style="color:`red`">t</span>` | attribute value with a backtick |
| CSS | `<span style="background:url(https://h/x)">t</span>` | CSS function / escape / at-rule |
| Comment | `<!-- x -->t` | comment or declaration |
| Bad equation | equation comment with `<mglyph>` | equation form |
| Entity | `&bogus;` | entity that doesn't decode |
| End tag / < before non-ASCII letter | `a </x> b`, `<é` | their own causes |
| Two texts, two causes | file: text + `<img>` | both causes, once each |
| Allowed text | `<a href="https://h">C:\a\b.txt</a>` | not refused (unchanged) |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/HtmlStopgap.cs` -- the scan. `IsRefused(string)` → `IsRefusedText` (stages, unknown entity, equations via `WithoutEquations` null) → `IsRefusedStage` (`MarkupDeclaration`, `NonAsciiTagStart`, `DisallowedEndTag`, `IsRefused(Tag)` over both scans, then the `file:` count vs `FileUrlsInHrefs`, :203) → `IsRefused(Tag)` (tag allowlist, attribute allowlist, `Stages` null, backtick, unknown entity, `IsAllowedUrl` for href, `IsRefusedCss` for style). `FileLink` refuses a backslash; `IsAllowedUrl` refuses one as sent or decoded.
- `src/OneNoteMcp.Xml/PageWriteScan.cs:180` -- `HtmlProblems` counts refused texts (unchanged ones on the same element excluded); `HasRefusedHtml` wraps `IsRefused`. Public; `LinkTargetKind` (:17) shows where public enums live.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs:727` -- `HtmlRefusal` builds the message; also used by `RestoreFromJournalUseCase.cs:542`. :571 uses `HtmlProblems(...) is not (0, 0)` (keep the 2-tuple).
- Tests: `tests/OneNoteMcp.Tests/PageWriteSecurityTests.cs` (scan theories, `HtmlProblems` at :728), `UpdatePageContentToolTests.cs:1341-1366` and `RestoreFromJournalToolTests.cs:941-950` (assert userAction and the message phrase).

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/PageWriteScan.cs` -- add public enum `HtmlRefusalCause` (Entity, Equation, Comment, NonAsciiTagStart, EndTag, Tag, Attribute, AttributeBacktick, FileOutsideLink, FileLinkBackslash, FileLinkForm, OneNoteLinkForm, Link, Css, ScanTimedOut); add `RefusedHtmlCauses(sentXml, readXml)` returning distinct causes in document order over the same texts `HtmlProblems` counts (share one private helper so the two can't drift).
- [x] `src/OneNoteMcp.Xml/HtmlStopgap.cs` -- turn the boolean scan into `Refusal(string) : HtmlRefusalCause?` returning the first cause in the existing check order; `IsRefused` = `Refusal(...) is not null`. Href cause from the refused stage value (trimmed as `IsAllowedUrl` does): `file:` with a backslash as sent or fully percent-decoded → FileLinkBackslash, other `file:` → FileLinkForm, `onenote:` → OneNoteLinkForm, else Link.
- [x] `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `HtmlRefusal`: keep the count sentence (with "whose HTML page writes don't accept yet"), then name each cause with its fix (one fixed sentence per cause, from a switch).
- [x] `tests/OneNoteMcp.Tests/` -- a test per matrix row through `HtmlRefusal` asserting the cause and fix wording; one asserting the offending text isn't echoed; a cross-check that `Refusal(t) is not null == IsRefused(t)` over every existing refused/allowed theory input.

**Acceptance Criteria:**
- Given any text, when scanned, then `IsRefused` gives the same answer as before (all existing `PageWriteSecurityTests` pass unchanged).
- Given a refused write, when the error is built, then `userAction` is still `RefusedHtmlUserAction` and the message holds no page text.

## Implementation Notes

- 2026-12-06: `HtmlStopgap.Refusal` replaces the boolean scan; a value that never stops decoding (text or attribute) maps to Entity. `PageWriteScan.RefusedHtmlCause(text)` is a public wrapper so tests can reach the internal scan. Fix sentences live in `UpdatePageContentWrite.HtmlRefusalFix` (internal). The old parenthetical rule list was dropped from the message (the user action still carries the full list). Tests: `tests/OneNoteMcp.Tests/HtmlRefusalCauseTests.cs` (matrix, no-echo, two causes, unchanged-text exemption, and a cross-check over 352 InlineData inputs of the existing `HasRefusedHtml_*` theories read by reflection).

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, 2026-12-06): high 0, medium 2, low 2, false 0, maybe-false 0.
- medium, patch: NonAsciiTagStart fix advised "write it as &lt;", which decodes to the same refused text at stage 2 (every stage is scanned). Fixed: advise only a space after < or </.
- medium, patch: Tag/Comment/EndTag fixes said "use plain text"/"remove it" to a client that had already escaped the markup; escaped markup is refused the same way. Fixed: those fixes say escaped markup is checked too and a < in text needs a space after it.
- low, patch: HtmlProblems and RefusedHtmlCauses scan separately, so a regex timeout in only one leaves "Found: " empty. Fixed: the sentence is left out when there is no cause (the second scan runs only on the refusal path).
- low, patch: the no-echo test had no marker for the bad-equation row. Fixed: mglyph marker added.
Rejected/checked: the reviewer confirmed IsRefused's outcome is unchanged (same checks, same order). After patches: build -warnaserror 0/0, unit suite 6362 passed, 4 skipped, 0 failed.

## Design Notes

First cause per text, not all: the scan short-circuits today, and collecting every cause would mean running checks the boolean never ran (and new timeout paths). The fix sentence goes in the message, not `userAction`, which stays the full rule list that tests and clients already rely on.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
