# Change: efficient page edits

Status: approved by Phill (2026-12-08, via the team lead), after the Fable final review (2026-12-07, model fable, effort low; all 35 confirmed findings applied) and his answers to O1–O3 (§0). Applied to the spine, its memlog, the initiative file and the research note on 2026-12-08. O4 stays open in story 6.
Trigger: real-use efficiency findings reported by Phill (2026-12-07, one run on another PC, 0.13.0-rc.1), sanitized in the team's scratch notes. The figures in §1 are his report from one session (O1): several pages written in a cloud notebook (OneDrive or SharePoint), mostly not displayed while written; one page was open on screen (which one isn't known) and he clicked around briefly; OneNote build not recorded. Nothing in §1 has been reproduced on this machine.
Owner direction (Phill, 2026-12-07, via the team lead): this lands before 1.0, at least the per-element edit, the compact read and the line-break fix; planned with BMAD: this change proposal and a spine amendment, then `bmad-ticket` slicing, then `bmad-build` per ticket.

## 0. Owner decisions

Phill, 2026-12-07, relayed by the team lead.

- **Q1:** a new tool, `update_page_elements` (not a mode on `update_page_content`).
- **Q2:** the full set of edit kinds: `replace`, `insertBefore`, `insertAfter`, `append`, `remove`, for OEs and table rows, several per call, all or none.
- **Q3:** the narrow basis: only the hashes of the elements replaced or removed; no Outline hash; the date only warns (`dateMoved`).
- **Q4:** the small result: date, `pageHash`, hashes of changed and created elements and their ancestors, and the new elements' IDs.
- **Q5:** an opt-in compact read, `compact: true` on `get_page_content`, default off.
- **Q6:** the narrow date rule: for `update_page_content`, a date that moved while `pageHash` matches is written, with `dateMoved`.
- **Q7:** whitespace counts as insignificant inside tags only.
- **Q8:** existing links only; new links keep today's forms.
- **Q9:** in this epic: a text or Markdown read, before the 1.0 integration run.
- **Q10:** a new epic "Efficient page edits", six stories, before the 1.0 integration run.
- **Fable review** (2026-12-07): all 35 confirmed findings applied as suggested. Finding 19 stays in the guide story with the exact strings named (§4.9); the README and site desktop-update step is noted there too.
- **O1** (2026-12-08): the conditions above: one session, a cloud notebook, several pages written, mostly undisplayed; one page open on screen (unknown which) and brief clicking around.
- **O2** (2026-12-08): the Markdown read leaves `elementHashes` out unless asked (`includeHashes: true`).
- **O3** (2026-12-08): `delete_page_content` gets the same moved-date rule as `update_page_content`.
- **O4:** open; tested separately; stays open in story 6.
- **Approval** (2026-12-08): Phill approved the proposal.

## 1. Issue summary

Editing a large page costs far more than the edit. Reported from one run: one update of one page (3 tables in one Outline, 16 new rows, 9 cell edits) took one subagent run of 513,831 tokens, 33 tool calls and 34 minutes, and the page grew from 209,754 to 277,089 characters. Splitting the content into 4 fresh pages took about 230k tokens and 7.4 minutes (totals reported; that the split was the cheaper route is inferred).

