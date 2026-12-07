---
title: 'A local link that is really a link to a network share skips the link dialog'
type: 'bugfix'
ticket: '67'
created: '2026-12-06'
status: 'built'
route: 'full'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context: []
baseline_revision: '24380c2de5e90cc6e2be49cb6a18c1b6fba00f3a'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `LinkTargetGate` decides whether a new `onenote:` link to a local-looking path (`C:\…`) asks by the drive letter's type alone. A path through a symbolic link (or any reparse point) that leads to a network share or a mapped drive really reaches the network, but writes with no dialog. (`file:` links already always ask, `LinkTargetGate.cs:23`; for them only the dialog's "network" marker is missing.)

**Approach:** Before treating a local-drive link target as local, resolve it with `FilePathGate.Canonical` over the same link reader (one hop at a time, each hop classified before it is touched). Any refusal (network, device, too many links, invalid characters, not fully qualified) or a resolved drive not known to be local counts as not local: the link asks and the dialog line is marked.

## Boundaries & Constraints

**Always:** fail closed (anything unresolvable asks); keep the drive-type check on the written root; the dialog shows the target as written (what the page will hold), never the resolved path; nothing past a network or device hop is touched; targets never go into messages or logs; existing `LinkTargetGate` and `FilePathGate` tests keep passing.

