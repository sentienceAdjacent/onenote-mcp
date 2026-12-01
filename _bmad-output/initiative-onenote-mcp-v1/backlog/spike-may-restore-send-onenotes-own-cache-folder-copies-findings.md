---
title: "Findings: may restore also send OneNote's own cache-folder copies?"
type: 'spike-findings'
findings_for: '36'
status: 'final'
created: '2026-12-01'
machine: 'OneNote desktop 16.0.20625.20142, one machine, one local throwaway notebook.'
evidence: "A live test on 2026-12-01 (UTC) with Phill, one run per step, relayed by the main session; and desk work at d5a3705: the spine and memlog, the code, OneMore's main branch (downloaded 2026-12-01, read, not copied), Microsoft's pages and the onent16.admx copy named below, and one read of OneNote's registry value names. The desk work didn't use OneNote or look at its cache folder."
---

# Findings: may restore also send OneNote's own cache-folder copies?

The live test ran on 2026-12-01, one run of each step. Phill's decisions (Inbox, 2026-12-01) are at the end. Labels: **measured** was recorded by a live check, cited, or by the registry read named below; **read** is from a file or page named; **recalled** is from memory, unchecked; **inferred** is reasoned from those.

## Short answer

1. **Don't send a cache-folder path.** The one fact a check would need, that this file is this page's, can't be shown from its path: the name is a short counter, 3,708 of the folder's 3,709 files match its pattern, and a write that sent a cache path left a second page naming the same cache file (2a, one run; echo or shared copy unknown). OneNote accepting such a path doesn't change this.
2. **Copy the bytes into the journal entry at save time instead**, and at restore send OneNote a server-made copy. It avoids the stale-path, reused-name, missing-copy and redirected-folder problems for new entries, and no path read from the journal is opened for them. The journal already holds image and ink bytes that way (AD-8). The costs are size, and more note content kept on disk.
3. **Hash at save, send on match** is the cheaper fallback. It stops an accidental wrong file. It doesn't stop a forged entry, whose hash can be forged too, and gives nothing back once the cache copy is gone.
4. **Live:** OneNote took a server-made copy as an attachment and as a media file, and kept both after our copies were deleted and after a restart. Not tried: the same through a restore, or into a protected section.
5. **New:** a protected page's attachment came in a third form, a plaintext copy in a subfolder of Temp that outlived the lock (one sample; watched 10 min).
6. **Decided** (Phill): no to cache paths; copy at save for deletes and whole-page replacement, plain and protected pages. See Decisions.

## What was measured before the live test

- Form per file: `{GUID}.bin` in the temp folder at the 2026-11-28 sitting, before a OneNote restart; three files in the cache folder on 2026-11-30 at 01:52 UTC; at 02:06 UTC a fresh recording in temp and a dropped .wav in the cache folder, on one page at once (AD-8 Binaries; memlog lines 459 to 462).
- Temp copies were renamed on every read; the cache copies' names held across two reads 6 s apart (memlog lines 459, 461). What decides the form isn't known.
- OneNote kept an attachment sent with its own `{GUID}.bin` `pathCache` alone (AD-8, 2026-11-13) and a recording likewise (2026-11-30). A cache-folder path and a `.bin` OneNote didn't make were first tried in step 2.

## Live results (2026-12-01, UTC)

One run of each step, with Phill, on a throwaway local notebook A, with the existing tools. All measured, as reported by the main session; its notes are outside the repo. OneNote was 16.0.20625.20142. The clean-up list was given to Phill; that it was done isn't confirmed. The plan is below.

**Step 1 (18:55).** Page A: a dropped .txt (55 B), a dropped .wav (32,044 B), a 4 s recording (.wma, 10,561 B).

- Three reads 10 s apart and one about 12 min later: all three files were `{GUID}.bin` directly in Temp, with new names on every read. Contents matched the sources by hash where there was a source. The recording's `pathSource` was its file in OneNote's Audio Cache.
- The cache folder is at the default place and is a plain folder, not a link. It holds 3,709 files; 3,708 match `^[0-9A-V]{8}\.bin$`, none has a GUID name, one is something else. **So the pattern picks nothing out.**

