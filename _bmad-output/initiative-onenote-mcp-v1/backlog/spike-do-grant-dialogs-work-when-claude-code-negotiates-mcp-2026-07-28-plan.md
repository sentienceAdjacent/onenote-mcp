---
title: 'Do the grant dialogs work when Claude Code negotiates MCP 2026-07-28?'
type: 'chore'
ticket: '32'
created: '2026-11-28'
status: built
route: 'oneshot'
route_source: 'auto'
review: 'none'
review_source: 'task'
lenses_ran: []
review_loop_iteration: 0
baseline_revision: 'a7570c9155ca5df2e4c0c8656246b786c2875bba'
context: []
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Claude Code offers MCP 2026-07-28 to stdio servers, a revision that drops the server-to-client `elicitation/create` request. Backlog 32 asks whether our grant dialogs still appear and are honoured on it.

**Approach:** A findings doc beside the ticket from the 2026-11-28 sitting, status draft, with how to tell the revision, one row per dialog and revision, and the decision left to Phill. No code, spine, memlog or ticket edits.

</frozen-after-approval>

## Implementation Notes

- The deliverable is `spike-do-grant-dialogs-work-when-claude-code-negotiates-mcp-2026-07-28-findings.md`.
- Phill decided on 2026-11-28 that no product change is needed; the memlog lines and the Deferred row were applied after backlog 31 merged.
- Spine Deferred rows closed: none. Added: "Grant dialogs under MCP 2026-07-28 (AD-6, AD-21)", seen working, with decline, cancel and wrong text untried.
- Only accept was tried; the read dialog on 2026-07-28 was seen with the variable unset, not `auto`.

## Review Triage Log

The Fable review of the findings docs, run by the main session, raised five items over the two docs; Phill chose to fix all five (2026-11-28), and they are fixed.
