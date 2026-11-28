---
title: 'Findings: do the grant dialogs work when Claude Code negotiates MCP 2026-07-28?'
type: 'spike-findings'
findings_for: '32'
status: 'draft'
created: '2026-11-28'
machine: 'Claude Code 2.1.332; server built from main a7570c9, version 0.11.0-rc.1'
evidence: 'One sitting on 2026-11-28 with Phill, on throwaway notebooks; times are UTC. A stdio logging wrapper recorded every message; its output is outside the repo.'
---

# Findings: do the grant dialogs work when Claude Code negotiates MCP 2026-07-28?

**Draft.** Phill's decision that no change is needed has not been made. The Fable final review hasn't run.

## Short answer

Yes, in every run where a dialog was raised. On 2026-07-28 the dialog comes back inside the tool result, the client shows it and calls the tool again with the answer; on the legacy handshake the write dialog was a server-to-client request. Both the write-grant and the read-grant dialog appeared and were honoured on each revision. Only accept was tried, and one run of each is a single sample.

## How to tell which revision a run used

A stdio logging wrapper between Claude Code and the server recorded every message. The first messages tell the revision:

| Revision | First messages |
|---|---|
| 2026-07-28 | The client sends `server/discover` with `_meta` protocolVersion `2026-07-28`; the server answers `supportedVersions ["2026-07-28"]`; there is no `initialize` |
| Legacy (2025-11-25) | The client sends `initialize` with protocolVersion `2025-11-25`; the server answers `2025-11-25` |

## Results, one row per dialog and revision

| Run | `MCP_PROTOCOL_NEGOTIATION` | Revision used | Dialog | Appeared | Honoured |
|---|---|---|---|---|---|
| First attempt | Unset | 2026-07-28 | Write grant | Not raised: `create_page` ran without one because the notebook still had its stored grant (not a defect) | Not applicable |
| First attempt | Unset | 2026-07-28 | Read grant | Yes, 21:00:12, in the tool result as `inputRequests` with method `elicitation/create` | Yes: the client called the tool again with `inputResponses` accept and `requestState` at 21:00:24, and the protected page was read |
| Second | `auto` | 2026-07-28 | Write grant | Yes, 21:05:18, the same way | Yes: accepted 21:05:27, the page was created |
| Third | `legacy` | 2025-11-25 | Write grant | Yes, 21:07:40, as a server-to-client `elicitation/create` request | Yes: accepted 21:08:01, the page was created |
| Third | `legacy` | 2025-11-25 | Read grant | Yes, 21:08:03 | Yes: accepted 21:08:12, the page was read |

Why the first attempt ran with the variable unset: the windows were Command Prompt, and the lines that set the variable and revoked the grant were PowerShell, so they failed. The connection used 2026-07-28 in both windows of that attempt.

## What was not covered

- The read dialog on 2026-07-28 was seen with the variable unset, not with `auto` set explicitly. Both connections used 2026-07-28.
- Only accept was tried. Decline, cancel and a wrong typed name were not, on either revision.
- Single samples: each dialog appeared once per run in the table.
- The sitting record says Phill removed the write grant with the grant CLI before each run; in the first attempt the revoke line failed, so that grant was still there (above).
- The sitting record doesn't say what the second window of the first attempt did, or which read-grant duration was chosen.

## What this answers from spike 30

Spike 30 left unverified whether our dialogs work when Claude Code negotiates 2026-07-28. They did here, through `inputRequests` in the tool result rather than a server-to-client `elicitation/create` request. Inferred, not checked: that the SDK turns our `ElicitAsync` call into this; the code path wasn't inspected.

## Decision for Phill

Is a product change needed? No failure was seen, so no fix option is recorded. **Waiting for Phill.** Recommended: none needed; leave the code and the SDK pin as they are.

## Proposed spine and memlog wording (not applied)

Nothing in the spine or the memlog has been edited. Everything in this section is a proposal.

**Deferred row (new):**

> | Grant dialogs under MCP 2026-07-28 (AD-6, AD-21) | Seen working (backlog 32 sitting, 2026-11-28, Claude Code 2.1.332, server 0.11.0-rc.1): on 2026-07-28 both the write-grant and the read-grant dialog appeared and were honoured, as `inputRequests` in the tool result, and on 2025-11-25 both worked too (the write dialog as a server-to-client `elicitation/create` request; the record doesn't say how the read dialog was sent). Accept only, one sample each; the read dialog on 2026-07-28 was with `MCP_PROTOCOL_NEGOTIATION` unset. Decline, cancel and a wrong typed name are untried there |

**AD-6 and AD-21:** no wording change proposed. AD-3 has nothing to add from this spike.

**Proposed memlog line:**

> - (proposed finding) 2026-11-28, backlog 32: the write-grant and read-grant dialogs appeared and were honoured on MCP 2026-07-28 and on 2025-11-25, Claude Code 2.1.332, server 0.11.0-rc.1 (accept only, single samples). Proposed by the build session; "no change needed" waits for Phill. Spine AD-6, AD-21, Deferred.
