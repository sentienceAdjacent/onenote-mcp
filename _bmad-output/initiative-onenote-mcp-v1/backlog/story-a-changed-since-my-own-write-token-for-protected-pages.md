---
id: 39
type: story
title: "A 'changed since my own write?' token for protected pages"
parent: none
covers: [R4]
after: [38]
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# A 'changed since my own write?' token for protected pages

## Description

In a protected section without a read grant, a write can carry only a date, which is a weak check: on a page that wasn't displayed, the date didn't move in the 10 s watched after our own write, and the page's hash did (backlog 28, L4, one run). Phill decided (Inbox, 2026-12-01) to make a story of an opaque token: after the server's own write to such a page, the caller gets a token it can pass on its next write, and the server compares the page with its own record and refuses if it changed. The caller never sees a hash or a time.

Phill's step: be present for the live check on throwaway pages.

## Acceptance Criteria

- The server's own write to a protected page without a read grant can return a token that says nothing about the page's content or time.
- A later write passing it is refused as changed when the page changed since, and goes on when it didn't.

Verify: unit tests on the FakeGateway show both answers, and that the token, its errors and its warnings carry no hash, date or content; a live check on a throwaway protected page sees an edit caught on a page that isn't displayed; AD-17 and AD-21, the tool contract (AD-14) and the skill say what was built.

## Boundaries

- No hash, date or content of a protected page reaches the caller through the token or its errors.
- The rule that a basis hash needs the read grant stays (AD-17).

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-a-protected-page-s-date-without-a-read-grant-findings.md`: the findings, and Phill's decisions (2026-12-01): decision 5, "D, the opaque token, worked through", and L4
- AD-14, AD-17 and AD-21 in the spine

## Notes

- Filed 2026-12-01 from backlog 28. The findings recommended no token for now; Phill decided to file it.
- Design ideas from the findings, not decided: a random value kept in memory with the page's ID and hash; single use; never issued by a read; refusing a write with no content (an empty `one:Page` was accepted in L3); its lifetime, cap and the answer for an unknown token; which writes issue it.
- Open: whether OneNote changes a page after a write with nobody editing. L4 held still for 67 s on an empty new page and 10 s after our own Outline, and had one unexplained second hash change after typing (one sample). A false "changed" is the risk.
- Open: several sessions each run their own server, so a token from one is unknown to another.
- Backlog 38 makes a page permanent delete need the read grant, which removes the write that gained most from a token.
