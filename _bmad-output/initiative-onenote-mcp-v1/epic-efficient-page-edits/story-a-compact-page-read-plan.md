---
title: 'A compact page read (#292)'
type: 'feature'
ticket: '1'
created: '2026-12-07'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: []
baseline_revision: '667cde334e4d98ecb0dd7bf8d282c43addca50c4'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Every element of a page read carries about 600 characters of author and time attributes, so reading a large page costs far more tokens than its content (epic "efficient page edits", P1).

**Approach:** Add `compact: true` to `get_page_content` (default false). Below the `one:Page` root, cut the 2013 XSD `EditedByAttributes` group (`author`, `authorInitials`, `authorResolutionID`, `lastModifiedBy`, `lastModifiedByInitials`, `lastModifiedByResolutionID`, `creationTime`) and `lastModifiedTime` by text span, as the `z` cut is (spine AD-4 compact read). `meta.basis` still comes from the full piBasic read; an oversized compact result is stored compact and its parts' hashes come from the piBasic read paired by `objectID` (AD-20).

## Boundaries & Constraints

**Always:** cut by text span, never re-serialise (CDATA, entities, whitespace unchanged); the root keeps every attribute; only unprefixed attributes on 2013-namespace elements are cut; `meta.basis` is identical to the non-compact read's; contract addition bumps to 0.14 (AD-14).

**Never:** touch OneNote or run live checks in this build; change writes, the hash, grants or search; add a compact form to `read_result` (it serves the stored body).

