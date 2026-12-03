---
title: "Compare read-back styles by declaration and colours by value"
type: 'bugfix'
ticket: '60'
created: '2026-12-03'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
baseline_revision: '19c2b0da237b27d16b5e097e9af52157819e369b'
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** The read-back compares an OE's `style` as raw text, so `readBackDiffers` fires when OneNote writes a colour back by name (`#FF0000` → `red`, measured 2026-12-03) and on every styled write, because OneNote adds its default font (sent `color:#538135`, read back `font-family:Aptos;font-size:11.0pt;color:#538135`, measured 2026-12-03 on backlog 62's live check). The message "didn't apply the attribute" is also wrong when OneNote changed a value.

**Approach:** Compare `style` declaration by declaration with colours compared by value, carry the property and both values in `ReadBackDiff`, and reword every "didn't apply" to cover "changed". Record the new normalisation in spine AD-7.

## Boundaries & Constraints

**Always:** colours by value for hex (6- and 3-digit), CSS named colours and `rgb()`, case ignored; the same colour comparison in `StyleIsItsQuickStyle` and `SameQuickStyle`; without a read grant the warnings stay counts only (no values); values in messages come from `style` only (AD-9: never page text).

**Never:** comparing span colours inside the text; changing which attributes are compared; a new warning code.

## I/O & Edge-Case Matrix

| Scenario | Sent | Read back | Expected |
|---|---|---|---|
| Named colour | `color:#FF0000` | `color:red` | no diff (also `#000000`/`black`, `#ffffff`/`white`) |
| Changed colour | `color:#538135` | `color:#7BB955` | one diff: `color`, sent `#538135`, read back `#7BB955` |
| Order, spacing, case | `color:#538135; font-weight:bold` | `font-weight:bold;color:#538135` | no diff |
| Declaration only in read-back: font defaults | `color:#538135` | `font-family:Aptos;font-size:11.0pt;color:#538135` | no diff (Q1) |
| Declaration only in read-back: other | `color:#538135` | `color:#538135;font-weight:bold` | one diff: `font-weight` not sent, read back `bold` (Q1) |
| Declaration only in sent | `color:#538135;font-weight:bold` | `color:#538135` | one diff: `font-weight` sent `bold`, not read back (Q2) |
| Listed twice | `color:red;color:#538135` | `color:#538135` | no diff: the last wins (Q3) |
| Not a colour | `font-size:11pt` | `font-size:11.0pt` | no diff: a number with the same unit compares by number (Q4) |
| Unknown value | `color:automatic` | `color:Automatic` | no diff: text compared ignoring case (Q4) |
| No read grant | any style diff | | counts only, no values |

## Decisions (Phill, Inbox, 2026-12-03)

- Q1: a declaration only in the read-back is ignored for `font-family` and `font-size` (OneNote's defaults, seen on every styled write); any other is reported.
- Q2: a declaration only in what was sent is reported ("sent `bold`, not read back").
- Q3: a property listed twice: the last wins, as in CSS.
- Q4: non-colour values: numbers with the same unit compare by number (`11pt` = `11.0pt`), the rest as text ignoring case.

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- `ReadBackDiff` (l.101-110: add `Property`, `SentValue`, `ReadValue`, all null except for a `style` diff); `CompareAttributes` (l.520-550: `style` goes through a new declaration compare instead of `SameValue` at l.547; the missing-on-read-back add at l.541 stays); `SameValue` (l.552, numbers/booleans: reuse for values); `SameQuickStyle` (l.576-600) and `StyleIsItsQuickStyle` (l.640-675, `Split(';')` at l.649; `color` vs `fontColor` by text today): use the colour compare. Doc comments l.62-86 and l.100.
- new `src/OneNoteMcp.Xml/CssStyle.cs` -- parse a `style` into declarations (last wins, property lower-case, value trimmed, quotes trimmed for `font-family`) and `SameColour` (hex 3/6, `rgb()`, the 148 CSS named colours). None exists today (only l.649's split).
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- `ReadBackWarnings` l.857 (`AttributeDiffers` text: name the property and both values for a `style` diff, else "changed or didn't apply the attribute X"); `CountsOnly` l.902 ("attribute(s) OneNote changed or didn't apply").
- Wording: `src/OneNoteMcp.Server/Tools/UpdatePageContentTool.cs:37`, `src/OneNoteMcp.Core/Results/ToolWarnings.cs:71`, `plugin/skills/guide/SKILL.md:280`, `plugin/skills/guide/references/page-writes.md:51`.
- Spine AD-7 l.272 -- add the new normalisation after "ratified by Phill, 2026-11-27, backlog 22".
- Tests: `tests/OneNoteMcp.Tests/PageWriteCheckTests.cs` (`ReadBack_*` from l.341; helpers `After`, `Def`, `StyledPage`; style Theory l.488-496); `MediaFileHashTests.cs` l.142, 157, 212 (record shape); no test asserts the "didn't apply" text today.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Xml/CssStyle.cs` -- parser and colour compare -- one place for the rule.
- [x] `src/OneNoteMcp.Xml/PageWriteCheck.cs` -- declaration compare for `style`; record fields; quick-style checks use `SameColour` -- the matrix.
- [x] `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- messages with property and values; counts-only wording.
- [x] Tool description, `ToolWarnings`, `SKILL.md`, `page-writes.md` -- "changed or didn't apply".
- [x] Spine AD-7 -- the normalisation sentence (Fable review, Phill's approval).
- [x] Tests -- every matrix row; `CssStyle` unit tests (3-digit hex, `rgb()`, named, invalid); quick-style `red` vs `#FF0000`; `PageWrite` with no read grant gives counts only.

**Acceptance Criteria:**
- Given the matrix rows, when the unit tests run, then each behaves as listed.
- Given a write whose only style change is OneNote's added default font, when it completes, then no `readBackDiffers` is returned.

## Design Notes

One diff per differing property, not one per attribute, so a message names exactly what changed. OneNote fills in `font-family` and `font-size` on every styled OE (measured 2026-12-03); reporting them would warn on every styled write. Other added properties are reported (Q1).

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

## Review Triage Log

### Pass 1 (quick lens, 2026-12-03): medium 2, low 1, low-rejected 1, false 1

| # | Finding | Verdict | Route | Evidence |
|---|---|---|---|---|
| 1 | CountsOnly counts style properties as attributes | medium | patch | CompareStyles adds one AttributeDiffers per property with Attribute "style"; CountsOnly labels them "attribute(s)". Label changed to differences. |
| 2 | hsl()/hsla()/rgba()/rgb(%) not compared by value | medium | patch | HtmlStopgap.cs:51 and the tool description accept them; a converted colour would warn falsely, the bug this ticket fixes. Parsed to RGB. |
| 3 | README still says "didn't apply" | low | patch | README.md:47; direct wording fix. |
| 4 | ';' inside a quoted value breaks Parse | low | reject | Font names with ';' are unlikely; a quote-aware splitter adds complexity; Parse falls back to the old raw compare, no crash. |
| 5 | Spine edit lacks Fable review and approval | false | reject | The Fable review ran on the spine patch (2026-12-03); Phill's approval is the next step. |