**Step 2 (19:02; 2a at 19:31).** Path dialogs accepted each time.

| Sent as `pathCache` alone | Result |
|---|---|
| 2b: `one:InsertedFile`, a server-made `{GUID}.bin` copy in Temp | Accepted. The read showed a new Temp name of OneNote's own, not ours |
| 2c: `one:MediaFile`, the same way | Accepted; new `mediaID` |
| 2a: `one:InsertedFile`, a cache path (page C) | Accepted. The read showed C's file under **the same cache name**, same bytes |

After our copies were deleted, B still held both files with the right hashes; Phill opened the .txt and played the .wav. After the restart in step 3 their hashes were still right.

**Step 3 (19:16 on).** A was soft-deleted.

- A's three Temp copies were there with the right hashes at 0, 1 and 10 min, after the OneNote restart (19:29, about 12 min) and at 32 min (19:48).
- After the restart, B's two files were reported as `0000082B.bin` and `0000082H.bin` in the cache folder, the same on two reads 6 s apart, hashes right. A .txt attached to B then was reported from Temp while the older two stayed in the cache.
- Both of B's files (inserted by our writes) came from the cache after the restart, and the file attached after it from Temp. Which rule decides is still inferred.
- No name reuse was seen. Reuse after a cache reset wasn't tested.

**Step 4 (19:32).** A protected section, unlocked, one .txt, read grant (once).

- `pathCache` was a **third form**: `Temp\OneNote\16.0\Exported\{GUID}\DNT\{GUID}.bin`, the only file in that folder, plain text, hash equal to the source. Today's rule would leave it out (not directly in Temp).
- Locked at about 19:37: the plaintext copy was still there at the lock and 10 min later. Copies from that page's other reads weren't looked at.

**What this means** (inferred)

- **2a doesn't weaken the case for the no.** A write that sent a cache path left a second page naming the same cache file (2a, one run; echo or shared copy unknown), and the live-read check proves less than the table first said. The read returned the path we sent: either an echo or OneNote keeping one copy of the same bytes; one run can't tell. So a path a read returns may be one a writer supplied, and save-time confinement must stay.
- **The gap may be wide.** Today's rule may restore few attachments after a restart (two files here, three on 2026-11-30; no user-dropped file was re-read after one).
- **Copy at save works at the restore end** for plain pages, by `update_page_content`, not yet through a restore, and not into a protected section. Reading a cache file or DNT file at save was shown only by the main session's hashing.
- **Protected pages:** the DNT form is one sample, and that protection causes it is inferred. Today's rule would never restore such an attachment. The plaintext copy outliving the lock is OneNote's doing, caused by our read, and is an AD-21 matter whatever is decided here.

## The ticket's points

### Which folder exactly

