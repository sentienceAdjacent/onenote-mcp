---
title: 'An optional title on create_page'
type: 'feature'
ticket: '43'
created: '2026-12-03'
status: 'built'
baseline_revision: '9d8ca483869e25c94a15718b904fc87f7164213b'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: ['{project-root}/CLAUDE.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Since backlog 37, a page in a password-protected section with no read grant can't get a title, not even one `create_page` just made (recipe 7 step 3 says so).

**Approach:** An optional `title` on `create_page`. In step 7, under the lock, after `CreateNewPage`: read the new page under the write grant for its date (as restore does; the gateway refuses an empty date), then one `UpdatePageContent` with an ID-less `one:Title` holding the escaped text. The page is the call's own, so no read grant and no record of earlier creates.

## Boundaries & Constraints

**Always:** writes only to the page this call created; returns nothing from inside a protected page (IDs and codes only); the title never appears in a message, warning or log; a title failure after the create is a warning, never an error, and never a second page; the caller's text is plain text, HTML-escaped by the server; AD-16 schema gate before sending.

**Never:** a change to `update_page_content` (37's refusal stays); a retry of the title write; a read grant asked for or needed; journal entry for the title.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected | Error handling |
|---|---|---|---|
| Plain | `title` | page made, title set, no warning | — |
| Protected, write grant only | `title` | same; no read-grant dialog | — |
| No title / `""` | as today | unchanged behaviour, no page read | — |
| Title fails | `UpdatePageContent` throws a clear error | ok, `pageId`, warning `titleNotSet` (code only) | page stays |
| Title ambiguous | timeout/cancel at the title write | ok, `titleNotSet` saying it may or may not be set | lock kept until it settles |
| With parent | `title` + `parentPageId` | title set, then placed; each failure its own warning | — |

## Decisions

Phill, Inbox, 2026-12-03, approving the plan:

- **Decided (Q1 a):** `title` with `blankPageNoTitle` is `InvalidArgument` before COM, no page made; with `default` it is allowed, as with `blankPageWithTitle`.
- **Decided (Q2 a):** an empty `title` counts as none; line breaks and other control or format characters are `InvalidArgument`; at most 1,000 characters, else `InvalidArgument`. Refusals echo nothing of the text.
- **Decided (Q3 a):** if the new page's title already holds text when read for its date, nothing is written: warning `titleNotSet`.
- **Decided (Q4 a):** a new warning code `titleNotSet` (an envelope addition, AD-9/AD-14), the title set before the subpage placement, each failure its own warning.
- **Decided (Q5 a):** one re-read after the title write; a title that differs is `readBackDiffers` with no text, a failed re-read `readBackFailed`.
- **Decided (Q6 a):** stays `Create`, no journal entry.
- Remote tags confirm `v0.11.0-rc.1` is the latest, so the contract stays 0.12.

</frozen-after-approval>


## Code Map

- `src/OneNoteMcp.Core/UseCases/CreatePageUseCase.cs` -- `CreatePage.CallAsync` (create, then `PlaceAsync` with try/catch → `subpageNotPlaced`); copy that shape for the title. `AfterCallAsync`/`AfterCallFailed` hold the placement read-back. `WrittenPageIds` already covers the page.
- `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs:367-400, 475-490` -- reuse pattern: create, `GetPageContent` basic, `PageBasis.From(xml).LastModifiedTime`, `UpdatePageContentAsync`, `colours |=`, `ColourSwitchWarnings.For(colours)` (l.556).
- `src/OneNoteMcp.Xml/` -- new pure `PageTitle` (build the ID-less title XML from plain text with `XElement`, HTML-escape `< > &`; validate text; read a page's title text). `RestoredPage.HasTitle` is a neighbour. `SchemaValidation.Problems` for AD-16.
- `src/OneNoteMcp.Server/Tools/CreatePageTool.cs` -- add `string? title = null` and description text.
- `src/OneNoteMcp.Core/Results/ToolWarnings.cs` -- `titleNotSet` beside `SubpageNotPlaced` (l.168), if Q4 (a).
- `src/OneNoteMcp.Core/Writes/WritePipeline.cs` -- `IsAmbiguous` for the may-or-may-not wording. Don't change the pipeline.
- `src/OneNoteMcp.Server/ToolRunner.cs` -- logs codes and sizes only (AD-13); no change.
- `tests/OneNoteMcp.Tests/CreatePageToolTests.cs`, `FakeGateway.cs` (`OnCreated`, `UpdateCalls`, `UpdateFailures`, `OnUpdateCall`) -- tests.
- `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- `contractVersion` 0.12; local tags stop at `v0.11.0-rc.1`, so no bump (check remote tags before release).
- Don't touch `PageWriteScan`/`UpdatePageContentWrite`.

## Tasks & Acceptance

**Execution:**
- [ ] `src/OneNoteMcp.Xml/PageTitle.cs` + tests -- validate, escape, build, read title text -- pure, unit-testable (CLAUDE.md testing note).
- [ ] `CreatePageUseCase.cs` -- `title` argument; step-1 refusals; step 7 read, check, write; warnings; read-back per Q5.
- [ ] `CreatePageTool.cs`, `ToolWarnings.cs` -- parameter, description, warning code.
- [ ] `CreatePageToolTests.cs` -- every matrix row; protected without read grant (no dialog, no `ReadNotGranted`); refusals with no create; title text absent from every message and from captured log lines.
- [ ] `tool-contract.json` -- regenerate.
- [ ] Spine and docs -- see Spine below; `plugin/skills/guide/references/page-writes.md` recipe 7 and 5, `SKILL.md` table and warnings, README row.

**Acceptance Criteria:**
- Given a protected unlocked section and only the write grant, when `create_page` runs with `title`, then no read-grant check or dialog runs and the sent XML is `one:Page ID` + `one:Title` only.
- Given any failure after `CreateNewPage`, then exactly one create call was made.

## Spine

AD-7 (`Create` row and validation: the title step, its own-page read, no journal), AD-9 (`titleNotSet`), AD-14 (`title` on `create_page`, in 0.12), AD-17 (date from the call's own read, as restore), AD-21 Writes (needs only the write grant; replaces 37's "backlog 43" pointer); memlog. Fable review before final.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- no warnings.
- `dotnet test tests/OneNoteMcp.Tests` -- all pass.

**Manual checks:**
- Live check with Phill on throwaway pages: a plain and a protected (write grant only) section, title visible in OneNote; `blankPageWithTitle` title OE shape recorded.

### Live check record

2026-12-04, about 15:28 UTC, Phill present; build from this branch over the `onenote-dev` server; the test notebook; one run each. Every `create_page` call returned ok with no warnings, and each title was read back with `get_page_content` as exactly one `one:Title` OE with one `one:T`.

| Case | Call | Result |
|---|---|---|
| A | a plain test section, `blankPageWithTitle`, a title with `<`, `&`, `>` and `é` | set; the `one:T` holds the HTML-escaped text in CDATA; Phill's screenshot shows the title exactly as given |
| B | `style: default` with a title | set (that section's template gave no title text) |
| C | `blankPageNoTitle` with a title | `InvalidArgument` before COM, no page made |
| D | a whitespace-only title | counts as none: an empty title line |
| E | `parentPageId` = A's page, with a title | title set; the page at level 2 under A |
| F | an unlocked protected test section, write grant only, with a title | set; Phill's screenshot shows it |

So an ID-less `one:Title` sets a brand-new page's title (`blankPageWithTitle` and `default`), the new page's basic read carries `lastModifiedTime`, and it works in a protected section with only the write grant. Not seen live: `titleNotSet` in any form (a template's title kept, `StaleWrite`, a timeout), `readBackDiffers` after a title, and `default` with a template that has title text.

Spine Deferred rows closed: "A title on a new page, live" (settled 2026-12-04; the failure paths stay unit-tested only, as the row says).

## Implementation Notes

- The implementation subagent was cut off by the coordinator's script limit after writing code, tests, spine, memlog and docs; the coordinator finished: wording of the Q3 warning (a typed title, not only a template's) in the use case, `ToolWarnings`, SKILL.md and recipe 7.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens), 2026-12-03: high 0, medium 1, low 1, false 0, maybe-false 0.

| Finding | Verdict | Route | Evidence / action |
|---|---|---|---|
| `PageTitle.Problem` lets U+2028/U+2029 through (categories Zl/Zp, not Cc/Cf) | medium | patch | Confirmed by reading the loop; breaks Q2 a. Refused now as `ControlCharacter`; two `PageTitleTests` rows added; spine Step 1 line names Zl, Zp. |
| Length cap counts UTF-16 code units while messages say "characters" | low | patch | Confirmed; the cap stays in code units, as section names (AD-7, 128 UTF-16 code units). The `TooLong` message no longer states a count and says how characters are counted. |
