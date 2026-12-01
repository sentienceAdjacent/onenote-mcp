---
title: 'Findings: a protected page''s date without a read grant'
type: 'spike-findings'
findings_for: '28'
status: 'final'
created: '2026-12-01'
machine: 'Desk work at d5a3705; live test on build 4d510ff''s code, OneNote desktop, one local throwaway notebook. The OneNote build was not recorded.'
evidence: 'The code and spine at d5a3705, earlier findings docs in this repo, and public pages (OneMore developer docs, Microsoft''s API reference) read on 2026-12-01. Live sitting on 2026-12-01 with Phill; times are UTC. The sitting notes stay outside the repo.'
---

# Findings: a protected page's date without a read grant

The live test ran on 2026-12-01, one run of each step. Phill's decisions (Inbox, 2026-12-01) are at the end. Labels: **measured** is from Live results (L0 to L4) or the findings doc named; **seen** is what Phill saw or said; **read** is from the code or spine at `d5a3705` (file:line); **inferred** is reasoned from those. "Protected" means marked or protected by path (AD-21). "Without a grant" means no read grant held at the call's start.

## Short answer

1. **No tool returns a protected page's date without a grant** (read; L0 and L2 measured it for `get_hierarchy` and `create_page`). Raw COM does while the section is unlocked (measured, part 2).
2. **The protected section's own date, shown without a grant, moved twice during one typing session on one page, each value 1 to 2 s before the read that saw it** (measured, L1, one run; key times not noted), and is shown while locked too. So edit times in the section are already visible; that this holds for every page in it is inferred.
3. **The server confirms a right guess of a page's date** (measured, L3): a wrong one was `StaleWrite`, a right one `ok`. The section's date gave the right guess first time, for a page just created. L3 covers page writes; for a permanent delete the guess test is read from the code.
4. **A write-grant-only caller can overwrite a protected page's title** (measured and seen, L2). A separate bug.
5. **A page's date would be a poor conflict check:** it didn't move in the 10 s watched after our own write to an undisplayed page, and the hash did (measured, L4, page-XML date; for the hierarchy date inferred). It would add which page was edited, the kind of fact AD-21 already withholds (inferred).
6. **Recommended: no, don't show the date. Phill decided otherwise:** dates may be shown, a date-only basis stays accepted, a permanent delete there will need the read grant, and the token becomes a story. See Decisions.

## Live results

2026-12-01, local notebook A, a throwaway protected section, no read grant until L4. One run each.

| Step | Done | Result | Label |
|---|---|---|---|
| L0 | `get_hierarchy` at `pages` | The section's element with its date and `encrypted="true"`, no pages; the section's ID in `meta.withheld` | Measured |
| L1 | Section at `self` every 5 s, 18:12:27 to 18:16:27, no typing | Date stayed 18:11:57 | Measured |
| L1 | Every 3 s, Phill typing | At 18:17:50 the date was 18:17:48; at 18:17:53 it was 18:17:52; then no change for 75 s | Measured |
| L1 | What Phill did | Typed three words, cut to one, pressed Enter twice and deleted those; exact time not noted | Seen |
| L1 | Section locked | Element with `encrypted`, `locked`, `isCurrentlyViewed` and its date (18:33:03); at `pages`, no pages | Measured |
| L2 | `create_page` | An ID, no date | Measured |
| L2 | Phill titled it "Keep me"; then an ID-less `one:Title`, no basis | `ok`, `noBasis`, `readBackWithheld` | Measured |
| L2 | The page | Its title became "Replaced" | Seen |
| L3 | `create_page` (18:23:07.988 to 18:23:08.360), another page on screen | The section's date right after: 18:23:08 | Measured |
| L3 | Empty `one:Page`, basis 17:23:08 | `StaleWrite`, 598 ms | Measured |
| L3 | The same, basis 18:23:08, from the section's date | `ok`, 792 ms, the first real guess. A journal entry was saved; the section's date became 18:23:09 | Measured |
| L3 | The page | Empty | Seen |
| L4 | The L3 page read, under a `once` grant | Date 18:30:08, though our last write was the empty update at about 18:23:09. Phill isn't sure whether they clicked it about then: not isolated | Measured, seen |
| L4 | New page S, not on screen, read at 0, 15, 60 and 67 s | Hash and date equal each time (18:31:42) | Measured |
| L4 | Phill typed one word on S | At 73 s a new hash, date 18:32:53; 20 s later another new hash, date 18:32:55 | Measured |
| L4 | One Outline added to S, page P on screen (seen) | Hash changed at once and held for 10 s; date stayed 18:32:55 | Measured |

