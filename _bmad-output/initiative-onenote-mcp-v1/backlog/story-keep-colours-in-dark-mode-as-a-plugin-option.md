---
id: 63
type: story
title: "keepColoursInDarkMode as a Claude Code plugin option"
parent: none
covers: [R4]
after: [59]
assignee: ""
refined: false
hitl: true
risk: low
estimate: ""
---

# keepColoursInDarkMode as a Claude Code plugin option

## Description

Ticket 59 adds the setting `keepColoursInDarkMode` to `settings.json` (spine AD-10), which the user edits by hand. Claude Code plugins can declare options of their own (`userConfig` in `.claude-plugin/plugin.json`): Claude Code asks for them when the plugin is enabled, `/plugin configure` changes them later, and an MCP server gets them through `${user_config.KEY}` in its `env` (official docs, read by a helper agent 2026-12-03; not yet tried here). Phill chose (Inbox, 2026-12-03): add it as a plugin option after 59; the server still reads `settings.json`, and the plugin passes the option in when it is set.

## Acceptance Criteria

Expected:

- The plugin declares a boolean option for it, with a plain-English title and description, default on.
- The plugin's MCP server entry passes it to the server as an environment variable; the server reads that variable into `SettingsSnapshot`.
- **Precedence, settled by the plan:** which wins when both `settings.json` and the option are set, and what an unset option passes (it must not override `settings.json`).
- Other clients (Claude Desktop) keep working from `settings.json` alone.
- README and the guide skill say where the option is changed.

Verify: unit tests on the environment-variable read (set, unset, invalid, and both sources set); `claude plugin validate --strict` on the packed plugin; live, with Phill: the option shows in `/plugin configure`, and turning it off stops the switch.

## Boundaries

- Only this one option. Other settings stay in `settings.json`.
- An open, unverified report says `${user_config.*}` in an MCP `env` block stopped the server starting on some Claude Code versions. The plan checks it on the current version first.

## References

- parent — none (standalone backlog leaf)
- Ticket 59; spine AD-10, AD-14, AD-15
- https://code.claude.com/docs/en/plugins/manifest-reference.md (User configuration)

## Notes

- Filed 2026-12-03 from spike 53's follow-up, at Phill's request.
