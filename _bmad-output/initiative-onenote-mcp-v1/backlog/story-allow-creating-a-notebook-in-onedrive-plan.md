---
title: 'Allow creating a notebook in OneDrive'
type: 'feature'
ticket: '26'
created: '2026-12-01'
status: built
baseline_revision: 'bf9d2d9fddc2bf01616327e4843b4dc602352d1a'
route: 'full'
route_source: 'auto'
context: ['{project-root}/CLAUDE.md']
deferred: []
---

<intent-contract>

## Intent

**Problem:** `create_notebook` refuses OneDrive. The live test shows OneNote can create there, but nothing proves a notebook is new: `cftNotebook` opens what already exists, a reopened notebook looks empty at first, and offline `cftNone` says "doesn't exist" for one that does (findings beside this file).

**Approach:** Offer the user's personal OneDrive folders in the location dialog, check first with `cftNone`, create with `cftNotebook`, and never give write access automatically in OneDrive (Phill, Inbox, 2026-12-01).

## Boundaries & Constraints

**Always:**
- Offered folders: the parents of open notebooks whose path is `https://d.docs.live.net/<cid>/…`, where `<cid>` equals the Personal OneDrive account's `cid` in the registry (ignoring case). Distinct, one choice each in the dialog's location list, labelled by the path after the account ID ("OneDrive > Documents"). No such folder: the dialog offers only a folder on this PC, as today. The choice's value is an index into the list the server made for that dialog; anything else is refused.
- The URL sent is always base + name + "/", built by the server. A URL in `folder` stays `NotSupported`.
- In OneDrive, a name containing `#` or `%` is `InvalidArgument`; a base containing either isn't offered. Other name rules are unchanged.
- Under the lock: an open notebook with the target's key is `FileExists`; a target inside or around one is `InvalidArgument`; both before COM. So is a target whose key holds a stored write grant (`InvalidArgument`, saying how the user removes it; Phill, Inbox, 2026-12-01). Then `cftNone`: `0x80042006` goes on; success is `FileExists`, the opened notebook is left open, and the message and userAction say so and that a plain folder may have become a notebook (Phill, Inbox, 2026-12-01); any other error ends the call with nothing created, and an ambiguous one is `outcomeUnknown`, since the check may have opened something.
- `cftNotebook` is sent once and never retried; a timeout is `outcomeUnknown`.
- After it: hold the lock 10 s, re-read the notebook's children, then always warn `createdNotGranted`. When the path key differs, the ID was open before, or it holds anything, or it couldn't be re-read, the warning says it may be an existing notebook.
- The dialog says OneDrive notebooks get no automatic write access.

**Never:** an automatic grant for a URL; the registry's account ID or a URL in a message or log (`meta.path` carries the read-back path, as for local); a business or SharePoint account; a change to the local create or its grant, except that a local folder inside a OneDrive-synced folder is refused and not suggested (`InvalidArgument`, pointing to the OneDrive choices; Phill, Inbox, 2026-12-01, after the first live try).

</intent-contract>

## Tests

Unit: discovery (no account, other account, business, root, duplicate, `%`), index answers, both checks' outcomes, no `cftNotebook` after any check result but `0x80042006`, no grant written in any OneDrive path, a stored grant at the target refused, the four "may be existing" cases, deadline and cancel during the 10 s, local create unchanged, except that a folder inside a OneDrive-synced folder is refused (proposed, chosen, and again under the lock) and the default folder isn't prefilled when it is inside OneDrive.

## Live check (with Phill)

Create in OneDrive; refused for the same name open, and closed; refused at a place with a saved write grant; the first write raises the permission dialog; the read-back matches; sync "Up to date".

## Spine

AD-6 (no automatic grant in OneDrive), AD-7 Create (the rules above and why), AD-3 and AD-9 where they name the cloud create. Fable review before the text is final.