What this shows, and doesn't:
- **L1** is one typing session on one page; which keystroke moved the date isn't known. The two values were 2 s and 1 s older than the reads that saw them, so it can be polled. The locked date (18:33:03) isn't explained.
- **L3 corrects the desk claim** that a right guess could be traceless: it left a journal entry and moved the section's date. It left the content unchanged (seen); the page's date wasn't read then. What a wrong guess leaves wasn't checked; by the code, no journal entry. The guess was for a page just made, whose time the caller knows anyway. Inferred, not tried: after a user's edit the section's date would be a good first guess for that page, and trying it on each known page ID would say **which** page was edited.
- **L4, hash:** still for 67 s on a new page nobody touched, and it sees an undisplayed edit. One sample. The second change after typing isn't explained (more typing, or OneNote settling). A page holding our own content was watched for only 10 s.
- **Which dates:** L3 and L4 cover page writes and the page-XML date. For the permanent delete, the guess test and the date's weakness are read or inferred: the caller's date is compared with the page-XML date (`PermanentDeleteUseCase.cs:380-389`), and OneNote is then sent the hierarchy date the server read (`:403`).
- **L4, date:** S's date was not the time of the read, against OneMore's claim. The L3 page's later date adds one unisolated case to the Deferred row "Whether showing a page moves its page XML date": if viewing moves it, a date basis would also be falsely stale.

## Which reads expose the date

### Raw COM

| Call | Protected page's date? | Basis |
|---|---|---|
| `GetHierarchy` listing pages | Unlocked: yes, on each `one:Page`. Locked: no pages are listed | Measured: part 2 constraint 15 recorded the pages' hierarchy dates after protecting; part 1 constraint 11 (locked: no pages listed anywhere) |
| `GetHierarchy` at the section, or `sections` from above | Not a page's. The section's own date, yes, unlocked or locked | Measured: the date became the time of the protect (part 2 constraint 15); it moved twice during one typing session on one page, each value 1 to 2 s before the read that saw it, and shown while locked (L1, one run, through our tool, which returns the element unchanged) |
| `FindPages`, `FindMeta` | Unlocked: the pages are listed. Locked: none | Measured (part 1 constraint 11). That each carries its date is inferred: the search cache reads that attribute (`FindPagesUseCase.cs:108`) |
| `GetPageContent` | Unlocked: yes, the root's date. Locked: error | Read (`PageBasis.cs:66`); the locked error is recalled from CLAUDE.md (`0x8004201b`), not read or run here |
| `CreateNewPage` | No, only an ID; a date needs a second read | Read (`CreatePageUseCase.cs:191`) |
| `UpdatePageContent`, `DeletePageContent`, `DeleteHierarchy` | Never returned, but a wrong expected date is refused (`0x80042010`), so each tests a guess | Measured on plain pages (part 1 constraint 3, part 2 constraint 1) |
| Windows | No date. The current page's ID is given | Measured (spike 4.12 implication 14) |
| `SyncHierarchy`, links, parent | No date | Read |

"Part 1" and "part 2" are the write-probes findings in epic-safe-writes and epic-hierarchy-writes-and-deletes.

### Our tools, without a grant

