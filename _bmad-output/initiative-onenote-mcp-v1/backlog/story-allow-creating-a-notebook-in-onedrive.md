---
id: 26
type: story
title: "Allow creating a notebook in OneDrive"
parent: none
covers: [R6]
after: [22]
assignee: ""
refined: false
hitl: true
risk: medium
estimate: ""
---

# Allow creating a notebook in OneDrive

## Description

`create_notebook` refuses a cloud (OneDrive) location: cloud notebook creation is switched off in code. The 2026-11-15 sitting's cloud probe passed (the read-back key matched the URL), but switching it on and how the OneDrive base URL is found were never decided. This story decides both with Phill, records them in the spine (AD-6 and AD-7 Create), switches the create on, and tests it. Phill's step: a sitting that creates a notebook in OneDrive and checks that it got no grant, and its read-back.

## Acceptance Criteria

Verify: with Phill present, create_notebook makes a notebook in OneDrive, it gets no automatic write grant (the usual permission dialog asks on the first write; Phill, 2026-12-01), and the read-back matches; unit tests cover the cloud path's refusals; the spine records the decision.

## Boundaries

- Must not change: local create rules (except refusing a folder inside OneDrive; Phill, 2026-12-01), the auto-grant rule for local creates (key match, not open before, empty notebook).

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/deferred-work-triage-2026-11-27.md` — the triage that filed this (items D128)
- `_bmad-output/initiative-onenote-mcp-v1/epic-hierarchy-writes-and-deletes/story-create-section-section-group-and-notebook-plan.md` — the 2026-11-15 cloud probe
- AD-6 and AD-7 Create in the spine

## Notes

- Filed 2026-11-27 from the triage of `deferred-work.md`; Phill chose it as a ticket (Inbox, 2026-11-27).
- Decided with Phill (Inbox, 2026-11-30 and 2026-12-01): the OneDrive folders come from the open notebooks of the signed-in personal account, and he picks one in the dialog; no automatic write grant in OneDrive; an existing notebook the check opens is left open. See the plan and the findings beside this file.
