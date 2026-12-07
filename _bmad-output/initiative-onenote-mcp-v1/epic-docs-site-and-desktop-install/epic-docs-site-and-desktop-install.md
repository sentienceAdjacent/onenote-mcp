---
tracker_id: 237
remote: https://github.com/sentienceAdjacent/onenote-mcp/issues/237
tracker_status: backlog
type: epic
title: "Docs site and one-click desktop install"
parent: initiative-onenote-mcp-v1
covers: [R7, R10]
after: []
assignee: ""
risk: medium
---

# Docs site and one-click desktop install

## Description

Version 1.0 has to be usable by people who aren't technical. This epic builds the plain-English docs site at onenote-com-mcp.sentienceadjacent.com, with live bug and backlog lists and a report form, and adds a one-click install for the Claude desktop app (a `.mcpb` on every release). The approved design is the source: `docs/superpowers/specs/2026-12-04-docs-site-design.md`.

## Outcome

A Claude desktop app or Claude Code user who isn't technical installs the tool from the site, learns what it can and can't do, and reports a problem without a GitHub account. The signal: Done when 2 and 4 pass for someone new to the tool.

## Requirements

- D1 (R10): Install pages for the Claude desktop app and Claude Code, equally easy, with the other routes in a "For developers" corner. (design, Goals 1; Pages)
- D2 (R10): Use it, Permissions, Undo and recovery, Features and limits, Troubleshooting, and Your notes and privacy pages, in simple English, with drawn pictures and made-up names. (design, Goals 2 and 3; Pages)
- D3 (R10): A For agents page written for the site, plus the README changes: the `.mcpb` route in "For agents installing this", the section made self-contained, "recommended" dropped. A CI check keeps the two in step. (design, Goal 4; Pages)
- D4 (R10): Live Open bugs and Backlog lists and `/report/<number>` pages, served by the Worker through the GitHub App, with plain-word status, paging, caching and the read rows of "When things fail". (design, Goal 5; The Worker)
- D5 (R10): The report form: Turnstile, `POST /api/submit` through the GitHub App, pre-filled links after `#`, the off switch, the submit rows of "When things fail", the privacy note, and GitHub issue forms. (design, Goal 6; The Worker; Also in scope)
- D6 (R7): A `.mcpb` on every release, holding the same exe bytes, named `onenote-com-mcp.mcpb` (first `onenote.mcpb`; renamed by #275, Phill, 2026-12-06), with its `.sha256` checked by the release workflow, after a live check in the desktop app. It includes desktop-app purge steps. (design, The `.mcpb` ticket)
- D7 (R10): Hosting: one Worker on the custom domain, the deploy and preview Action, the Node CI job, and Phill's one-time setup. (design, Deploy)

## Done when

1. onenote-com-mcp.sentienceadjacent.com serves the site built from main, and a PR gets a preview that files no real issues.
2. Someone new to the tool follows each install path from Home and reaches a working `get_hierarchy`: the desktop app through `onenote-com-mcp.mcpb`, and Claude Code through the plugin.
3. The Open bugs and Backlog lists match GitHub's own filtered views, and a label change shows within about 5 minutes.
4. A report sent from the live form arrives on GitHub labelled `from-site` and shows on its report page. A pre-filled link from an agent opens the form filled in, and sends nothing by itself.
5. A release run attaches `onenote-com-mcp.mcpb` and its `.sha256`, and both of the workflow's verify steps check them.
6. Every limit in the README's "Safety model" section has a plain-words line on Features and limits.

## Boundaries

This epic covers the site, the Worker, the release workflow's `.mcpb` step, and the README's install and agent sections. It does not change the server's behaviour, and it adds no email, accounts or comments (see the design's non-goals). Syncing ticket files with GitHub stays by hand.

## References

- spec — docs/superpowers/specs/2026-12-04-docs-site-design.md
- parent — _bmad-output/initiative-onenote-mcp-v1/initiative-onenote-mcp-v1.md, Requirements R7 and R10
- constraint — README.md, sections Install, Safety model, Uninstall, For agents installing this
- constraint — .github/workflows/release.yml, the asset and verify steps

## Notes

- Decision: the design was approved by Phill in the Inbox on 2026-12-04, with all 18 final-review findings fixed.
- Decision: GitHub labels `from-site` and `request` were created on 2026-12-04, with Phill's yes.
- Decision: R10 (documentation and feedback) was added to the initiative for this epic (2026-12-04).
- Decision: tracer bullet is entry 1, which serves Home and the bugs list through the Worker and the GitHub App on the real domain, and owns the sidebar with a stub for every page. The live check (entry 2) runs beside it, in its own lane, and comes before any `.mcpb` work or desktop-app wording (entries 3, 8, 9). The Worker's read side (entry 4) comes before its submit side (entry 5) (2026-12-04).
- Assumption: free-tier facts are unconfirmed until the first deploy: Worker preview URLs, the rate-limiting binding, and Turnstile's limits (design, Open).
- Unknown: whether the GitHub App key needs PKCS#8 conversion for WebCrypto; entry 1 waits on it.
- Unknown: whether the desktop app's MSIX install breaks a bundled exe, and whether its dialogs appear; entries 3, 8 and 9 wait on entry 2.
- Decision: a release candidate (0.13.0-rc.1) is cut as soon as entry 3 lands, so entry 9's install walk-through runs on it before 1.0 (Phill, 2026-12-05).