| Tool | What comes back | Where it is stripped or refused (read) |
|---|---|---|
| `get_hierarchy` from above | The section's element and date; its pages removed at scope `pages` | `GetHierarchyUseCase.cs:62-63`, `SearchResultFilter.cs:61` |
| `get_hierarchy` on the section | `self`, `notebooks`, `sections`: the section's element. `children`, `pages`: dialog or `ReadNotGranted` | `GetHierarchyUseCase.cs:47-57` |
| `get_hierarchy` on a page; `get_page_content`; `get_binary_page_content`; parent and links of a page | Dialog or `ReadNotGranted` | `GetHierarchyUseCase.cs:42`, `ReadAccess.cs:182` |
| `find_pages`, `find_meta` | Hits dropped before any read; section IDs only | `FindPagesUseCase.cs:88`, `SearchResults.cs:53` |
| `create_page` | `meta.pageId`, no date (measured, L2), no read of the new page | `CreatePageUseCase.cs:74-77` |
| `update_page_content` | `noBasis` and `readBackWithheld`, no `meta.basis` | `PageWrite.cs:688-694` |
| `delete_page_content` | `ReadNotGranted` | `PageWrite.cs:924` |
| Page permanent delete | No date; a date-only basis is compared. No dialog can name the page, so it needs the notebook's stored permanent-delete grant | `PermanentDeleteUseCase.cs:284`, `389`, `693` |
| Page soft delete, page move out | `NotSupported` before any date check | `SoftDeleteUseCase.cs:196`, `MovePageWrite.cs:335` |
| `set_page_level`, page reorder, a subpage create | `ReadNotGranted` | AD-21 Writes |
| `get_windows`, `navigate_to_url` | The section; the page ID left out; no dates | `WindowPages.cs` |
| `list_journal` | Entries of a protected section left out, with no sign of it (and `takenAtUtc` is our write's time, not the page's) | AD-21 |
| `sync_hierarchy` | A fixed warning | `SyncHierarchyUseCase.cs` |
| `restore_from_journal`, moves in | New IDs, no dates | AD-8, AD-7 |

The write pipeline reads the date under the write grant (AD-7 step 3); nothing returns it.

### "Nothing gives a date" has three exceptions (read and inferred)

- **A date read under a grant that has since ended** still works as a date-only basis. So the path is reachable, but not for a page never read.
- **A page moved in:** the caller knew its date before, and a move keeps it (measured between plain sections, round-2 spike row M1; into a protected section, inferred).
- **Guessing** (measured, L3). `WritePipeline.cs:216-218` checks the basis after validation and before the snapshot, so a wrong guess costs no write and no journal entry (read); it took 598 ms. An empty `one:Page` is accepted, and a right guess left the content unchanged (seen; the page's date wasn't read then), but it saves a journal entry and moves the section's date (measured). OneMore found, in one static snapshot, that a section's date was at or after its newest page's in all 119 sections with pages. The section's date is the guess: right first time on a page just created. All 256 dates in the XML test fixtures, and every date in the sitting, are whole seconds. For a permanent delete, a right guess deletes (read, not run). The caller needs the write grant and the page's ID.

### A related gap found on the way

AD-17 says such a write "can only add new content". The check looks for hashes, `removeObjectIds` and any `objectID` (`PageWrite.cs:591-600`). A `one:Title` whose OE has **no** `objectID` passes it, and `PageWriteCheck` has no Title rule (read). `restore_from_journal` relies on an ID-less Title setting a new page's title. L2 confirmed it: with no basis and no read grant, a `one:Title` without IDs **replaced** the title Phill had typed (measured, seen). So AD-17's sentence is wrong as built. Other page-level items sent without IDs (page settings, `Meta`, `dateTime`) weren't looked into. It needs its own bug ticket whatever is decided here.

## What AD-21 protects, and what a date gives away

AD-21's stated harm is the model reading a section because the user unlocked it. A date is not content. But Phill's decisions have treated facts *about* the pages as protected too: how many there are (backlog 7), where they sit (3.4, 3.14), which one is open (4.6), whether journal entries exist (backlog 27). Accepted as visible: the section's name, ID, path, lock state and date; and testing whether an unguessable page ID exists (5.2 N6, since superseded for page reorders). By that line:

| What would be shown | What it gives away | Weight |
|---|---|---|
| The date from `create_page`, read at the create | When the caller itself made the page | None at that moment |
| The date after the caller's own update | On a page that isn't displayed the date stays at its earlier value (measured), so this can be the **user's** last edit time, not the caller's write | Real |
| Dates of pages whose IDs the caller holds, on request | An edit signal: polled, it says when the user worked on that page (inferred) | Real |
| Dates of withheld pages in `get_hierarchy` | One per page, so also the page count, with the IDs or not | Highest; reverses backlog 7. For a section with one page, no more than its section's date |
| The section's date (today) | It moved twice during one typing session on one page, each value 1 to 2 s before the read that saw it (measured, L1, one run; key times not noted). Whichever page: inferred | Real, and already shown; no decision names it |

Over time a date is a diary-like trace: when someone writes, how often, and which page gets attention. That holds for a health or personal journal even with no text shown. It also outlives the question asked, because the values stay in the conversation.

## What it would buy for AD-17

The writes that could use it, without a grant:

