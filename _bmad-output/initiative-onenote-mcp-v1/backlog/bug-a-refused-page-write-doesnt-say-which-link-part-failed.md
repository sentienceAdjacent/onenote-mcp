---
id: 71
type: bug
title: "A refused page write doesn't say which link part failed"
parent: none
covers: []
after: []
assignee: ""
refined: false
hitl: false
risk: low
estimate: ""
---

# A refused page write doesn't say which link part failed

## Description

When `update_page_content` refuses a line under the HTML stopgap, the error (`InvalidArgument`, built in `PageWrite.HtmlRefusal`, src/OneNoteMcp.Core/Writes/PageWrite.cs around 726-752, user action `RefusedHtmlUserAction` at :480) lists every kind of thing the stopgap refuses, but not which one this line hit.

Seen in story #255's live check (2026-12-06): Claude in the desktop app wrote a link whose visible text was the `file:///` URL. That is refused by design (backlog 47, spine AD-7: `file:` anywhere but a link's href; HtmlStopgap.cs:203). The message didn't say so, so Claude tried four variants and wrongly concluded that a full path as link text is refused (it isn't: a plain path passes).

Make the refusal name the cause it found and the fix, at least for:
- `file:` outside an href ("the link text contains file:; show the path or a name instead");
- a backslash in a `file:` href ("use / in a file: link");
- the other stopgap reasons, where the scan can tell which one hit.

Keep the security rule itself unchanged. Names and text from the page stay out of the message (no echo of the offending text).

## Acceptance Criteria

Verify: unit tests for each named cause assert the message names it and its fix; the existing PageWriteSecurityTests still pass unchanged in outcome.

## Notes

- GitHub: #265.
- Filed 2026-12-06 at Phill's say-so (Inbox).
