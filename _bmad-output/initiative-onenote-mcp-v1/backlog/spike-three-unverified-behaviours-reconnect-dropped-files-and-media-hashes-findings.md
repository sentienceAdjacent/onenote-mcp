---
title: 'Findings: three unverified behaviours: a forced reconnect, dropped files and media hashes'
type: 'spike-findings'
findings_for: '24'
status: 'draft'
created: '2026-11-28'
machine: 'The sitting record gives no OneNote build. Server: a dev build from before 2026-11-27, version 0.10.0-rc.1; its ElementHash code was not checked to be identical to main'
evidence: 'One sitting on 2026-11-28 with Phill, on throwaway notebooks; times are UTC. The sitting notes are outside the repo.'
---

# Findings: three unverified behaviours: a forced reconnect, dropped files and media hashes

**Draft.** Phill's decisions (Inbox, 2026-11-28) are below; one question stays open for backlog 34. The Fable review ran and its five items are fixed here. Labels: **measured** is from the sitting; **read** is from the spine or the code at `a7570c9`, not from the build that ran; **inferred** is reasoned from those.

This doc also holds the AD-3 wording proposed for backlog 29, whose question came out of the same part of the sitting.

## Short answer

1. **D82: no hidden `-Embedding` OneNote was seen after Phill ended OneNote in Task Manager, and reads recovered when OneNote was reopened, on the same server process.** One sample, and an end by Task Manager is not a crash. `allowSilentActivation` was not inspected. Every read in between answered `OneNoteNotRunning`, which by AD-3 means the server refused before any activation (inferred), so the run shows that guard holding; a reconnect that reaches activation was not exercised and is still open. The windows watched are below.
2. **D183: the one file tried, a .txt dropped on empty page space, was not left loose on the page.** OneNote put an Outline around it. The `one:InsertedFile` has no `objectID`; the OE holding it has one, and has an element hash, the same in three reads. One sample. A loose `one:InsertedFile` was not produced, so whether one would have an `objectID` is unknown.
3. **D184: `pathCache` changed on every read, and a recording's OE, its Outline and the page hash changed with it.** The inference is confirmed for a `one:MediaFile` inside an OE. A page-level `one:MediaFile` has no hash, so there was nothing to compare. The effect is that a write to the recording's Outline, right after a fresh read, was refused `StaleWrite`.
4. **Backlog 29's crash part is not measured.** A crash with a Windows Error Reporting window wasn't produced, because it can't be safely.
5. **Recommended follow-up:** exclude `one:MediaFile@pathCache` from ElementHash. Filed as backlog 34, to build next session (Phill, 2026-11-28).

## D183: does a dropped file have an objectID?

Steps: one .txt file was dropped on empty page space; separately a .wav was dropped on empty space, and a recording was made with Insert > Record Audio. The pages were read.

| What was added | Where OneNote put it | `objectID` | Element hash |
|---|---|---|---|
| .txt dropped on empty space | `one:InsertedFile` in an OE, in a `one:Outline` that OneNote made around it | None on the `one:InsertedFile`; the OE has one | The OE has one; the OE's and the Outline's were the same in three reads |
| .wav dropped on empty space | Page-level `one:MediaFile` | Its own | None |
| Recording (Insert > Record Audio) | `one:MediaFile` in an OE, in an Outline | None on the `one:MediaFile` | The OE and the Outline have one each, and both changed on every read (D184) |

One sample of each. Not known: whether a file can be loose on a page without an Outline by some other route, and what other file types do.

What it means: the .txt case needs no change; the OE's hash covers it. AD-17's page-level `one:InsertedFile` rule was not exercised by this sitting.

## D184: does pathCache move a MediaFile's hash?

Steps: three reads of the page, 8 s apart, with no edit.

| Compared across the three reads | Result |
|---|---|
| `pathCache` of every `one:InsertedFile` and `one:MediaFile` | A new temp name on each read |
| The rest of the page XML | Identical |
| `pageHash` | Changed on every read |
| Hashes of the recording's OE and its Outline | Changed on every read |
| Hashes of the .txt's OE and Outline | Didn't change |
| Hashes of the other OEs | Didn't change |
| The page-level `one:MediaFile` | Has no hash, so nothing to compare |

So the only difference in the XML was `pathCache`, and only the hashes that cover a `one:MediaFile` changed. Read: at `a7570c9`, `ElementHash.IsExcluded` excludes `pathCache` only when the owner is a `one:InsertedFile`, which fits both results.

**Consequence, measured:** a write to the recording's Outline (its OEs resent, `pathCache` and `pathSource` left out, one line of text changed) right after a fresh read answered `StaleWrite` naming that Outline; nothing was written. A title edit on the same page, with the same fresh basis, worked.