**Decisions (made by the build under Phill's pre-approval for 2026-12-08; reasons in Design Notes):** D1 compact applies to whichever body is returned, piBasic or piBinaryData. D2 the cut skips elements outside the 2013 namespace. D3 version 0.14.0-rc.1 and `contractVersion` 0.14. D4 fixtures are synthetic. D5 `compact` sits after `includeBinary`; test call sites that passed the token positionally name it.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Default | compact omitted | XML unchanged (as today) | none |
| Compact | page with two authors, CDATA holding `author="x"` text, CRLF between attributes | the eight attributes gone below the root; every other byte equal; root unchanged | none |
| Compact + includeBinary | piBinaryData body | cut applied to the binary XML; basis from piBasic | binaryUnavailable as today |
| Nothing to cut | page without those attributes | same string back | none |
| Oversized compact | body over inlineMaxChars | stored body = compact text; parts exact substrings; part `elementHashes` equal the full basis by objectID | none |
| Malformed XML | not well-formed | `OneNoteXmlException` with position only, mapped like any unreadable read | as today |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/SentPositions.cs` -- the `z` cut to mirror (XmlReader + `XmlPositions.AttributeSpan`, builder skipping spans, same string when nothing cut). Not changed.
- `src/OneNoteMcp.Xml/XmlPositions.cs` -- `AttributeSpan(reader)` (works after MoveToNextAttribute; includes leading whitespace), `ReaderSettings`, `NotWellFormed`. Reuse, don't change.
- `src/OneNoteMcp.Xml/ElementHash.cs` -- hash keeps author/authorInitials/authorResolutionID, so hashes must never be computed from compact text.
- `src/OneNoteMcp.Core/UseCases/GetPageContentUseCase.cs` -- `ReadAsync`: basis from `basic`, `ResultSource(PageXml, PiBasicXml: basic)`, `issued?.Remember`. Add the cut on the returned body only.
- `src/OneNoteMcp.Server/Tools/GetPageContentTool.cs` -- parameter + description.
- `src/OneNoteMcp.Core/LargeResults/ResultDelivery.cs`, `ResultResponses.cs` (`PartBasis`, `ExpandBasis`) -- already pair hashes by `SpanNode.HashId` (objectID) from `Original.Meta.Basis`; spans come from the stored body. No change expected; tests prove it.
- `tests/OneNoteMcp.Tests/Contract/tool-contract.json`, `Directory.Build.props` -- snapshot and version (shared with sibling lanes).
- `tests/OneNoteMcp.Tests/LargeResultTestKit.cs` (`LargeResultHarness.Page`, `BigXml.Page`, `StubGateway`), `PageContentToolTests.cs` -- test patterns; positional `Ct` call sites to name.
- `tests/OneNoteMcp.Integration/PageContentToolsIntegrationTests.cs:66` -- positional call; name the token (compile only, not run).

## Tasks & Acceptance

**Execution:**
- [ ] `src/OneNoteMcp.Xml/CompactPage.cs` -- new `CompactPage.Cut(string pageXml)`: span cut of the eight attributes below the root -- AD-4 compact read.
- [ ] `src/OneNoteMcp.Core/UseCases/GetPageContentUseCase.cs` -- `ExecuteAsync(..., includeBinary, compact, ct)` plus the old overload; cut the returned body through `Readable` -- one place, basis untouched.
- [ ] `src/OneNoteMcp.Server/Tools/GetPageContentTool.cs` -- `bool compact = false` and description text.
- [ ] `Directory.Build.props`, `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- 0.14.0-rc.1 / 0.14 and the new snapshot.
- [ ] `tests/OneNoteMcp.Tests/Fixtures/synthetic/two-authors-page-Basic.xml` -- synthetic page, two authors, odd attribute spellings, CDATA with attribute-like text.
- [ ] `tests/OneNoteMcp.Tests/CompactPageTests.cs` -- matrix rows 2, 4, 6 with an independent alignment oracle (removed runs are only those attributes) and XDocument equality.
- [ ] `tests/OneNoteMcp.Tests/CompactReadTests.cs` -- tool-level rows 1, 3, 5 on a generated large two-author page: smaller, basis equal per element to the full read, stored body compact, parts' hashes from piBasic; records sizes.
- [ ] Call-site updates in `LargeResultTestKit.cs`, `PageContentToolTests.cs`, the integration file.

**Acceptance Criteria:**
- Given a large two-author page, when read with compact, then the body is shorter, byte-identical outside the cut attributes, and `meta.basis` equals the full read's element by element.
- Given the same page over `inlineMaxChars`, when its parts are read, then each part is a substring of the compact text and each hash equals the full piBasic basis's for that objectID.

## Implementation Notes

- Implemented by a subagent from this plan; build 0 warnings, `dotnet test tests/OneNoteMcp.Tests` 6645 passed, 4 skipped (pre-existing skips), 0 failed.
- Shared files touched: `Directory.Build.props`, `guide-plugin/.claude-plugin/plugin.json` (version kept in step with the props by an existing test), `tool-contract.json`, `McpSdkBindingTests.cs` (argument list and property count 100 -> 101), `Fixtures/manifest.json`, `XmlModelTests.cs` (the fixture-privacy check allows a second made-up author in `synthetic/` fixtures), `LargeResultTestKit.cs`, `PageContentToolTests.cs`, the integration file (token named, compile only).
- Measured 2026-12-07 (unit tests, synthetic two-author page, attributes in OneNote's form): inline page body 22,559 -> 10,135 chars (44.9%), `meta.basis` 3,867 chars in both reads; oversized page 125,985 -> 55,225 chars stored (43.8%). Synthetic, so real pages will differ.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens): high 0, medium 1, low 2, false 2, maybe-false 0.

| Finding | Verdict | Route | Evidence / action |
|---|---|---|---|
| Tool description says "every other byte is unchanged" but the whitespace before each cut attribute goes too | low | patch | `AttributeSpan` takes the leading whitespace (OddSpellings test). Description now says "each with the whitespace before it". |
| Use-case summary still says "The XML is returned unchanged" | low | patch | Stale beside the new compact paragraph; now "unless compact is set". |
| Fixture-privacy check relaxed for every `synthetic/` fixture | medium | patch | Any later synthetic fixture could carry the made-up author values unflagged; branch now scoped to `two-authors-page-Basic.xml` only. |
| Release gate: compact ships before the live author check | false | reject | Not a code defect: the spine defers release, not the build; the live check is listed as pending below and the ticket stops at built. |
| Ticket says "captured" page; tests use synthetic | false | reject | Decision D4 (the build may not read OneNote); recorded with the measurements. |

After patches: build 0 warnings/0 errors; `dotnet test tests/OneNoteMcp.Tests` 6645 passed, 4 skipped, 0 failed.

## Design Notes

- D1: AD-4 says the cut applies "below the root" of the read's XML with no carve-out for binary; basis already comes from piBasic.
- D2: mirrors the `z` cut; OneNote puts no foreign-namespace elements in page XML we know of, and a foreign attribute of the same name isn't the XSD group.
- D3: AD-14 additions take the next minor; prior contract additions bumped to `<minor>.0-rc.1` with the snapshot (63db592, 39ff40a). Sibling lanes may make the same edit; identical lines merge cleanly.
- D4: the build may not read OneNote; the ticket's "captured large page" is stood in by `BigXml`-style generated XML with attributes in OneNote's order and form.
- D5: keeps `compact` next to the other read option in the schema.
- OneMore: its 2026-12-07 check (change proposal §3) found nothing on author attributes being optional on write; nothing new to learn for a read-side cut.

- Gates: plan is about 1900 tokens, over 1600; kept whole (one goal; the extra is the recorded decisions and the live-check steps). Plan approved under Phill's pre-approval for 2026-12-08 (Approve and continue).

**Live check (pending, hitl, main session):** on a test page with lines by two authors (or two accounts), read with `compact: true`, send back one Outline with one OE changed and the rest unchanged, re-read without compact, and compare every OE's `author`, `authorInitials`, `authorResolutionID`, `lastModifiedBy*`, `creationTime` attribute by attribute with the pre-write full read. Record whether unchanged and changed OEs keep their own values or inherit the parent's; if they inherit, story 6's guide must say so.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Live check (2026-12-08, main session, combined build of #299/#300/#301): PASSED.** A page in a notebook two accounts share, with lines typed from each.
- Size: compact body 5,988 characters vs 10,436 for the full read (57%); meta.basis identical.
- On this page the two accounts differ per line only in `lastModifiedByResolutionID` (author names are the same text).
- Compact write (one line edited, a second account's line re-sent unchanged): ok; author, initials and creation times kept on every line. The re-sent line's `lastModifiedByResolutionID` changed to the writing account.
- Control: the same account's next line re-sent unchanged in the **full** form (attributes included) changed the same way. So OneNote reassigns "last modified by" on any re-sent line; compact adds nothing. Recorded in deferred-work.md.