Causes, as reported from the same run (each "reported" below is Phill's observation, one run, conditions in §6 O1):

1. **Whole-Outline writes.** `update_page_content` replaces an Outline's whole OE list (spine AD-7 `PageWrite`, Whole Outlines), so adding one table row means resending every OE of that Outline: about 270k characters for a one-row add (reported). That output tokens dominate the time is inferred.
2. **Attribute weight.** Each OE carries about 600 characters of author, resolution and time attributes against 50 to 150 characters of text (reported). A live action-items page is 112k characters for 24 rows, about 4.5k per row (reported). Writes accepted minimal OEs (`objectID`, `style`, `List`, `T`), and the unchanged OEs' hashes stayed the same (reported). The hash covers only `author`, `authorInitials` and `authorResolutionID` of these attributes (`src/OneNoteMcp.Xml/ElementHash.cs`), so this shows those three survived; whether the others were kept or inherited from the parent (2013 XSD, `EditedByAttributes`: "If not set on a child element, it has the same setting as the parent") isn't shown.
3. **Line breaks inside markup.** OneNote returned some `<a …>` and `<span …>` tags in `one:T` with a CR/LF inside the tag (reported; exactly where inside the tag isn't recorded). A caller that resends such a text on one line changes it byte-wise, so the HTML check treats it as new: the exemption keys on the OE's `objectID` plus the exact text (`src/OneNoteMcp.Xml/PageWriteScan.cs:335`). An existing OneNote link of the form `onenote:#…&base-path=…` in it is then refused by the link-parameter check: `base-path=…` isn't one of the parameters OneNote's own page links may carry (`src/OneNoteMcp.Xml/HtmlStopgap.cs:588-592`, `OneNoteParameter`), and the local-notebook form needs a relative path before `#` (`HtmlStopgap.cs:661-666`). Keeping the line break worked (reported). New links must use `get_hyperlink_to_object`'s form.
4. **Spurious `StaleWrite`.** The page's `lastModifiedTime` moved with an identical `pageHash`: after `create_page` with `parentPageId` elsewhere in the same section, and about 2 s after the caller's own write (reported). The second differs from the spine's own measurement, "On a page that isn't displayed, that date didn't advance after accepted updates, local or cloud" (AD-17 l.869). That measurement covered cloud pages too (spike 2.2 constraint 4: the date stayed on every undisplayed page, local and cloud, and advanced on the displayed cloud page), so the cloud notebook alone doesn't explain the difference. That a page displayed or clicked onto during the session explains it is inferred, not checked. AD-17 refuses every date mismatch, "even when every hash matches" (memlog decision 2a: "Revisit in epic 2 only if it loops in practice"). The run worked around it with a partial basis (hashes, no date), accepted with `partialBasis`.
5. **Smaller findings** (each reported): `get_hierarchy`'s page dates lag `get_page_content`'s (already AD-17's rule; not in the guide's terms); `read_result` `expand` on a table OE gives the child count (rows = children − 1, when the table has a `one:Columns` element, which the XSD makes optional); a table's OE gets a new ID on every write of its Outline (AD-7 read-back, backlog 52, already documented); column widths need `isLocked="true"` or OneNote re-fits them (AD-17 hash rule, not in the guide).

Issue type: a new requirement from real use. Nothing is broken: every write is safe; it is too expensive.

## 2. Impact analysis

- **Epics:** the five v1 epics are done and the docs-site epic is closing; none is reopened. The work is new: one new epic of six stories (Q10), before 1.0. The v1.0.0 scope (backlogs 38, 39, 40, 43, the docs site, then the integration run) gains this epic before the integration run. The initiative file's epic list and `tickets.toml` gain the epic (through `bmad-ticket`).
- **Initiative requirements:** no PRD or spec exists (the initiative's R1–R10 stand in). R1 says "Returned XML is OneNote's own"; the Markdown read isn't XML, so R1 gains one sentence: "`get_page_content` may also return a read-only Markdown view (AD-4)". R6 is unchanged in kind. **UX:** none (no dialog changes).
- **Spine:** §4.1 to §4.8 list every section touched, including the places that name `update_page_content` today and must cover the new tool (§4.8).
- **Code (inferred from the spine and the files named):** Xml gains the compact cut (text spans, as the `z` cut), a Markdown writer, and an Outline rebuilder (edits applied to step 3's read); `PageWriteScan` and `HtmlStopgap` gain the whitespace rule and the existing-link exemption; Core's page-write use case gains the new tool's path and the date rule; Server gains one tool, two read options and a Markdown body field, and the contract snapshot moves to 0.14.
- **Docs:** the guide (`plugin/skills/guide/` and the `guide-plugin` copy), the README, and the site pages `site/src/content/docs/features-and-limits.md`, `for-agents.md` and `permissions.mdx` (story 6).
- **Research note:** `epic-read-only-release/research-onemore-lessons.md` gains a row for the 2026-12-07 OneMore check (§4.7).
- **Tests:** unit tests on captured fixtures (a real page's line-break form is captured first, story 2); a live check per story, as usual; the integration suite gains the new tool.

## 3. Recommended approach

**Direct adjustment:** amend the spine, add one epic of six stories, build before 1.0. No rollback: the whole-Outline path stays, unchanged, for callers who need it, and the new tool reuses the same pipeline (grants, lock, journal, XSD gate, HTML check, read-back).

Alternatives weighed:
- *Guide-only (minimal OEs, keep line breaks, partial basis):* cheap and already worked in the reported run, and it is part of the plan (story 6). Alone it leaves the 270k-character resend for a one-row add, the largest cost.
- *Let `update_page_content` accept partial Outlines:* rejected (Q1): a partial Outline means "delete the rest" today (AD-7, spike 2.2 constraints 1 and 14), and giving the same XML two meanings by a flag invites the loss the whole-Outline check exists to stop.
- *Copy OneMore:* OneMore (research note rows 1, 31, 32) holds the whole page in memory, edits elements there, and sends whole changed Outlines, pruning unchanged top-level ones (`OptimizeForSave`). It has no per-element COM write either: OneNote has none. The new tool does the same server-side, so the model never has to. A check of OneMore's docs and code on 2026-12-07 (the "OneNote Defects" and "Editing Text" pages, `Models/Page.cs`) found no paragraph-level write, no CR/LF normalisation, and nothing on author or resolution attributes being optional on write; its defects page records that adding one OE bumps `lastModifiedTime` on every element of the Outline (the hash already excludes it, AD-17). Its claim that `GetPageContent`'s page date is the current time was not reproduced here (research note row 3), and the spine keeps the page-XML date as a page's basis.

Effort: medium (six stories; the tool is the largest). Risk: medium: the server builds Outline XML the caller didn't send, so the whole-Outline invariant moves from "the caller lists every OE" to "the server lists every OE it read under the lock"; the read-back and the journal are unchanged safety nets. Timeline: pushes the 1.0 integration run back by this epic.

## 4. Detailed change proposals

Old → new text for the spine and its companions.

### 4.1 AD-4, the compact read (Q5)

**Add** after the bullet "A read without a read grant removes …":

> - **A compact read** (`get_page_content` with `compact: true`; Phill, 2026-12-07, efficient page edits Q5) removes, from every element below the `one:Page` root, the attributes of the 2013 XSD's `EditedByAttributes` group (`author`, `authorInitials`, `authorResolutionID`, `lastModifiedBy`, `lastModifiedByInitials`, `lastModifiedByResolutionID`, `creationTime`) and `lastModifiedTime`. They are cut by text span, as AD-7 cuts `z`: every other byte stays as OneNote returned it, never re-serialised, so CDATA, entities and whitespace are unchanged and the HTML check's text comparison still holds. The root keeps all of its attributes. `meta.basis` is computed from the full read, so its hashes equal a full read's, element by element. Default `false`.
>   - **Oversized** (AD-20): the stored body is the compact text, and its parts are exact substrings of it. Each part's `elementHashes` are computed from the full piBasic read and paired with the compact spans by `objectID`.
>   - **Writing without these attributes:** OneNote accepted OEs sent without them, and an unchanged OE's hash stayed the same (reported, 2026-12-07, one run). That shows only that `author`, `authorInitials` and `authorResolutionID` survived on that page; the XSD says an attribute of this group that is missing inherits the parent's. Whether a compact write re-attributes lines on a page with several authors is checked live before the compact read ships (story 1).

### 4.2 AD-4, the Markdown read (Q9)

**Add** after the compact-read bullet:

> - **A Markdown read** (`get_page_content` with `format: "markdown"`; Phill, 2026-12-07, efficient page edits Q9) returns the page as Markdown instead of XML, for reading only: the title as a heading, OEs as lines in order with their list marks and indents, tables as Markdown tables, `one:T` HTML reduced to text, links as Markdown links, and each image, file, recording, ink drawing or equation as a placeholder that names its kind. Default `"xml"`. It can't be written back: writes still take XML. It is an exception to "Tools take and return 2013-schema XML", as `get_binary_page_content`'s base64 already is; every removal rule above (AD-21 withholding included) applies before it is made.
>   - **Line IDs.** Each line ends with one marker naming its OE's `objectID`, at a fixed place (the end of the line), one per line, in a form the story plan fixes. Page text is escaped so that no text can form a marker; a line whose text looks like one shows it escaped.
>   - **What the IDs are for:** `insertBefore`, `insertAfter`, `append` and `remove` with `update_page_elements`. A `replace` needs the OE's XML (a full or compact read, or `read_result` `expand`): the Markdown view drops formatting, tags, styles and objects, and a `replace` built from it would drop them too. The server can't tell where a caller's XML came from, so this rule lives in the tool description and the guide.
>   - **Basis.** `meta.basis` carries `lastModifiedTime` and `pageHash`; `elementHashes` only with `includeHashes: true` (O2), since each entry is an ID plus a 64-character hash, on the order of 100 characters per line (inferred from the format, not measured), comparable to a Markdown line.
>   - **Oversized** (AD-20): parted at line boundaries; the index lists line ranges, and each part's basis carries the hashes (when asked) of the OEs whose lines lie wholly in it, keyed by `objectID`. This is a new AD-20 rule for this body; AD-20's "a non-XML body has an empty index" doesn't apply to it.
>   - **Envelope:** the body travels in a new field, `markdown`, beside `xml` and `meta.binary` (AD-9).

### 4.3 AD-7 `PageWrite`, `update_page_elements` (Q1 to Q4)

**Add** a new bullet after "Removal:":

> - **`update_page_elements(pageId, edits[], basis?)`** (Phill, 2026-12-07, efficient page edits Q1–Q4). The caller names elements by `objectID`; the server applies the edits to step 3's read under the lock, rebuilds each touched Outline whole from that read, and sends only those Outlines in one `UpdatePageContent`, through every other rule of this pipeline (grants, the HTML check and its dialog, file paths, definitions added, `z` cut, the XSD gate, the journal entry, the dark-background switch and redraw bounce, the read-back).
>   - **Shape.** `edits` is a JSON array; each item is `{op, target, xml?}`: `op` one of `replace`, `insertBefore`, `insertAfter`, `append`, `remove`; `target` an `objectID`; `xml` (every op but `remove`) one element, `one:OE` or `one:Row`, as its root, which declares the 2013 namespace itself (any prefix bound to it). It is parsed as AD-7 step 1.1 parses XML (no DTD); a root of another kind, more than one root, or no namespace is `InvalidXml`.
>   - **Edits**, applied in order to step 3's read, all or none:
>     - `replace`: an OE, with one OE. Its attributes and content are replaced, and its nested OEs are kept as read (each can be its own target). The sent OE may not hold `one:OEChildren` (`InvalidArgument`, with a `userAction` to add nested lines with `append`). It may hold a new `one:Table` with no `objectID`s. A table cell's line is an OE, so a cell edit is a `replace`. A table's own OE (the OE that holds the `one:Table`) can't be replaced: edit its rows and cells.
>     - `insertBefore` / `insertAfter`: an OE beside an OE (a table's own OE included), a row beside a row.
>     - `append`: an OE as the last child of an Outline, an OE's children or a `one:Cell`; a row as the last of a `one:Table`. A new row has one `one:Cell` per column of its table.
>     - `remove`: an OE with its nested OEs (a table's own OE removes the table), or a row.
>   - **Refused before COM:** a target step 3's read doesn't have is `UnknownObjectId`; a target of the wrong kind for its op is `InvalidArgument` (the wrong-element case, as `update_page_content`'s today); a page title, two edits on one target, or an edit on an element an earlier edit removed or under it, is `InvalidArgument`. Edits can't name elements created earlier in the same call: they have no ID yet. Any `objectID` in the sent XML, except a replaced OE's own on its root, is `InvalidArgument` (no moves, as the No-moves rule).
>   - **No empty containers** (backlog 51's rule, applied before the rebuild): removing the last OE of an Outline is `InvalidArgument` with a `userAction` to delete the box with `delete_page_content`; the last OE of a cell, with one to replace it with an empty line instead; the last row of a table, with one to remove the table's own OE.
>   - **Which XML each check reads:** step 1's checks (the HTML check, the path and link dialogs) read the sent fragments, against step 1's read; step 4's read the rebuilt Outlines, against step 3's read.
>   - **Rebuilt Outlines** carry every element step 3 read, byte-for-byte as read, except the edits. So the whole-Outline rule holds by construction, and an OE another writer added under the Outline before the lock is kept, not deleted.
>   - **Tables not yet measured:** row inserts and removes in a table with merged cells, a table nested in a cell, and a cloud notebook are live-checked in story 4; any case that fails there is refused with `NotSupported` before release (spine l.327 lists them as unmeasured).
>   - **Protected sections:** every edit names an `objectID`, so without the section's read grant the call is `ReadNotGranted` before the page is read (AD-17).
>   - **Result:** as `update_page_content`'s, with the basis of AD-17 (below) and `meta.newObjectIds`: one entry per inserting edit, in edit order, holding the new element's `objectID` and, for a row, its cells' and their OEs' IDs, in document order, found by position in the read-back; an element not found is `null` with `readBackDiffers`. Every table OE that OneNote re-created under a new ID in a rewritten Outline (edited or not) is listed in `meta.replacedObjectIds` (old to new) with its new hash in the basis, so the caller can replace the old key; the read-back warning stays as today (backlog 52).

**Changed bullet** "Whole Outlines" (AD-7 l.287): add at its end: "`update_page_elements` builds such Outlines itself (below)."

### 4.4 AD-7 `PageWrite` HTML check, unchanged text and existing links (Q7, Q8)

**Old** (AD-7, HTML bullets, l.305): "An unchanged one on the same existing element is allowed, so other edits to such a page still work; without a read grant every one counts as new."

**New:**

> - An unchanged one on the same existing element is allowed, so other edits to such a page still work; without a read grant every one counts as new. A `one:T` counts as unchanged when its OE has the same `objectID` and its HTML equals the text as read after one normalisation on both sides: inside a tag, as `HtmlStopgap`'s HTML5-style tokenizer (`Tokenize`) finds tags, every run of whitespace, CR and LF included, counts as one space. Text outside tags compares exactly. A text on which the tokenizer and the plain tag scan disagree counts as changed. The bytes sent are never changed (Phill, 2026-12-07, efficient page edits Q7). The exact form of OneNote's line breaks is captured from a real page before this rule is built (story 2); if a break falls inside a quoted attribute value, the rule is worded from that sample (the link check already reads an `href` without tabs and line breaks, as a browser does, `HtmlStopgap.TrimmedUrl`).
> - **Existing links** (Phill, 2026-12-07, efficient page edits Q8): an `onenote:` link whose `href` equals the `href` of a real link in the same OE (same `objectID`) on step 1's read (and step 4's) passes the link-form part of the allowlist, even where the form alone would be refused (such as OneNote's own `onenote:#…&base-path=…`). "Equals" compares the value as the link scan reads it (`HtmlStopgap.ReadLinkTargets`), before the entity-decoding stages. Every other part of the check still applies, including the refusal of a control, invisible-format or text-direction character, line or paragraph separator, or lone surrogate in every link target, new or not (AD-7 l.300). Without a read grant nothing is existing. New links keep today's forms (`get_hyperlink_to_object`'s included).

### 4.5 AD-17, the date and the new tool's basis (Q3, Q4, Q6)

**Old** (l.904): "The server never replaces a caller's basis date with the live one, even when every hash matches. A date mismatch returns `StaleWrite`, and the caller re-reads."

**New** (the sentence after it, on backlog 50, stays as it is):

> - **A date that moved with nothing else** (Phill, 2026-12-07, efficient page edits Q6, superseding decision 2a, whose condition, "only if it loops in practice", was met): for `update_page_content` and `delete_page_content`, when the basis date differs from step 3's but the basis carries a `pageHash` equal to step 3's, the write goes on with step 3's date sent to COM and the warning `dateMoved`. Reported causes (2026-12-07, one session on another PC, cloud notebook, mostly undisplayed pages): `create_page` with `parentPageId` elsewhere in the section, and a bump about 2 s after the caller's own write, each with `pageHash` unchanged; not reproduced here; the second differs from the undisplayed-page measurement above (local and cloud), likely because a page was displayed (inferred). Otherwise a date mismatch returns `StaleWrite`, and the caller re-reads. `delete_page_content` gets the same rule (O3): a moved date with a matching `pageHash` deletes, with `dateMoved`. A page delete keeps its rule (below). In a protected section without a read grant nothing changes: its basis can't carry a hash.

**Changed** l.902 ("`dateExpectedLastModified` comes from the basis.") and AD-7 step 5 (l.273, "It also passes the date to the COM methods that take one"): add "except where this AD sends step 3's date (a moved date, below; `update_page_elements`)".

**Changed** l.896 ("So a page delete, or any edit to that Outline (every edit sends whole Outlines), made with an older basis returns `StaleWrite`."): "So a page delete, or an `update_page_content` of that Outline (which sends it whole), made with an older basis returns `StaleWrite`; an `update_page_elements` call doesn't compare the Outline's hash (below)."

**Add** after "What each write compares" → "An edit (`UpdatePageContent`) compares …" (the existing term "element edit" at l.900 keeps its meaning; the new text names the tool):

> - **An `update_page_elements` call** compares the basis hash of each element it replaces or removes (for a row, the hash of every OE in its cells; for a table's own OE, that OE's hash), and nothing else: the server rebuilt the Outlines from its own read under the lock, so a change elsewhere, in the same Outline included, can't be lost, and an anchor or parent needs only to exist. A `replace` or `remove` whose target's hash the basis lacks is `InvalidArgument`, with a `userAction` to read the element (`get_page_content`, or `read_result` `expand` on a large page) for its hash: the partial-basis fill doesn't apply to this tool, whose only check is these hashes. The basis date isn't compared: one that differs from step 3's gives the warning `dateMoved`, never `StaleWrite`, and COM is sent step 3's date. Chained calls will often see `dateMoved` (the reported 2 s bump); the guide says it needs no action. A `pageHash` in its basis is ignored. The caller needs to send only the targets' hashes, not the whole basis.
> - **Its result's basis** (Q4) carries `lastModifiedTime` and `pageHash` from the read-back and `elementHashes` only for the elements the write changed or created, their ancestor OEs and Outlines, and the table OEs re-created under new IDs (`meta.replacedObjectIds`), so the caller merges them into the basis it holds and drops the old keys.

### 4.6 AD-9 and AD-14

- AD-9 Warnings: add `dateMoved` (AD-17), a text without page content. Envelope (l.604, l.614): the body is `xml`, `markdown` (AD-4 Markdown read) or `meta.binary`; the text-block rule's header line leaves out `markdown` as it leaves out `xml`. Add `meta.newObjectIds` and `meta.replacedObjectIds` (AD-7). No new error code: the wrong-element case stays `InvalidArgument` (closed list, l.623).
- AD-9 error rows (l.667 `InvalidArgument`, l.671 `ReadNotGranted`) and the backlog 50 page-write note (l.632, "fix the XML"): name `update_page_elements` beside `update_page_content`; its `userAction` for a write OneNote refused says to fix the edits, since the server built the XML.
- AD-14: `update_page_elements` has no COM method of its own and follows `verb_noun`, named by intent like `create_page` (20 characters, under the 27-character limit). It, `compact`, `format` and `includeHashes` on `get_page_content`, the `markdown` body field, `dateMoved`, `meta.newObjectIds` and `meta.replacedObjectIds` are additions: the next minor after the newest tag, 0.14 (`v0.13.0-rc.3`, checked 2026-12-07). The Q7 and Q8 changes accept more and change no schema.

### 4.7 Memlog and research note

- Memlog: one entry per owner decision (Q1–Q10), dated, as the spine's decisions are recorded today; one `(event)` recording §1's reported figures with their conditions (§6 O1), marked "reported, one run on another PC, not reproduced here"; one `(event)` for the Fable review and the owner taking all 35 findings.
- Research note (`epic-read-only-release/research-onemore-lessons.md`): one row for the 2026-12-07 check (no paragraph-level write; whole changed Outlines sent; no CR/LF normalisation; one OE added bumps every element's date in the Outline), with the pages and file read and the commit, as the project's CLAUDE.md asks.

### 4.8 Spine places that name `update_page_content` today

Each gains "and `update_page_elements`", or the reason it doesn't:

| Spine place | Change |
| --- | --- |
| AD-4, the two server changes to sent XML (l.145) and AD-7's `z` cut (l.306) | apply to the rebuilt XML; the edits' fragments get no other change |
| AD-7 step 8 and AD-11's redraw bounce (l.276, l.725, l.732, l.741) | apply as for `update_page_content`; its description carries the same sentence |
| AD-7 dark-background switch (l.308) | wraps its `UpdatePageContent` call as well |
| AD-8 attachment copies (l.519) | "`update_page_content` and `update_page_elements` never copy". A `remove` of an OE holding a file is then in the same position as removing it with `update_page_content` today: no file copy is taken |
| AD-9 `meta.journalEntryId` (l.606) | carried as for `update_page_content` |
| AD-9 rows (l.632, l.667, l.671) | §4.6 |
| AD-17 l.896, l.902, step 5 l.273 | §4.5 |
| AD-21 Writes list (l.1053) | adds `update_page_elements`; without a read grant it is always `ReadNotGranted` (every edit names an ID) |
| Coverage row 15, `UpdatePageContent` (l.1105; also l.1120, l.1127) | adds `update_page_elements` |

### 4.9 Guide, docs and wording (story 6)

`plugin/skills/guide/references/page-writes.md` and the `guide-plugin` copy, the page-editing recipes in `SKILL.md`, the README, and the site pages `features-and-limits.md`, `for-agents.md` and `permissions.mdx`:
- Prefer `update_page_elements` for an edit of a few lines or rows; `update_page_content` for a new Outline or a rewrite. Read with `compact: true` when editing; use the Markdown read to find lines, not to `replace` them.
- Send only the targets' hashes to `update_page_elements`; merge the result's hashes into the basis you hold and drop the keys in `meta.replacedObjectIds`.
- Minimal OEs are accepted on write: `objectID`, `quickStyleIndex` or `style`, `List`, `T`.
- Send text back as read; line breaks inside tags no longer matter (after story 2).
- `dateMoved` means only the date moved and needs no action; `StaleWrite` still means re-read.
- Layout: lock column widths with `isLocked="true"` or OneNote re-fits them; a table's row count is its `expand` child count minus one when the table has a `one:Columns` element.
- `get_hierarchy` dates aren't a page's basis.
- **Permission-form wording** (Fable finding 19; Phill, 2026-12-07): the server and guide say the form "shows the user a permission form in the chat", as a fact. They change to say the form should appear in the chat, and if the user doesn't see it, give the grant command. Exact strings: the description of `request_permission` (`src/OneNoteMcp.Server/Tools/PermissionTools.cs:35`, "Shows the user a permission form in the chat …"); every copy of "shows the user a permission form in the chat" and "answers in the permission form in the chat" in `src/OneNoteMcp.Core/Access/FormRouteWords.cs` (lines 20, 24, 33, 38, 47, 56, 60, 64, 67, 74, as of 2026-12-07); and `plugin/skills/guide/SKILL.md` line 34 (and its `guide-plugin` copy). Wording only, no schema change. The existing fallback text ("If no permission form appeared in the chat, …", `WriteGrantDialog.cs:48`) stays.
- **Desktop-app update step** (Phill, 2026-12-07): the README (l.277 and l.423) and the site (`install/desktop-app.mdx`, and the other site pages that say it) tell desktop users to open the marketplace's menu and choose **Check for updates**; the desktop app has no marketplace list there, so that step is wrong. It is corrected once the real place is found (§6 O4).

## 5. Implementation handoff

**Scope: moderate.** A spine amendment and a new epic; no replan.

Epic: "Efficient page edits" (Q10), after the docs-site epic and before the 1.0 integration run. Six stories, in build order:

1. **Compact read** (Q5, §4.1): `compact` on `get_page_content`, cut by text span, stored compact for `read_result`. Verify: on a captured large page, compact output is smaller and each element's hash equals the full read's (compared per element, since compact can change whether the result is inline); the size of `meta.basis` is recorded beside the body's; live, before release, minimal OEs written on a page with two authors keep each line's own author attributes (compared attribute by attribute, not by hash).
2. **Line breaks and existing links** (Q7, Q8, §4.4): capture a real page with line breaks inside tags and an `onenote:#…&base-path=` link as a fixture first, and word the rule from it. Verify: that page resent on one line passes the HTML check; the same link in another OE, a new disallowed link, and an existing link holding a control character still fail.
3. **Date drift** (Q6, §4.5): `dateMoved`. Verify: unit tests; live, `create_page` with `parentPageId` then an edit of a sibling with the earlier basis goes through with `dateMoved`, recording whether the page was displayed.
4. **`update_page_elements`** (Q1–Q4, §4.3, §4.5, §4.8): the tool, its rebuild, basis and result. Verify: unit tests per edit kind and refusal (empty containers, missing target hash, marker IDs); live, one row appended to a large table page, a cell edited, a row removed, then `restore_from_journal` restores the old content as a new page; an OE added concurrently in the same Outline survives; row edits in a merged table, a nested table and a cloud notebook are tried, and any that fail are refused before release.
5. **Markdown read** (Q9, §4.2): Verify: on captured fixtures (headings, nested lists, a table, a link, an image, an equation, and a line whose text looks like a marker), the Markdown keeps every line's text and order, each marker names the OE's `objectID`, the marker-like text comes out escaped, and nothing a read without a read grant would withhold appears.
6. **Guide, docs, wording and contract** (§4.9; 0.14 snapshot). Verify: the permission-form strings named in §4.9 no longer state the form as shown, and say to give the grant command if it doesn't appear; `claude plugin validate --strict` on the staged plugin; the guide's, README's and site's recipes name only shipped tools and options; the desktop update step is correct or still marked open (§6 O4).

Handoff: once the owner approves this proposal, the spine amendment is applied from §4, `bmad-ticket` slices §5 onto the board, and `bmad-build` builds one story per session. Success: the reported update (16 rows, 9 cell edits) repeated with the new tool costs a fraction of 513k tokens (measured in story 4's live check, not promised here).

## 6. Questions raised by the review

Raised while applying the Fable findings. O1–O3 are answered in §0; O4 stays open (story 6).

- **O1 — Conditions of the reported figures** (answered, §0). For the memlog event and the spine wording: was the page displayed in OneNote during the writes, local or cloud notebook, which OneNote build, and how many runs? Especially the 2 s date bump after our own write, which the spine's measurement contradicts for undisplayed pages.
- **O2 — Hashes in the Markdown read** (answered: out unless asked). Leave `elementHashes` out by default with an option to include them (as §4.2 says), or always include them? Recommended: out by default (smaller); a `remove` then needs one `expand` or an include. Note this adds one more read option.
- **O3 — `delete_page_content` and a moved date (answered: yes).** It checks the same page-XML date and can meet the same spurious `StaleWrite`. Give it the same rule (a matching `pageHash` writes with `dateMoved`), or leave it as is? Recommended: the same rule.
- **O4 — The desktop app's real update step** for the guide plugin: where is it, so the README and site can be corrected?

The ten original questions (Q1–Q10) and the options weighed for each were asked through the team lead on 2026-12-07; the answers are in §0.