| Write | What a conflict check prevents | Value |
|---|---|---|
| `update_page_content` adding Outlines | Little. Nothing is replaced, so a concurrent edit isn't overwritten; step 3's date still goes to OneNote, which covers a displayed page between that read and the call; the page is journalled | Low |
| The same with an ID-less Title | A title the user changed | Real, but better fixed by refusing it |
| Page permanent delete | Deleting what the user typed since. Needs the stored permanent-delete grant; the journal holds an encrypted snapshot | Real |

Two limits:
- The caller gets no page list, so it mostly holds IDs of pages it made or once read.
- **The date is the weak half of AD-17.** A stale date went through on an undisplayed page (measured, spike 1 row 18), and the date didn't advance there (measured, part 1 constraint 4; in L4, in a protected section, it didn't move in the 10 s watched after our own write). The half that catches it, the hash, is what AD-17 refuses without a grant.

So the ticket's premise needs a correction: showing the date would not give reliable conflict detection, mainly detection of edits made in OneNote's window (measured moving in L4) and perhaps synced edits (not measured).

## The alternatives

| Option | Conflict check | Leak | Cost |
|---|---|---|---|
| A. Say "no basis" (today, written down) | None | None new; the guess test stays | Wording |
| B. Show the date (from the create, or all) | Weak | Above | Small code; a read after the create; an AD-21 exception |
| C. Ask for the read grant | Full: date and hashes, and the caller sees what it changes | None beyond consent | None: works today. The model gets the content too, more than the check needs, and an unattended run can't ask |
| D. Opaque token | Full-page hash, compared inside | One bit per attempt | A new basis field (AD-14), a store, spine and skill text |
| E. Server compares by itself, nothing shown | The same hash | One bit per attempt, and no caller choice | Smaller than D, less clear |
| F. Refuse a date-only basis without a grant | None | Closes the guess test | One more check; combines with A, C or D |

### D, the opaque token, worked through

- **Issue:** only in the result of this server's own successful write to a protected page without a grant (`create_page`, `update_page_content`, a restore, a move in), from a read made under the lock. Never from a read tool, so it can't become a polling API.
- **What it is:** a random value, meaning nothing outside the process. The server keeps page ID, section key, page-XML date, `pageHash` and expiry in memory, capped as `IssuedPathCaches` is. It must not be derived from the date or hash: an equal value for equal content would be a comparison oracle. An encrypted stateless token would survive a restart but needs a key and can't be made single-use.
- **Use:** `basis: {token}`. Under the lock the server compares the stored hash with step 3's read; different is `StaleWrite` with no detail. Step 3's date goes to COM as today. The caller never chooses the compared value, so the hash oracle that 2.9's security review closed stays closed.
- **What remains:** "this page did or didn't change since my own write". Make it single-use on either answer, and refuse a write with no content, so that each answer costs a write visible in OneNote. L3 shows why: an empty write is accepted today. Unlimited retries would make it a free edit poll.
- **Better than the date:** it catches COM edits to an undisplayed page, shows no time, and dies with the process.
- **Worse:** a restart, a second server process or expiry loses it, and the answer must then be an explicit "token unknown", not `StaleWrite`. Protecting the section, or closing and reopening the notebook, changes the IDs, so it dies there too. If OneNote settles a page after the write (layout, sync), the hash moves with no edit and the answer is falsely stale. L4 saw none in 67 s on an empty new page and 10 s after our own Outline (one sample). It must be tied to the section's current protection: if the section is no longer protected, the normal basis applies.

### E, comparing inside with nothing shown

The server remembers its last write's hash per page and, on a `noBasis` write, adds a warning or refuses. No contract change, but AD-17 makes the basis the caller's statement of what it last saw; with two agents on one server, the memory is whichever wrote last. A refusal also needs an override, which is a new argument anyway. A warning after the write leaks the same bit and stops nothing. D is the cleaner form.

## The strongest case against

**Against "no":**
- The section's date is already shown, and it moved twice during one typing session (measured, L1, one run). A one-page section's edit times are visible today, so withholding the page's is inconsistent.
- A create's date tells the caller only what it knows, and would give the one caller with an honest need something to pass.
- Refusing the basis leaves unchecked writes in the sections people care about most, and the permanent delete is one of them.

