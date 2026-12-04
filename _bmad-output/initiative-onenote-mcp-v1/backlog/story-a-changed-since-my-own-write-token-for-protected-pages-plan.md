---
title: "A 'changed since my own write?' token for protected pages"
type: 'chore'
ticket: '39'
created: '2026-12-03'
status: dropped
route: 'oneshot'
route_source: 'pinned'
review: ''
review_source: ''
lenses_ran: []
review_loop_iteration: 0
context: ['{project-root}/_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md', '{project-root}/_bmad-output/initiative-onenote-mcp-v1/backlog/spike-a-protected-page-s-date-without-a-read-grant-findings.md']
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** In a protected section without a read grant, a page write can carry only a date as its basis, and the date is weak: on a page that wasn't displayed it didn't move in the 10 s watched after our own write, while the `pageHash` did (backlog 28, L4, one run). So such a caller has no real way to ask "has this page changed since I last wrote it?".

**Approach:** Per Phill's decision (Inbox, 2026-12-01, backlog 28 decision 5, findings option D): after the server's own write to a protected page without a read grant, the result can carry an opaque token. Passed on a later write, the server compares the page under the lock with its own record of the page after that write, and refuses the write as changed when it differs. The caller never sees a hash or a time.

## Boundaries & Constraints

**Always:** the token is random and means nothing outside the server process (never derived from the hash or the date: equal content must not give an equal token); the comparison is inside the server, under the write lock, against step 3's piBasic read; "changed" is `StaleWrite` with no detail; the token, its errors and its warnings carry no hash, date, count of changes or content (AD-9, AD-21); a token is never issued by a read tool; step 3's date still goes to COM as today (AD-17); the rule that a basis hash needs the read grant stays (AD-17), and so does the hash-oracle closure of story 2.9; unit tests on the FakeGateway.

**Never:** a token from a read; a token or its record written to disk or logs; a caller-chosen value compared against the page (the caller only hands back what the server issued); auto-retrying a write; changing what `delete_page_content`, page reorder, `set_page_level`, a move's `position` or a page permanent delete need (all still need the read grant); changing `list_protected_pages`.

## I/O & Edge-Case Matrix

| Scenario | State | Expected |
|---|---|---|
| Issue | A write chosen in Q1 succeeds on a protected page, no read grant at the call's start | Result carries a token (shape per Q3); no `meta.basis` hash or date |
| Same page, unchanged | Later write passes the token; page as the server left it | Write goes on; per Q4, the token is used up and a new one issued |
| Same page, changed | Page edited in OneNote (displayed or not) since the token's write | `StaleWrite`, nothing written, no detail beyond "changed since your last write" |
| Unknown token | Expired, used, from another server process, wrong page, or after a restart | Per Q4 and Q6: an explicit "token unknown" answer, never `StaleWrite` |
| Empty write with a token | XML adds nothing | Per Q5 |
| Token and other basis fields together | `lastModifiedTime` or a hash beside the token | Per Q3 |
| Read grant held | Section readable at the call's start | No token issued (`meta.basis` as today); a token passed is handled per Q7 |
| Section no longer protected, or page ID changed | Protection removed, or notebook closed and reopened | Token unknown (its page or section key no longer matches) |
| Messages | Every error and warning above | Section or page ID only; no hash, date or content |

</frozen-after-approval>

**Scope changed per Q0 B (Phill, Inbox, 2026-12-03):** no token is built; the work is the doc text below. The Approach, Boundaries and Matrix above record what was weighed, not what is built.

## Decisions

**Decided: Q0 = B, park the token** (Phill, Inbox, 2026-12-03). No code. Q1 to Q8 are not needed; they stay below only as the record of what was weighed. Evidence is labelled read (code or doc this session), measured (spike live results) or inferred.

