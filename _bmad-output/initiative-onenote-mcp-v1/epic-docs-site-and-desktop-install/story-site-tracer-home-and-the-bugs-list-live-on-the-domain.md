---
tracker_id: 238
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/238
tracker_status: backlog
id: 1
type: story
title: "Site tracer: Home and the bugs list, live on the domain"
parent: epic-docs-site-and-desktop-install
covers: [D7, D4]
after: []
hitl: true
risk: medium
---

# Site tracer: Home and the bugs list, live on the domain

## Description

Builds the thinnest path end to end: a Starlight site with Home, the full sidebar, and a stub for every page in the design, plus a bare Open bugs list from a Worker reading GitHub as the GitHub App. The Action deploys it to onenote-com-mcp.sentienceadjacent.com; its path filters include README.md. It adds PR previews and a Node CI job. Phill does the one-time setup: the GitHub App, the Cloudflare token and the secrets. This entry owns the sidebar; later entries fill the stubs.

## Acceptance Criteria

Verify: The domain shows Home, the sidebar and a bugs list matching GitHub's open bug issues; a PR gets a preview; the Action's run is green.

## References

- parent — _bmad-output/initiative-onenote-mcp-v1/epic-docs-site-and-desktop-install/epic-docs-site-and-desktop-install.md

## Notes

- Unknown: Whether the free plan has Worker preview URLs (else a second Worker), and whether the App's key needs PKCS#8 conversion for WebCrypto.