- **No API gives it.** `GetSpecialLocation` offers the backup folder, the Unfiled Notes section and the default notebook folder only ([enumerations](https://learn.microsoft.com/en-us/office/client-developer/onenote/enumerations-onenote-developer-reference), read).
- **OneMore guesses:** `AnalyzeCommand.ReportCache` takes a `cache` folder beside the backup folder. Its docs say "something like" `%LOCALAPPDATA%\Microsoft\OneNote\16.0\cache` (read). The guess fails when only one of the two is moved (inferred).
- **The user can move it:** File > Options > Save & Backup > Cache file location ([Guin](https://learn.microsoft.com/en-us/archive/blogs/johnguin/adding-a-file-to-a-onenote-page-via-extensibility), read; 2012).
- **Registry:** one unofficial page names `HKCU\Software\Microsoft\Office\16.0\OneNote\Options\Paths`, value `CachePath` ([laptopjudge](https://laptopjudge.com/onenote-storage-location/), read); no Microsoft source was found. Measured on this machine (2026-12-01, value names only): that key exists without a `CachePath` value, and there is no OneNote policy key under HKCU or HKLM. So it can't be read from there here; the live test found the folder at the default place, not a link.
- **Policy:** a public copy of [onent16.admx](https://github.com/nsacyber/Windows-Secure-Host-Baseline/blob/master/Office/Office%202016/Group%20Policy%20Templates/onent16.admx) (78 policies) has no "cache" in it. It has `backupfolderpath`, under the `paths` policy key (read). Newer templates weren't read.
- **Versions:** 2010 used `14.0\OneNoteOfflineCache_Files` with GUID names ([Guin](https://learn.microsoft.com/en-us/archive/blogs/johnguin/working-on-a-verification-for-printing-to-onenote), read). OneMore's samples show `16.0\cache\000007LE.bin` and `16.0\cache\00000065.bin`, and `{GUID}.bin` in Temp (read: `Archivist.cs`, `AnalyzeCommand.cs`, `CaptionAttachmentsCommand.cs`). So both forms predate us and aren't peculiar to this machine.
- **Steering:** HKCU and environment variables are writable by any program running as the user, so a registry-derived folder lets whoever changes the value choose the folder (inferred). A fixed default from the known-folder API is safest: wrong only when the user moved the cache, when it restores nothing more than today.

### Which file names

- Five names known: `000007SM`, `000007LE`, `00000065`, `0000082B`, `0000082H`. The folder's 3,708 matches use 0 to 9 and A to V only, so an upper-case, zero-padded base-32 counter (inferred).
- A forum post calls files in that folder `.bin` and takes them for page data ([Q&A](https://learn.microsoft.com/en-us/answers/questions/5050343/restoring-bin-files-to-onenote), read); another says an opened notebook is copied whole into the cache ([Q&A](https://learn.microsoft.com/en-us/answers/questions/5259314/in-onenote-what-is-the-purpose-of-the-cache-folder), read; both are users). Step 1 measured that all but one of the folder's files match, so the pattern isn't evidence that a file is an attachment. That page data is among them is inferred.
- The naming isn't documented anywhere found; the alphabet is from one folder on one machine.

### Links and reparse points

`FilePathGate.Canonical` follows links and refuses network and device targets, for file and folder alike (read: `FilePathGate.cs:41`, `:128`). Three gaps remain, all also in today's temp rule:

- A **redirected folder** passes when the link is in the folder's own path, since both sides are resolved before comparing (`RestoreAttachments.cs:27`). For the cache, a folder that is a link should be refused rather than followed (here it isn't one).
- A **hard link** isn't a reparse point, so `LinkTarget` doesn't show it (inferred).
- **Check then use:** the server checks a path, and OneNote opens it later. For a name that can be reused this matters more. Sending a server-made copy closes it on our side, because the bytes checked are the bytes copied.

### Whose file it is

- Nothing in the path or name ties a file to a page. A counter reuses names for certain once it restarts, and clearing the cache folder is a standard remedy (OneMore's Troubleshooting page tells the user to delete everything in it, read). After that, `000007SM.bin` can be another notebook's file (inferred). No reuse was seen in the live test; after a reset it wasn't tested. A write that sent a cache path left a second page naming the same cache file (2a, one run; echo or shared copy unknown).
- For a GUID, OneNote's own stated reason is avoiding name collisions (Guin, 2010, read); an 8-character counter hasn't that property outside one cache's life.

| Check | Catches a reused name | Catches a forged entry | Works after the page is gone | Cost |
|---|---|---|---|---|
| Folder and name only | No | No | While the file lasts | None |
| Size and last-write time before the entry | Partly; times can be equal or preserved | No | While the file lasts | Small |
| **Hash at save, send on match** | Yes | No: path and hash are both in the entry | While the file lasts | One read of the bytes under the write lock |
| Live read of the page's current `pathCache` set | Partly: a write that sent a cache path left a second page naming the same cache file (2a, one run; echo or shared copy unknown) | Partly: OneNote names it, but 2a returned the path that was sent | No; and a deleted page is the main case. The live file may also be newer than the entry | One COM read, which may leave another temp copy |
| **Copy the bytes at save** | Yes | No path to forge; forged bytes only put in what the forger already had | Yes | Size, privacy, time under the lock |

A keyed MAC on the entry doesn't help: the key would belong to the same Windows user (inferred).

### Protected sections (AD-21)

- Microsoft: audio and video recordings "are stored as separate files in your notebook and you cannot apply passwords to them" ([support page](https://support.microsoft.com/en-us/onenote/onenote-help-and-learning/protect-your-notes-with-a-password), read). So a protected section's recordings may lie unencrypted whatever we do.
- The copy our read of a protected page named was plaintext, in the DNT form, and was still there 10 min after the lock (step 4, one sample). Whether the cache folder holds a protected section's **attachments** in plaintext wasn't seen.
- Risk in allowing cache paths: a plain page's entry, stale or forged, names a file of a protected section, and restore copies it into an unprotected, perhaps shared, notebook, past the read grant. Today's rule already allows any `{GUID}.bin` directly in temp to a forged entry, but not the DNT form seen for the protected page, and not by a short name's reuse.
- Case against overrating it: a client with its own file tools can open cache and temp files directly, and the guard hook covers writes to the settings folder only (read: `SettingsGuard.cs:11`, `:36`). The new harm is OneNote carrying the bytes into a notebook that syncs, and doing so by accident.

### A forged path

- The journal is in `%LOCALAPPDATA%` and **the guard hook doesn't cover it** (read: the hook's folders are the settings file's folder and `%APPDATA%\OneNoteMcp`, `SettingsGuard.cs:135-148`). So a session's shell can rewrite an entry with no dialog. AD-6's Limits accept that for hostile processes; the question is what restore gives such an entry.
- Today: any `{GUID}.bin` in temp. With the cache folder: any file there with that name pattern, page data included, and the names can be counted through where GUIDs can't be guessed.
- Copy at save gives a new entry less than today. Old entries keep today's temp rule until they age out (30 days).

### What it changes

- **Sending cache paths** would break AD-8's "it only ever sends OneNote's own temp copies" (Q2, Phill, 2026-11-12).
- **Copy at save** replaces that sentence with "it sends only a copy of the bytes the entry holds". It adds to AD-8 (what an entry holds, `binaryComplete`, size caps), AD-10 (format) and AD-21 (protected copies).
- **README and guide** already mention the cache-folder form: that a copy there is left out (README.md:102, `page-writes.md:118`, guide `SKILL.md:284`). The ticket says they describe only temp; that is out of date. Neither has the DNT form, which needs adding whatever is decided. With copy at save they would say the journal keeps attachments, with its limits.

### The other unknowns

- **How long a copy lives:** Temp copies survived a soft delete, a restart and 32 min (step 3). A cache copy's life after its page is deleted wasn't measured: A's copies were all Temp. Neither has a promised life; Windows or a cleaner can remove old temp files (recalled). So today's rule also weakens over an entry's 30 days.
- **Whether OneNote accepts a cache path:** yes, once (2a). It doesn't change the recommendation.

## Copy at save, in more detail

Design notes from before the decisions; where they differ, Decisions rule. How the design settles is backlog 40's.

- **Source:** the paths in the piBinaryData read the snapshot already makes (`PageSnapshot.cs`), so OneNote named them in this call, not the disk. Still confined: canonical, local, not a link, a regular file, and one of three forms: `{GUID}.bin` directly in temp, the 8-character form directly in the default cache folder, or, for protected pages, `{GUID}.bin` in `OneNote\16.0\Exported\{GUID}\DNT` under temp. Confinement stays because 2a returned the path that was sent. It doesn't prove whose file it is: a writer who got a cache path past the path dialog would have it copied, as OneNote itself already does. Files in no known form are left out and counted.
- **How:** open once without write sharing, copy from that handle. A file that fails is left out and counted as `missingBinary` as now; it never fails the write (it would otherwise block edits to such pages).
- **Where:** a side file beside the entry, as `backups` does (AD-8), rather than base64 in the JSON, which would be held in memory and grows by a third. Pruned with its entry and counted in the 2 GB cap.
- **Restore:** write the bytes to a new server-made `{GUID}.bin` in temp, send that as `pathCache` alone, delete it afterwards. The folder and name stay what Q2 allows.
- **Size:** each edit of the page makes an entry, so a 20 MB attachment and 100 edits is 2 GB, the whole cap, and pushes other entries out early. Either a per-file and per-entry limit (the findings proposed 10 and 25 MB, untested; Phill chose 50 and 200), copying only for deletes and whole-page replacement, or one copy per content hash shared between entries. The last saves most and complicates pruning; not for protected entries.
- **Time:** copying happens under the machine-wide write lock (AD-18).
- **Privacy:** attachment and recording contents stay on disk 30 days, after the page is deleted. A protected section's copy must be DPAPI-encrypted, as its entry is (AD-8), which still doesn't stop a program running as the user. The images and ink of a protected page are kept so today.

**Hash at save:** SHA-256, length and element per file, inside `xml`'s protection for a protected entry (a plain hash reveals that a known file was there). Restore must hash from a handle, copy from the same handle to a server-made `{GUID}.bin`, and send the copy, else check-then-use stays open. It needs the same folder rule and OneNote behaviour, for less benefit. `JournalEntry` can gain a member without a schema bump (read: `JournalEntry.cs`, optional members).

## The strongest case against

**Against sending cache paths.** It trades a counted, visible gap (`binaryMissing`) for a possible wrong file that looks right: same name shown, another notebook's bytes, then synced. The folder is found by an unofficial guess and the name pattern from five names and one machine's folder.

**Against copy at save.** The gap was seen on throwaway pages; nobody has reported losing a file. Temp copies outlived a delete and a restart, so a fresh file is often restorable today. A soft-deleted page should still have its attachments in the recycle bin, and `restore_from_recycle_bin` brings the page back (inferred, not checked for attachments), so the journal matters for edits and permanent deletes. Against that, the server would keep many copies of possibly large and sensitive files, lengthen every write to such a page, and add a format to maintain. Doing nothing is honest and cheap.

**Against doing nothing.** The journal exists so a permanent delete can be undone, and on 2026-11-30 it would have lost all 3 files of a page, for a reason the user can neither see nor change.

## Live test plan (as run)

Throwaway pages in the test notebook; no real notes. No probe code: reads are `get_page_content`; writes are `update_page_content`, whose path dialog appears for a new path on a new element (read: `PageWriteScan.cs`, `NewFilePaths`). 2a ran after the restart, because no cache form existed before it. The main session looks at the cache folder read-only, records counts, sizes, hashes and name forms only, and opens no file except the ones its own reads named. Both the grant and path dialogs appear in the terminal, so Phill is warned first.

| Step | Settles | Phill | Main session | Visible in OneNote | Clean up |
|---|---|---|---|---|---|
| **1. Setup and forms** | Form per file; which folder; name pattern; what matches it | Makes page A in a new section, drops a small .txt and a .wav on it, and records 4 s of sound | Reads A three times, 10 s apart, and again 10 min later. Notes per file: form, length, hash against the source. Says yes or no: folder is the default one? Counts cache names matching and not matching the pattern | Page A | Step 5 |
| **2. Acceptance** | Does OneNote take a cache path? A server-made copy? Does a read echo a given path? | Accepts up to three path dialogs | On a new page B: (a) the .txt's cache path as `pathCache` alone; (b) a copy made as a new `{GUID}.bin` in temp, for the .txt; (c) the same for the .wav as a `one:MediaFile`. Re-reads B after each, deletes only its own temp copies, re-reads | Page B, with the files. Phill opens the .txt, plays the .wav | Own temp copies go at once |
| **3. Life of a copy** | Survives the page's delete? A restart? Is a name reused? | **Closes and reopens OneNote** | Hashes A's reported files; deletes A to the recycle bin; checks for them at 0, 1 and 10 min and after the restart. Adds a new attachment to B after the restart, and compares its name with the earlier ones. Checks B still holds step 2's files | A leaves its section; OneNote closes and reopens | Step 5 |
| **4. Protected section** | Is a plaintext copy in temp or cache, and does it outlive the lock? | Makes a throwaway protected section with one .txt, unlocks it, gives a once read grant, then locks it | Reads that page once, hashes the file named against the source, then checks whether it still exists at lock and 10 min later | A protected section, unlocked then locked | Phill deletes the section |
| **5. Clean up** | | Deletes the section and empties its recycle bin if wanted | Deletes only temp files it made; lists OneNote's own left behind (from our reads) for Phill to decide | Section gone | |

About 25 minutes with Phill at steps 1 to 4; waits are the main session's. If step 1 shows only temp copies, rerun after step 3's restart (the 2026-11-30 form followed one). If cache copies still don't appear, 2a, name reuse and the cache half of 3 and 4 stay open; 2b and 2c still run.

Limits: one machine, one OneNote build, small files. No shown reuse isn't proof of none. A moved cache folder, a cleared cache and a notebook on another account aren't tested; clearing the cache is never done, because it can lose unsynced changes (the second Q&A above).

## What stays open

- The rule that decides the form, and whether the DNT form is caused by protection.
- Whether 2a's read echoed the path or OneNote shares one cache copy.
- A cache copy's life after its page is deleted; reuse after a cache reset.
- A restore that sends a server-made copy; one into a protected section; a server-made copy made from the recording.
- Whether a protected section's attachments are plaintext in the cache folder; how long the DNT copy lives beyond 10 min after the lock.
- Other OneNote builds and machines, moved cache folders, cloud notebooks, large files.

## Recommendation (made before the decisions)

- **No** to sending a cache-folder path. 2a's acceptance doesn't change it, and doesn't weaken the case: a write that sent a cache path left a second page naming the same cache file (2a, one run; echo or shared copy unknown). Nor should restore send the DNT form.
- **Yes, as a story, to copy at save;** only its last step is shown (2b, 2c, one run each, small files). With size limits. It waits on Phill's decision on keeping the bytes; its sitting tries a real restore. Plain pages first; protected ones only if he wants them, DPAPI-encrypted, with the DNT form.
- **If Phill doesn't want the copies: keep today's rule,** and say plainly in the README that after a OneNote restart, attachments added before it may not come back (seen on two files). Not hash at save: it would need the same read and the same server-made copy, and a cache copy's life after a delete is unmeasured.
- **Either way:** add the DNT form, and its plaintext copy outliving the lock (one sample; watched 10 min), to the README and guide. The AD-21 text is only as decided here.
- The exact rule, if yes: *restore sends an attachment or media file only from bytes its entry holds, written to a new `{GUID}.bin` the server makes in the user's temp folder; an entry without them keeps the 2026-11-12 rule. No path in an entry leads to the cache folder being opened.*

## Questions put to Phill

1. May restore send a cache-folder path? **Answered: no.**
2. Should the journal keep attachment and recording contents at all, and protected sections' too? **Answered: yes, both.**
3. Which size limits, and every edit or only losses? **Answered: decisions 2 to 4.**
4. Is the guard hook's gap worth its own ticket? **Answered: yes.**
5. Does the plaintext copy that outlives a section's lock need its own ticket? **Answered: yes.**

## Decisions (Phill, Inbox, 2026-12-01)

None of these is built. Today's rule (2026-11-12) holds until then.

1. **Restore may not send a cache-folder path.** Not filed: Phill thought of a recovery exception that the user starts; it is kept here as a possible later ticket.
2. **The journal keeps a copy of attachments and recordings when it saves an entry, for deletes and whole-page replacement only,** so they can be restored. Plain pages and protected ones too; the copies of a protected page are DPAPI-encrypted, as its entry is. Backlog 40.
3. **Limits: 50 MB per file, 200 MB per entry.** He chose these over the recommended 10 and 25 MB. A file over the limit is left out and counted, and the write still goes through. Backlog 40.
4. **All copies together: at most 500 MB.** Over it, new files are left out and counted, and copies never push out other entries. He was worried about a runaway, since the journal is tidied only at startup and once a day (`JournalPruner`). **Open for backlog 40:** how the cap is enforced at save (a running total read under the write lock, a free-disk check).
5. **A ticket for the guard hook's journal gap.** Backlog 41.
6. **A ticket for a warning when a protected page with files is read:** its plaintext copy outlives the lock, and the server can't remove it. Backlog 42.

Phill also chose all seven fixes of the Fable review of this doc (applied).