**Q0. Build it at all, now that backlogs 37 and 38 are built?**
- A. Build it as filed.
- B. Park it: close the story as "decided not to build", AD-17 and AD-21 say why, and recipe 5 of the skill says a protected-page write without a grant has only a date.
- C. Build the smallest form only: `update_page_content` issues and accepts it, nothing else (Q1 a, Q2 a).
- Evidence: the only write a write-grant-only caller can still make to an existing protected page is `update_page_content` adding new content (read: `src/OneNoteMcp.Core/Writes/PageWrite.cs` :682-692 refuses objectIDs, hashes, `removeObjectIds` and page-level items; `delete_page_content` :1126 needs the read grant; `src/OneNoteMcp.Core/UseCases/PermanentDeleteUseCase.cs` :671-680 now needs it whatever the basis; soft delete and move out are `NotSupported`). Adding replaces nothing, so a concurrent edit isn't overwritten; the findings rated that write's gain "Low" and the permanent delete as the real case, which 38 removed (findings, "What it would buy"; ticket Notes).
- Recommendation: **B**, with C as the fallback if you still want a check for add-only writes (it stops content being added to a page that someone changed since, which matters for an agent appending to a log page). Pushing back here because the case that justified the token is gone.

**Q1. Which writes issue a token?**
- a. `update_page_content` only.
- b. a + `create_page` (needs one extra piBasic read of the new page under the lock, after `CreateNewPage`; today create reads nothing back, `src/OneNoteMcp.Core/UseCases/CreatePageUseCase.cs` :189-196).
- c. b + `restore_from_journal` into its protected section (it already re-reads the new page, `src/OneNoteMcp.Core/UseCases/RestoreFromJournalUseCase.cs` :422-450).
- d. c + moves and merges into a protected section (many pages, new IDs; one token each).
- Evidence: L4 measured an empty new page's hash still for 67 s and after our own Outline for 10 s (one sample each). A created page is the most common way such a caller holds a page ID it made (inferred).
- Recommendation: **b**. Restore and merges are rare and a fresh `list_protected_pages` covers finding the page.

**Q2. Which writes accept a token?**
- a. `update_page_content` only.
- b. Also `delete_page_content` and the page permanent delete.
- Evidence: both in b need the read grant held at the call's start (read: `src/OneNoteMcp.Core/Writes/PageWrite.cs` :1126; `src/OneNoteMcp.Core/UseCases/PermanentDeleteUseCase.cs` :248, :322), and with it the caller has `meta.basis` from `get_page_content`.
- Recommendation: **a**; b would accept a token only where a full basis is already available.

**Q3. What shape on the wire (AD-14)?**
- a. A new optional `basis.token` on the page basis argument (`src/OneNoteMcp.Server/Tools/PageBasisArgument.cs`), returned as `meta.basis: {token}` in the result. The caller keeps the habit "pass meta.basis back unchanged" (AD-17, skill recipe 1). A token with `lastModifiedTime`, `pageHash` or `elementHashes` beside it is `InvalidArgument` in step 1.
- b. A separate top-level argument `writeToken` and `meta.writeToken`, leaving `basis` as it is.
- c. As a, but the token may travel with a `lastModifiedTime` (both compared).
- Evidence: `meta.basis` is left out in a protected section without a grant today (AD-17; `src/OneNoteMcp.Core/Writes/PageWrite.cs` :824-830), so filling it with a token only is a visible change; the contract snapshot (`tests/OneNoteMcp.Tests/Contract/tool-contract.json`) changes either way. `Directory.Build.props` is 0.12.0-rc.1 and the newest tag is v0.11.0-rc.1 (read: `git tag`), so the addition rides 0.12.0-rc.1 with no new bump (AD-14). The date adds nothing the token's hash doesn't cover except the guess test of L3 (c).
- Recommendation: **a**.

