---
title: 'A title without an ID overwrites a protected page''s title'
type: 'bugfix'
ticket: '37'
created: '2026-12-01'
status: built
baseline_revision: '6875c864e7357add9ed7a920cee83d3d6091a38d'
route: 'full'
route_source: 'auto'
context: ['{project-root}/CLAUDE.md']
deferred: []
---

<intent-contract>

## Intent

**Problem:** Without a read grant, `CheckWithoutReadGrant` (`PageWrite.cs:591-601`) looks only for hashes, `removeObjectIds` and `objectID`s, so page-level items OneNote matches without an ID pass. A `one:Title` replaced the user's (measured, L2).

**Approach:** Turn the rule round: list what may be sent, refuse the rest. A pure `PageWriteScan` function, called from that check, so it runs in step 1 before any dialog and again under the lock, before the page is read (`:512, :121`).

## Boundaries & Constraints

**Always** (section protected by password or path, no read grant given by the call's start):
- The `one:Page` root has only `ID` and namespace declarations; its children are only `Outline`, `Image`, `InkDrawing`, `InsertedFile`, `MediaFile`, with no `objectID`, as today, and `QuickStyleDef` and `TagDef` (Phill, 2026-12-01: definitions stay allowed; their effect at an index in use isn't measured, AD-17 says so). Anything else on or directly under the root is `ReadNotGranted` with `ReadFirstUserAction` reworded; the message has the section's ID and echoes nothing sent. A root that isn't a 2013 `one:Page` is left to `Validate`.
- The answer doesn't depend on the page, so it shows nothing about it.

**Never:** a page read to decide; a change elsewhere or with a read grant; a change to the date-only basis or the empty `one:Page` (backlog 28 decision 2; 39); a new error code; a title exception for a page the caller just created. Allowing one when the title is empty would tell any caller whether a page has a title; remembering created pages is per process and races with the user typing. Refused there too (Phill, 2026-12-01); an optional `title` on `create_page`, set in the same call, is backlog 43.

**Other senders (read):** `RestoreFromJournalUseCase.cs:349, 363` calls the gateway on the page it made in that call, never through `UpdatePageContentWrite`, and `create_page` sends no page XML (`CreatePageUseCase.cs:191`). Nothing has to tell them apart.

| Item (all passed before this) | On an existing page | Basis |
|---|---|---|
| `Title` | text replaced; `showDate`, `showTime` probably | measured (L2, one run); attributes inferred |
| `pageLevel`, `isSubPage` | may get round 3.14's read-grant rule | probe sends `pageLevel` (`Round2ExportProbes.cs:184-203`); no result found in the repo |
| `dateTime` | creation date changed | read (OneMore's ID Stability page, via backlog 28) |
| `name`, `isCollapsed`, `isUnread`, `stationeryName`, `lang`, `style`, `quickStyleIndex`; the read-only-looking rest | unknown; the rest probably ignored, but new content needs none | inferred |
| `Meta`, `PageSettings` | one per name, one per page: probably replaced | inferred; the harness resends a `Meta` but never checks its value (`SearchToolsIntegrationTests.cs:116`) |
| `QuickStyleDef`, `TagDef` | free index: added (a style measured, part 1 `ignored-quickstyleindex-setup`); used index: may restyle or rename what's there | collision not measured; OneMore resizes a page by editing them, in a read page (`AlterSizeCommand.cs`, read) |
| `XPSFile`, `MediaPlaylist`, `MeetingInfo`, `FutureObject` | unknown; `FutureObject` "not changable" | inferred; xsd:462 read |

A background image, or an Outline placed over another, can cover content but replaces none (inferred; stays allowed).

</intent-contract>

## Tests

`UpdatePageContentToolTests`: l.604's theory gains every item and root attribute (`ReadNotGranted`, page not read, no dialog, nothing sent or journalled); a title protected by path (l.632), and with a `once` window opened mid-call or re-given under the lock (l.561, 583). Unchanged with a read grant, and in a plain section; the seven allowed kinds still go through without one. `PageWriteScan`: every child and attribute of the schema's `Page` type is allowed or refused by name, so a new one can't slip in; other roots. `RestoreFromJournalToolTests` l.310, 330: the sent XML has an ID-less `Title`. Contract snapshot: unchanged, since it leaves descriptions out; no bump.

## Live check (with Phill; throwaway pages)

1. Protected, no read grant, page titled by Phill: L2's call is `ReadNotGranted` and the title stays; an added Outline works; a protected entry restores with its title.
2. The items, on a **plain** page (the new build refuses them on a protected one; that both behave alike is inferred): one ID-less call each, read before and after. `pageLevel` on a second page; `Meta` with a new, then the same name; `QuickStyleDef` and `TagDef` at an index in use; `XPSFile` only with a printout at hand, and on that page an `Image` with `isPrintOut` and `xpsFileIndex="0"` and no `XPSFile` sent, which may refer to the page's existing printout by index (inferred, not measured). Answers go in this plan; they change no refusal. An answer that a definition changes what's there goes to Phill, since definitions are allowed.

### Live check result

2026-12-01, about 21:44 to 22:36 UTC, with Phill; combined build of 37, 41 and 42; local throwaway notebook; one run each.

- **Protected, unlocked, no read grant,** a page from `create_page` titled by Phill: an ID-less `Title`, `PageSettings`, `Meta`, root `dateTime` and root `pageLevel` were each `ReadNotGranted`. An added Outline was ok (`noBasis`, `readBackWithheld`); a `QuickStyleDef` with a styled Outline was ok (also `readBackDiffers`). Phill saw the title unchanged, nothing of his changed, and the two added lines right. With a read grant given later by dialog, `restore_from_journal` of that page's newest entry made a page with its title.
- **Plain page, ID-less, read before and after:**

| Sent | Result |
|---|---|
| `QuickStyleDef` alone, index 2 in use (same name `h1`; another name) | ok, nothing changed |
| `TagDef` alone, index 0 in use | ok, nothing changed |
| `QuickStyleDef` index 2 with a new Outline using it | existing `h1` unchanged; new definition at index 3 |
| `TagDef` index 0 with a new tagged OE | existing To Do unchanged; new definition at index 1 |
| `Meta`: new name; same name | added; content replaced |
| `PageSettings` | page colour replaced |
| root `dateTime` | creation date replaced |
| root `name`, `lang` | no effect seen |
| root `pageLevel` 2 (second page) | level changed |

Definitions at a used index changed nothing existing; that a protected page behaves alike is inferred. Not tried: `XPSFile`, a printout `Image`, `MediaPlaylist`, `MeetingInfo`, `isCollapsed`, `isUnread`.

## Spine

AD-17 (the list replaces "only new content" and the bug note, l.784), AD-6 (l.171), AD-7 (l.235), AD-21 Writes (l.928), memlog; recipes 5 and 7, `SKILL.md`, README, tool description. Fable review before the text is final.
