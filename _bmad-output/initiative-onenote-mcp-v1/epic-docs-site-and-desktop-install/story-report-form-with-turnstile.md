---
tracker_id: 242
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/242
tracker_status: backlog
id: 5
type: story
title: "Report form with Turnstile"
parent: epic-docs-site-and-desktop-install
covers: [D5]
after: [4]
hitl: true
risk: medium
---

# Report form with Turnstile

## Description

Fills the form page and adds POST /api/submit: Turnstile checked on the server, the GitHub App filing with from-site plus bug or request, @mentions neutralised, length caps, the duplicate rule, the off switch, a KV record per filed report in entry 4's format, pre-filled links after #, the submit rows of 'When things fail', and the privacy note. Phill creates the Turnstile widget.

## Acceptance Criteria

Verify: On the preview a report is dry-run filed with the right labels and its report page link; on production one real test report arrives labelled from-site; a pre-filled link opens filled and sends nothing by itself.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: Whether the free plan has the rate-limiting binding; without it, no per-address limit.