**Answer:** the create's date is harmless and nearly useless: it can't see a COM edit to an undisplayed page. A weak check that reports "unchanged" is worse than `noBasis`, which says plainly that nothing was compared. The section's date being a live edit signal weakens the secrecy argument (the page's date adds only *which* page), but not the second: L4's date didn't move in the 10 s watched after our own write to an undisplayed page.

**Against F:** it takes the only check from a caller whose grant has just ended. It can ask for the grant again (C). And few will guess dates: it needs a write grant and a page ID, and the section's date already says when. But L3 shows the answer is cheap, and per page. The rule protects little and answers a question it shouldn't.

**Against D:** a store, a contract field, expiry and several new error paths, for a write that only adds. Without the permanent delete there would be no case for it.

## Prior art

- **OneMore** (public docs, read 2026-12-01) skips locked or encrypted sections, and found no reason to work around it. Its "Design - Page Identity" page says that in every one of 119 sections with pages, and 9 notebooks, the section's and notebook's date was at or after its newest page's: one static snapshot. It didn't test whether a page move or a creation-date edit moves them. Its "OneNote Defects" page says the page-XML date always equals the time of the read; the research note (row 3) didn't reproduce that, nor did page S in L4. If it ever did, a page-XML date basis would always be stale. It has no model of a caller allowed to write but not to read, so nothing there answers the question.
- **Microsoft's** API reference only says a non-zero date must match the actual one. Nothing about protected sections.

## Live test plan

Run on 2026-12-01; results above. Kept as written before the run, so its "free guess test" and expected outcomes are the plan's.

With Phill, about 20 minutes, through the dev server's existing tools. **No new code.** Notebook A is the throwaway test notebook, local, with a write grant. Main session first: `list_grants` shows no read grant for the section; warn Phill before any dialog. No content is read without a grant.

| Step | Settles | Phill does | Main session does | Seen in OneNote |
|---|---|---|---|---|
| L0 | Setup | In notebook A, makes section "Date probe" with one page "P", sets a password, leaves it unlocked and on screen | `get_hierarchy` of the notebook at `pages`: the section has its date, no pages, and is in `meta.withheld` | The new section |
| L1 | Is the section's date already an edit signal? | Types one word on P; later presses Ctrl+Alt+L, then unlocks | `get_hierarchy` `self` on the section before, then 5, 30 and 60 s after the typing; once while locked | One word; the section locks |
| L2 | Does a create return a date? Can an ID-less Title overwrite a title? | Types a title on the new page when asked; says what it shows afterwards | `create_page`; after Phill's title, `update_page_content` with a `one:Title` without `objectID` and no basis | A new page "Q"; its title changes, or not |
| L3 | Is the date-only basis a free guess test? | Keeps another page on screen; says afterwards whether R changed | On a **fresh** `create_page` ("R"), an empty `one:Page` with basis dates around the create's second: one an hour old, then up to ±4 s. At most 10 calls. Notes each code and time taken | Page R; nothing else expected |
| L4 | Would a token's hash hold still, and does the date move? | Accepts the read-grant dialog for 5 minutes ("once"); about 60 s after the create, types one word on page "S" when asked, then goes to page P | `get_page_content` of R, which asks for the grant; then `create_page` ("S") and `get_page_content` at 0, 15 and 60 s (hash and date), then after the typing; then one added Outline with S not displayed, and one more read | Page S, the dialog in the terminal, one word, one Outline |

Order matters: L1 to L3 before L4's grant. Stop a step if OneNote shows a dialog or sync error.

- **Reading L1:** moves on typing means the section's date is an edit signal today. Doesn't move means a page's date would be wholly new.
- **Reading L3:** a wrong date `StaleWrite` and one right date ok, with nothing changed, confirms the oracle. If no date matches, record that and don't widen the search.
- **Reading L4:** `pageHash` equal at 0, 15 and 60 s and different after typing means a token is workable. Equal means one sample. A date that stays after the last Outline repeats part 1's constraint 4.
- **Clean up:** Phill deletes the section "Date probe" in OneNote (and empties it from the recycle bin if he likes). The `once` grant ends by itself; `list_grants` confirms it. Journal entries of L2 to L4 age out under their usual limit.
- **Not worth a step:** raw COM dates of a protected page (measured before); a permanent delete on a guess (read in code, and destructive); a synced edit from another device, unless L4 makes a token likely.

## Stays open

