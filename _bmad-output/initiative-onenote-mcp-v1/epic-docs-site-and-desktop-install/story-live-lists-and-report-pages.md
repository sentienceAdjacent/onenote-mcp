---
tracker_id: 241
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/241
tracker_status: backlog
id: 4
type: story
title: "Live lists and report pages"
parent: epic-docs-site-and-desktop-install
covers: [D4]
after: [1]
hitl: false
risk: low
---

# Live lists and report pages

## Description

Completes the read side on entry 1's path: the Open bugs and Backlog pages, the Backlog rule, plain-word statuses, paging past 100, leaving out pull requests, about 5 minutes of caching with stale answers when GitHub is down, and the /report/<number> page with GET /api/report/<number>. It sets up the KV namespace and the format of the short record kept per filed report; entry 5 writes those records.

## Acceptance Criteria

Verify: On the preview, both lists match GitHub's filtered views and a label change shows within about 5 minutes; a throwaway issue labelled from-site shows on its report page with only Phill's and the bot's replies; the read rows of 'When things fail' behave as written.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: None known beyond entry 1's.
