---
id: 42
type: story
title: "A warning when a protected page with files is read"
parent: none
covers: [R3, R4]
after: [36]
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
---

# A warning when a protected page with files is read

## Description

Reading a page in a password-protected section, under a read grant, made OneNote name a plaintext copy of the page's attachment in a subfolder of the temp folder. It was still there when the section was locked and 10 min later (backlog 36, step 4, 2026-12-01, one sample). The server can't remove it. Phill decided (Inbox, 2026-12-01) to file a ticket for a warning when a protected page with files is read.

Phill's step: be present for the live check on a throwaway protected page.

## Acceptance Criteria

- A read of a page in a protected section that holds an attachment or a recording carries a warning that OneNote may leave a plaintext copy of it on this PC, which outlives the lock and which the server can't remove.
- A read of a plain page, or of a protected page without files, carries none.

Verify: unit tests on the FakeGateway show it for a protected page with an attachment and with a recording, and not for one without files or a plain page; the live check shows it on a throwaway protected page; AD-9 and AD-21 in the spine, and the README and guide, say what was built, the third form of `pathCache` included.

## Boundaries

- The warning carries no path, file name or content.
- It never blocks the read, and the server deletes nothing in the temp folder.

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-may-restore-send-onenotes-own-cache-folder-copies-findings.md`: step 4, "Protected sections (AD-21)", and Phill's decision 6 (2026-12-01)
- AD-9 and AD-21 (Files on a protected page) in the spine

## Notes

- Filed 2026-12-01 from backlog 36.
- Answered (Phill, Inbox, 2026-12-01): the code is `fileCopyMayRemain`, and only `get_page_content` carries it. Writes also read such a page, under the write grant alone, and return less (AD-21).
- Answered (built 2026-12-01): it says "may": few samples. The live check (2026-12-01, one run) saw a recording's copy named in the same place; its content wasn't checked.
- Not checked: what makes the copy (the read, or opening the page in OneNote), and how long it lives past 10 min.