- Which keystroke or save moves a section's date; whether it moves in a cloud notebook; whether a notebook's or section group's date does the same.
- Guessing a page's date after a user's edit, and telling pages apart by it (inferred above).
- Whether viewing a page moves its page-XML date (one unisolated case here).
- How long OneNote goes on settling a page: the second hash change after typing; a page with our own content beyond 10 s.
- Cloud notebooks, edits synced from another device, and sections protected by path (the same code path, inferred).
- Other ID-less page-level items (page settings, `Meta`, `dateTime`) in a write without a grant.

## Recommendation

As given to Phill before the decisions below, which differ on 1, 2, 3 and 6.

1. **Don't show a protected page's date without a grant:** not in `get_hierarchy`, not from `create_page`, not from an update's result. It is a poor check and adds which page was edited.
2. **Say so:** AD-17 and AD-21 state that such a write has no basis, and that a caller who needs one asks for the read grant. Recipe 5 of the skill loses its "may carry only `lastModifiedTime`".
3. **Refuse a date-only basis without a grant** (option F), for page writes and the page permanent delete. L3 confirms the test. It changes a rule Phill approved on 2026-11-12.
4. **Leave the section's date shown, and write that down.** It is the basis for renaming, reordering and soft-deleting the section, which need no read grant (AD-17), and removing it would change OneNote's XML (AD-4). AD-21 should say that edit times in the section are visible.
5. **Require the read grant for a page permanent delete in a protected section**, as `delete_page_content` does: no store, and the user sees a dialog when the page is read.
6. **No token now.** L4 makes it look workable; keep D as the design.
7. **File the Title bug now.**


## Decisions (Phill, Inbox, 2026-12-01)

As relayed by the main session.

1. **Dates may be shown without a read grant:** for every page of an unlocked protected section, a list of page IDs and dates, with no titles or text, and no levels beyond what is needed. This reverses backlog 7's hidden page count for such a list, and Phill was told so. The main session argued against (it shows which page, the page count and every ID). Phill: dates aren't content. A locked section lists nothing, as OneNote does. Backlog 38.
2. **A date-only basis without a read grant stays accepted.** Phill first answered refuse, and changed it when it was pointed out that with dates readable the guess test shows nothing new. No code change.
3. **A permanent delete of a page in a protected section needs the section's read grant.** Changed from "leave it", because listed IDs make a blind delete possible. Backlog 38.
4. **The section's own date stays shown;** AD-21 says so. No code change.
5. **The opaque "changed since my own write?" token becomes a story.** Backlog 39.
6. **The ID-less `one:Title` overwrite is a bug** (L2), and the other page-level items without an ID are checked with it. Backlog 37.

### What the decisions leave open

- **Which date the list gives.** The hierarchy lists its own date per page; a page write's basis needs the page-XML date, and the two can differ (AD-17). A hierarchy date passed as a basis can then be a spurious `StaleWrite`. The page-XML date costs one `GetPageContent` per page.
- **The order of the list:** OneNote's order shows where pages sit, which 3.4 and 3.14 treat as protected.
- **Reasons elsewhere in AD-21 that rest on unlisted IDs or a hidden count:** page reorder (backlog 7), a move's `position`, `get_windows` leaving out the page's ID. Their rules are not changed; their reasons are narrower.
- **With every ID listed, a write-grant-only caller can add to any page of the section,** and, until backlog 37 is fixed, probably replace any page's title there.

### Page-level items sent without an ID (read, for backlog 37)

`CheckWithoutReadGrant` looks only for hashes, `removeObjectIds` and `objectID`s, and `PageWriteCheck.Validate` has no rule for any of these, so the 2013 schema is the only gate on them: the `one:Page` attributes (`dateTime`, `pageLevel`, `name`, `isCollapsed`, `stationeryName` and the rest), `PageSettings`, `Meta`, `TagDef`, `QuickStyleDef`, `MeetingInfo`, `MediaPlaylist`, `XPSFile`. What OneNote does with each on an existing page isn't measured here, except `dateTime`: OneMore's "OneNote ID Stability" page says it changes the page's creation date and leaves its modified date. A `pageLevel` that OneNote honoured would get round 3.14's read-grant rule (inferred, not tried).

## Spine changes

Applied on this branch, marked decided and not built where the code doesn't do it yet: AD-4, AD-6, AD-7, AD-9, AD-17, AD-21, the Deferred rows "A page's date without a read grant" and "Whether showing a page moves its page XML date", and the memlog.