Inferred, not tried: a page delete whose basis carries `pageHash` would be refused the same way on such a page.

The answer to the ticket's question is in two parts. The instability behind the reason is now measured, for a `one:MediaFile` in an OE. That a page-level one's hash would be unstable too is inferred: its `pathCache` also changed on every read (measured), but it was never hashed.

## D82: does a reconnect start a hidden OneNote?

Steps and observations, all on the same dev server in the session:

| Time (UTC) | Observed |
|---|---|
| 21:14:32 on | Reads about every 1.5 s, all ok |
| 21:18:48 | Phill ended `ONENOTE.EXE` (a normal window, not `-Embedding`) in Task Manager |
| 21:18:48.828 | The next read answered `OneNoteNotRunning` |
| until 21:36:32 | Every read answered `OneNoteNotRunning` |
| 21:37:15 to 21:57 | Every read answered `OneNoteNotRunning`, the last one included |
| 21:57 to about 22:31:33 | No reads were sent |
| 22:30:24 | OneNote returned as a normal windowed process (parent explorer, not `-Embedding`); Phill says it opened normally |
| about 22:31:33 | The next read worked, on the same server process |

Three process samplers ran; the first sampled every 300 ms:

| Sampler | Window (UTC) | What it gives |
|---|---|---|
| First (changes only) | 21:14:17 to about 21:39 | A positive log: no `ONENOTE.EXE` and no WerFault from 21:18:48 |
| Second | 21:37, due to stop about 22:02 | Weak evidence: it wrote nothing, because it logs only changes from an empty start and there was never a process in its window. Not a positive log of "none" |
| Third | 21:57:56 on | A positive log: "(none)" until 22:30:24 |

Limits:
- Ended by Task Manager, not a crash. One sample. No call was in flight at the moment of the end. The calls were read-only.
- Between about 21:39 and 21:57:56 there is no positive sampler log, only the second sampler's silence and the reads. Inferred from AD-3's no-window rule: a windowless OneNote also answers `OneNoteNotRunning`, so in that stretch the reads alone don't rule out a hidden instance.
- The second read loop's end is given as 21:57, to the minute, so for up to about a minute before 21:57:56 only the second sampler's silence covers.
- From 21:57 to about 22:31:33 no read was sent, so that stretch tests no reconnect.
- Inferred from spine AD-3: `OneNoteNotRunning` means the server refused before any activation, so the run shows the guard holding. A reconnect that reaches activation is still open.
- A process shorter-lived than the 300 ms sample could be missed.
- `allowSilentActivation` was not inspected, so the result isn't tied to a known value of it.

## Backlog 29: which process COM binds to