**Q4. The token's life: use, expiry, cap.**
- a. Single use on either answer (ok or `StaleWrite`), a new one issued by each successful write; kept in memory only, 24 h expiry, at most 4096 held, oldest dropped first (as `src/OneNoteMcp.Core/Writes/IssuedPathCaches.cs` :14-15); one live token per page (a new write's token replaces the old).
- b. As a, but reusable until the next write to the page (cheaper for callers, but each extra try is a free "did the user edit?" poll).
- c. An encrypted token with no server memory (survives a restart; needs a key; can't be single use).
- Evidence: findings D: "make it single-use on either answer, and refuse a write with no content, so that each answer costs a write visible in OneNote... Unlimited retries would make it a free edit poll"; c rejected there.
- Recommendation: **a**. Expiry length is a guess; 24 h covers a working day's session.

**Q5. A write with a token that adds nothing.**
- a. Refuse it, `InvalidArgument`, before the token is looked at, when the XML has no new Outline or page-level object (an empty `one:Page`, or definitions only). Without a token, unchanged from today.
- b. Refuse such an empty write in a protected section without a grant whether or not a token is passed (also closes L3's free date guess; changes today's behaviour).
- c. Don't refuse.
- Evidence: L3 measured an empty `one:Page` accepted, saving a journal entry and moving the section's date. Decision 2 (2026-12-01) keeps the date-only basis accepted, which b would partly undo.
- Recommendation: **a**.

**Q6. The answer for an unknown token.**
- a. `InvalidArgument`, not retryable, message "token unknown (used, expired, from another server session, or the page or its section changed identity)", `userAction`: write without a basis (`noBasis`), or get the read grant and use `meta.basis`.
- b. A new error code `TokenUnknown` (an AD-9 error-set change).
- c. Treat it as no basis: the write goes on with `noBasis` and a warning.
- Evidence: findings D: "the answer must then be an explicit 'token unknown', not `StaleWrite`". Each Claude session runs its own server process, so a token from one is unknown to another (ticket Notes; spike "one shared server" recommends not building a shared one).
- Recommendation: **a**. c silently drops the check the caller asked for.

**Q7. A token passed while a read grant is held.**
- a. Accept it and compare as normal (harmless: the caller could read the hash anyway).
- b. `InvalidArgument`: use `meta.basis` from `get_page_content`.
- Recommendation: **a**; a grant given after the token was issued shouldn't break the caller's next write.

**Q8. A false "changed" from OneNote settling the page after our own write.**
- a. Record the hash from the write's own read-back under the lock (`src/OneNoteMcp.Core/Writes/PageWrite.cs` :822), accept the risk, and measure it in the live check (watch at least 60 s after our Outline, displayed and not).
- b. Re-read after a short settle (about 2 s) under the lock before recording; costs every such write the wait and holds the machine-wide lock (AD-18).
- Evidence: L4 had one unexplained second hash change after the user typed (one sample); none after our own Outline in 10 s; `pageHash` already leaves out dates, `isCurrentlyViewed`, `selected` and `pathCache` (AD-17 "The hash"). A recording's Outline hash moving on every read was fixed by backlog 34 (built).
- Recommendation: **a**, with the live check as the gate; b only if the live check sees a settle.

## Code Map

Doc text only (Q0 B); nothing under `src/` or `tests/` changes.

- Spine `_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md` -- AD-17 "In a protected section without a read grant" (the token bullet becomes the parked decision), AD-21 Writes (the without-a-read-grant bullet), Deferred row "A page's date without a read grant".
- `.memlog.md` beside the spine -- a dated decision entry.
- `plugin/skills/guide/references/page-writes.md` recipe 5, `plugin/skills/guide/SKILL.md` Password-protected sections, `README.md` Write grants -- say the date check is weak there and that only new content can be added, where missing.

## Tasks & Acceptance

**Execution:**
- [x] Spine AD-17, AD-21 and the Deferred row: the token is parked (backlog 39, Phill 2026-12-03) because backlog 38 removed the case that needed it; such a write has only the date-only check, weak on an undisplayed page (backlog 28, L4), and can only add (backlogs 37, 38).
- [x] `.memlog.md`: the decision and why.
- [x] Skill recipe 5, SKILL.md and README: the weak date check and add-only, only where inaccurate or missing.
- [x] Fable final review of the spine text; its 7 findings approved by Phill (Inbox, 2026-12-03) and applied.
- [x] Phill's approval of the final text; close the story as "decided not to build".

**Acceptance Criteria:**
- Given the spine, skill and README, when read, then each says a protected-page write without a read grant has only a weak date check and can only add, and the spine says the token was parked and why.

## Verification

**Commands:**
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass (`PluginPackagingTests` reads SKILL.md, its references and the README).

**Manual checks:**
- None: no behaviour changes.
