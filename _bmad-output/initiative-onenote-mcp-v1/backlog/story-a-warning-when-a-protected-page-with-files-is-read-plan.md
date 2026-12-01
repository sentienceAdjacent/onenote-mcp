---
title: 'A warning when a protected page with files is read'
type: 'feature'
ticket: '42'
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

**Problem:** Reading a page in a protected section made OneNote name a plaintext copy of its attachment in the temp folder. It outlived the lock (one sample, watched 10 min), and nothing tells the user.

**Approach:** When `get_page_content` returns a page that holds a `one:InsertedFile` or `one:MediaFile`, read under a grant, add one warning, `fileCopyMayRemain`. The text says "may". Only `get_page_content` carries it (Phill, 2026-12-01).

## Boundaries & Constraints

**Always:**
- Where: `GetPageContentUseCase.ExecuteAsync` (`GetPageContentUseCase.cs:32-40`), after the read, when `granted.Grant` isn't null (a grant is set only when the section is protected: `AccessDecisions.cs:8-12`, `ReadAccess.cs:182-190`). No extra OneNote call.
- The check runs on the piBasic XML, which is always read first (`:44`), so it is the same with `includeBinary`. One new Xml function; `PageBasis.From` (`:45`) has already parsed that XML, so the check adds no new failure.
- Pages protected by path are included: AD-21 treats them "exactly as a marked one", and `exportNotEncrypted` does too (`PublishUseCase.cs:472-507`). The text says "protected section", so it holds for both.
- On every such read, not once per page: on a plain page each read named a new copy (findings, step 1; not repeated on a protected one).
- `read_result` adds nothing: it never calls COM (`ReadResultUseCase.cs:8-11`). A large result's first index keeps the original warnings (`ResultResponses.cs:207`); parts and later indexes carry none, as today.
- Message: "Page {id} is in a protected section and holds attached files or recordings. OneNote may have left an unencrypted copy of them on this PC. The copy may stay after the section is locked, and this server can't remove it."
- userAction: "Tell the user. Don't look for, open or delete the copies yourself. The user can delete OneNote's temporary copies; OneNoteMcp's README says where they were seen." (Phill, 2026-12-01: the user may delete them, never the model; the folder is named in the README only, which also says a wide clean-up can lose files `restore_from_journal` needs for plain pages.)
- Warning order: the grant's own warnings first, then this one, then `binaryUnavailable`.

**Never:** a path, file name, count or content in the warning; a blocked, delayed or retried read; a look at, or delete in, the temp folder; a warning from a write with no read grant, since it would show what is in the page (AD-21 Writes, spine 927-928); a contract version bump (codes and descriptions aren't in the snapshot: `ToolContractTests.cs:180`).

**Not covered:** `find_pages`, whose reads under a grant may leave copies too (inferred), and writes with a read grant (Phill, 2026-12-01). `get_binary_page_content` reads no page XML on its normal path (`GetBinaryPageContentUseCase.cs:52`), and checking would need an extra page read, which could make more copies. `publish` has `exportNotEncrypted`. A read that fails after OneNote answered has no warnings to carry. `one:XPSFile` and images: not in the ticket, not measured.

</intent-contract>

## Tests

Unit (FakeGateway): a protected page with an attachment, and with a recording, at page level and nested in an OE: one warning each, no path or `preferredName` in it; none for a protected page without files, or a plain page with one; by path; `once`, `hours` and `untilRevoked` grants; `includeBinary` both ways, beside `binaryUnavailable`; no grant, no warning and no read; a large result: on the first index, not on a part. `find_pages` and `get_binary_page_content`: none. Xml: the function.

## Live check (with Phill)

A throwaway protected section, unlocked: a page with a .txt warns, a page with a recording warns, one without files doesn't, a plain page with a .txt doesn't. Optional, read-only: count the files in the seen folder before opening the page, after opening it and after the read, to tell what makes the copy. Phill deletes the section.

**Live check result** (2026-12-01, about 22:35 UTC, with Phill; combined build of 37, 41 and 42; local throwaway notebook; one run). Protected section, unlocked, read grant (once) by dialog: a page holding both a .txt and a recording gave one `fileCopyMayRemain` and no other warning; a protected page without files, and one with only lines we had added, gave none; a plain page with a .txt gave none. Both files' `pathCache` was under `OneNote\16.0\Exported\{GUID}\DNT` in the temp folder (third form), in the same `{GUID}` folder as backlog 36's run; the recording's content wasn't hashed. Not checked: a page with only a recording or only a .txt; what makes the copy; its life past 10 min. An earlier read attempt, after 40 min and with the section locked, gave `ObjectNotFound` (`0x80042014`) for the page just after the hierarchy had listed the pages; not looked into.

## Spine

AD-9 Warnings (the code), AD-21 Files on a protected page (built, the tools, "may", by path; the recording limit), with the README Limits and the guide's warning table; all three name the third `pathCache` form. The README adds Microsoft's statement that recordings can't be password-protected (findings). Fable review before the text is final.