**Never:** change `FilePathGate.Canonical`'s behaviour or its other callers; follow, open or stat a network target; change the `file:` "always asks" rule; edit the dialog's sign-in sentence (it moves to `PermissionWords.cs` in story #255, branch `story/255-form-remaining-kinds`, so editing it here would conflict).

**Decisions (Phill, Inbox, 2026-12-06):** Q1: a link that leads to the network is marked " (leads to a network location)" in the dialog. Q2: the ticket's premise is corrected: the behaviour change is for `onenote:` links; `file:` links already ask and only gain the marker; the live check uses an `onenote:` link.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected | Error Handling |
|---|---|---|---|
| Plain local | `onenote:` to `C:\n\S.one`, no links on the path | no dialog | none |
| Link to UNC | `C:\j` → `\\host\share` (also `\??\UNC\…`, `//host/…`) | asks; marked | none |
| Chain | `C:\a` → `C:\b` → `\\host\s` | asks; marked | none |
| Link to another local folder | `C:\a` → `C:\b` | no dialog | none |
| Link to a mapped / unknown drive | `C:\a` → `Z:\x`, Z not known local | asks; marked | none |
| Can't resolve | loop or >8 hops; device target (`\??\Volume{…}`); bad characters | asks; marked | fails closed |
| `file:` through a link to UNC | `file:///C:/j/a.docx` | asks (as today); now marked | none |

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Core/Writes/LinkTargetGate.cs` -- `NeedsConfirmation`, `Shown`, `IsNotLocalDrive`; the internal 2-arg seams (`Func<string,bool> isNotLocalDrive`) are used by `PageWriteSecurityTests.cs:693-724`.
- `src/OneNoteMcp.Core/Writes/FilePathGate.cs` -- `Canonical(path, ILinkReader, out refusal)` (:44) does the hop-by-hop walk; `ILinkReader` (:206) and the private `FileSystemLinks` (:215). Reuse as is; only expose the real reader internally.
- `src/OneNoteMcp.Core/Writes/PageWrite.cs` -- callers: `AuthorizeAsync` (:572, `hasLinks`) and `UnconfirmedLinks` (:771); no change needed (both go through the public gate). Story #255 edits other lines of this file only.
- `src/OneNoteMcp.Xml/PageWriteScan.cs` -- `LinkTarget` (:31): `Path` is decoded `X:\…` or `\\host\…`; `IsUnc`. No change.
- `tests/OneNoteMcp.Tests/PageWriteSecurityTests.cs` -- `FakeLinks` (:785) implements `ILinkReader`; real junction test pattern at :890.
- `_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md` :299 -- AD-7 says "Links are never followed or opened; only a drive letter's type is looked up"; no longer exact.

## Tasks & Acceptance

**Execution:**
- [x] `src/OneNoteMcp.Core/Writes/FilePathGate.cs` -- add `internal static ILinkReader FileSystem => FileSystemLinks.Instance;` -- the gate needs the real reader without duplicating it.
- [x] `src/OneNoteMcp.Core/Writes/LinkTargetGate.cs` -- one private helper classifying a non-UNC target as Local, NetworkDrive (written root not local: today's rule) or ThroughLink (`Canonical` returns null, or its result's root isn't known local). `NeedsConfirmation` = File, UNC or not Local. `Shown` marks NetworkDrive " (network drive)" (unchanged) and ThroughLink with the marker " (leads to a network location)" (Q1). Add internal 3-arg seams taking an `ILinkReader`; keep the 2-arg seams with a reader that reports no links. Update the class summary.
- [x] `tests/OneNoteMcp.Tests/PageWriteSecurityTests.cs` -- one test per matrix row through the 3-arg seams with `FakeLinks` (and an `IsNetworkDrive` override for the mapped-drive row); assert `Shown` text for the marked rows and that no path past the UNC hop is in `FakeLinks.Asked`; one real-junction test (local junction in temp, `mklink /J` as at :890) showing a local-to-local junction doesn't ask.
- [x] `architecture-onenote-mcp.md` :299 and its `.memlog.md` -- amend: a local-drive target is also resolved as file paths are (links' own targets read one hop at a time; a network or device hop is never touched), and one that leads off the local drives asks.

**Acceptance Criteria:**
- Given a new `onenote:` link whose local path passes through a link to a network share, when `update_page_content` writes it, then the file-path dialog names it with the marker, and declining writes nothing.
- Given a page whose existing links are unchanged, when it is written, then no dialog appears (only new targets ask, as today).

## Implementation Notes

- 2026-12-06: `FilePathGate.FileSystem` exposes the real link reader internally; `Canonical` itself is unchanged. `LinkTargetGate` gained a private `Reach` (Local / NetworkDrive / ThroughLink) and `ReachOf`: the written root's drive check first (unchanged " (network drive)" mark, never resolved), then `Canonical` over the reader; a refusal or a resolved root not known local is ThroughLink, marked " (leads to a network location)". `file:` links short-circuit in `NeedsConfirmation` (always ask, no resolving) but `Shown` resolves them for the mark; UNC targets are neither resolved nor marked (as before). New internal 3-arg seams take an `ILinkReader`; the 2-arg seams use a private `NoLinks` reader (no links, `IsNetworkDrive` false, the drive left to the seam).
- Tests: `FakeLinks` gained a `NetworkDrive` override (default: none, so the fake no longer consults this machine's drives; the existing `Canonical` tests only use C:). 12 new `LinkTargetGate_*` tests cover every matrix row (plain local; link to UNC in 3 spellings; chain; local-to-local; mapped drive both ways; cycle, device target, hop cap, bad characters; `file:` through a link), a network drive keeping its own mark without being resolved, and one real `mklink /J` local-to-local junction through the public gate.
- Spine AD-7 (link bullet) amended; memlog entry appended (decision by Phill, 2026-12-06).
- Verified: build `-warnaserror` 0 warnings / 0 errors; `dotnet test tests/OneNoteMcp.Tests` 5989 passed, 4 skipped, 0 failed. Live hitl check (symlink to `\\localhost\c$`) not run: needs Phill.

## Plan Change Log

## Review Triage Log

Pass 1 (quick, 2026-12-06): high 0, medium 0, low 3, false 2, maybe-false 0.

| Finding | Verdict | Route | Evidence / action |
|---|---|---|---|
| AC 1 not verified end to end (no PageWrite-level test; live check not run) | false | rejected | AC 1 is the hitl live check by design (Verification, Manual checks); `PageWrite` calls the public gate unchanged, and the gate's decision and line are unit-tested through the seams. |
| Intermediate hop's drive checked only by `IsNetworkDrive` (fails open): `C:\a`→`Z:\x`→`C:\y` with Z unknown type resolves Local and probes Z: | low | patch | Real: `FilePathGate.IsNetworkDrive` returns false for unknown types and on error; `ReachOf` checks only the written and final roots. Fix: wrap the reader so every hop's root uses `isNotLocalDrive`; test added. |
| Stale summaries: `LinkTargetGate` class summary "local drive never asks"; `PageWrite.UnconfirmedLinks` summary | low | patch | Both read as the old rule; reworded (the `PageWrite.cs` summary lines only, away from story #255's lines). |
| Plan task boxes unticked | false | rejected | Fix would edit this build's plan (rule: reject); boxes ticked at present step as housekeeping. |
| `NeedsConfirmation` and `Shown` resolve separately and could disagree if a link is swapped mid-call | low | rejected | Needs a link changed between two calls microseconds apart; the dialog still asks, only the marker could be missing; same time-of-check class AD-7 already records. Fix (resolve once and thread the result) adds surface. |

## Design Notes

Junctions can't target a remote share (mount points must be local volumes), so the real-world case is a directory symbolic link (`mklink /D`, needs Developer Mode or elevation) or a junction to a mapped drive letter. The time-of-check gap (link changed after the dialog) stays as AD-7 already records for file paths.

Cost: `hasLinks` runs the gate on every link target in the sent XML, so each local `onenote:` target now reads reparse data per path segment. Local and small; no cache.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass

**Manual checks (if no CLI):**
- Live (hitl, Phill): make `mklink /D <scratch>\to-share \\localhost\c$` (elevated or Developer Mode); in an MCP Test page, `update_page_content` adding `onenote:///<scratch>/to-share/x/S.one`: the dialog appears with the marker; decline → nothing written. Then a plain local `onenote:` link → no dialog. Remove the link folder afterwards.