Not measured. A crash with a WER window was not produced (it can't be, safely), so which process COM binds to while a crashed instance's window is present is unknown. Phill accepted on 2026-11-28 that 29's crash part is not measurable today, so the WER filter is not added and the spine records why; failing open stays. The other half of the Deferred row, an old windowless OneNote still closing beside a new one with a window, was not measured either and stays open.

## What each answer means for the spine's Deferred rows

| Item | Deferred row | Proposed state |
|---|---|---|
| D82 | None today | A new row, partly settled: a real crash and a reconnect that reaches activation are still open |
| D183 | "Whether a file placed directly on a page has an `objectID`" | Partly settled, one sample: the loose case is still open |
| D184 | "`one:MediaFile@pathCache` in the hash" | Measured; follow-up filed as backlog 34 |
| 29 | "The no-window check with two `ONENOTE.EXE` processes" | Crash part not measurable; the closing-instance part stays open |

## Decisions (Phill, Inbox, 2026-11-28)

- **The recording bug:** filed as backlog 34 (`bug-a-recordings-outline-changes-its-hash-on-every-read.md`), to build next session.
- **29:** accepted as not measurable today; the WER filter is not added, the spine records why, and failing open stays.
- **The Fable review's five items:** all fixed.
- **Still open, in backlog 34:** whether a page-level `one:MediaFile` then gets an element hash. The 2026-11-19 departure (it isn't hashed) is still pending Phill's confirmation.

The spine and memlog edits below are applied after backlog 31's branch merges, because it changes the same places.

## Not probed

- A reconnect that reaches activation (every read here was refused before it, inferred from AD-3).
- A real crash, with or without a WER window; a call in flight when OneNote ends; a write when OneNote ends.
- A file loose on the page with no Outline; file types other than .txt and .wav; a page-level `one:MediaFile`'s hash (it has none).
- Whether main's ElementHash gives the same results as the 0.10.0-rc.1 build that ran (built before 2026-11-27). At `a7570c9`, a git log of `src/OneNoteMcp.Xml` and `src/OneNoteMcp.Com` since 2026-11-24 lists three commits (the diffs were not read):
  - `b56d61a` refactor: shared pipeline core, ComGateway split, one notebook-folder check, smaller contract snapshot
  - `324d6cb` 4.10: app-state recipes, README section, navigate_to focus wording, harness tidy, coverage test
  - `a7b5a72` Merge origin/main (story 4.7) into story 4.9

## Proposed spine and memlog wording (not applied)

Nothing in the spine or the memlog has been edited. Everything in this section is a proposal.

**New Deferred row (D82):**

> | A reconnect after OneNote ends, and a hidden `-Embedding` OneNote (AD-3) | Partly settled (backlog 24 sitting, 2026-11-28, one sample): after `ONENOTE.EXE` was ended in Task Manager, every later read answered `OneNoteNotRunning`, the process samplers logged no `ONENOTE.EXE` in the stretches they covered positively, and reads worked again on the same server process once the user reopened OneNote. By AD-3 that answer means the server refused before any activation (inferred), so the run shows the guard holding. Still open: a reconnect that reaches activation, a real crash, a call in flight, a write. `allowSilentActivation` was not inspected, and no sampler gave a positive log for about 19 minutes (about 21:39 to 21:57:56 UTC) |

**D183 row, replacing the text:**

> | Whether a file placed directly on a page has an `objectID` | Partly settled (backlog 24 sitting, 2026-11-28, one sample): a .txt dropped on empty page space was put in a `one:Outline` by OneNote; its `one:InsertedFile` has no `objectID`, and the OE holding it has one and a hash, the same in three reads. A loose file was not produced, so it stays unknown for that case; without an `objectID` it would get no element hash. A dropped .wav landed as a page-level `one:MediaFile` with its own `objectID` and no hash (row below) |

**D184 row, replacing the text:**

> | `one:MediaFile@pathCache` in the hash | Measured (backlog 24 sitting, 2026-11-28; dev build 0.10.0-rc.1): three reads with no edit gave a new `pathCache` each time and nothing else different; a recording's OE and Outline hashes and the `pageHash` changed on each read, and a write to that Outline on a fresh basis was `StaleWrite`. A page-level `one:MediaFile` has no hash to compare. Excluding it is a hash-rule change (AD-17), filed as backlog 34 (Phill, 2026-11-28) |

**AD-17, page-level objects.** Replace exactly these words:

> That reason is inferred from the schema (`MediaFile` extends `InsertedFile`), not measured (Deferred).

with:

> That a `MediaFile`'s `pathCache` changes on every read, a page-level one's included, was measured (backlog 24 sitting, 2026-11-28); that this would move a page-level one's hash is inferred, since it has none today (Deferred).

**AD-3, after "The check covers the whole session…" (backlog 29):**

> The check isn't filtered for crashed (WER) instances. Which process COM binds to while a crashed instance's window is present couldn't be measured safely, so no filter is added and the check keeps failing open (Phill, 2026-11-28, backlog 29).

**Row "The no-window check with two `ONENOTE.EXE` processes", replacing "Which process COM binds to is unprobed…" up to the alternative:**

> Which process COM binds to is unprobed. For a crashed instance's window it is recorded as not measurable, since a crash with a WER window can't be produced safely; no WER filter is added (Phill, 2026-11-28, backlog 29). For an old instance still closing it stays open (backlog 3 plan, manual check 3).

**Proposed memlog lines:**

> - (proposed finding) 2026-11-28, backlog 24, D82: after OneNote was ended in Task Manager no hidden `-Embedding` OneNote was seen and reads recovered on reopen without a server restart. One sample, not a crash, no call in flight, read-only, `allowSilentActivation` not inspected. `OneNoteNotRunning` means the server refused before any activation (inferred from AD-3), so the run shows the guard holding; a reconnect that reaches activation is still open. Proposed by the build session. Spine AD-3, Deferred.
> - (proposed finding) 2026-11-28, backlog 24, D183: a dropped .txt was wrapped in an Outline by OneNote; its `InsertedFile` has no `objectID`, its OE has one and a stable hash. One sample; a loose file was not produced. Proposed by the build session. Spine AD-17, Deferred.
> - (proposed finding) 2026-11-28, backlog 24, D184: `pathCache` changed on every read; a `MediaFile` in an OE changes that OE's, its Outline's and the page's hash with no edit, and a write to that Outline was `StaleWrite`. Proposed by the build session; the follow-up is backlog 34 (Phill, 2026-11-28). Spine AD-17, Deferred.
> - (proposed decision line; decision by Phill, Inbox, 2026-11-28) backlog 29: the crash part is accepted as not measurable today, the WER filter is not added, and the no-window check keeps failing open. Spine AD-3, Deferred.

## Follow-up bug ticket

Filed as backlog 34: `bug-a-recordings-outline-changes-its-hash-on-every-read.md`, beside this doc.
