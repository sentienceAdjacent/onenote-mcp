---
title: 'Guide, docs, permission-form wording and the 0.14 contract (#297)'
type: 'chore'
ticket: '6'
created: '2026-12-08'
status: 'built'
route: 'full'
route_source: 'auto'
baseline_revision: 'fabe1266557f1da8dc2b8e3a91804c3e84333caf'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/initiative-onenote-mcp-v1/change-efficient-page-edits/change-efficient-page-edits.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Epic "efficient page edits" shipped `update_page_elements`, `compact`, `format: "markdown"`/`includeHashes` and `dateMoved`, but the guide, README and site describe none of them beyond the minimal rows #295 added. The permission-form texts state the form "shows" in the chat as a fact, though some desktop chats never show it (#285). The desktop install docs send users to a marketplace **Check for updates** menu that doesn't exist, and say "1 plugin failed validation" where the app now says "1 skipped".

**Approach:** Text only (change §4.9, spine AD-14): write the guide's element-edit, compact and Markdown recipes; reword every named permission-form string to "should appear … if the user doesn't see it, the grant command"; correct the desktop install and update docs from Phill's 2026-12-08 measurements, leaving the guide's update step marked open (O4).

## Boundaries & Constraints

**Always:** name only shipped tools, arguments, warnings and meta fields (check each against the tool descriptions in `src/OneNoteMcp.Server/Tools`); edit `plugin/skills/guide` and regenerate `guide-plugin` with `pwsh -File scripts/pack-guide.ps1 -Plugin`; examples synthetic (notebook A, Trip plan); users' install path: Claude Code → the plugin, Claude desktop app → the `.mcpb` (plus the guide plugin for the guide); the desktop guide-update step says it isn't confirmed yet, never a guessed menu.

**Never:** no schema, argument or behaviour change (the contract snapshot may change only in `request_permission`'s description text); no `<Version>` bump (already 0.14.0-rc.1, contract 0.14); no change to the `WriteGrantDialog` "If no permission form appeared" fallback; no real notebook, user or account names; no live OneNote.

## Decisions (Phill, 2026-12-08, via the team lead)

- **Install:** Claude desktop app → install the `.mcpb`; Claude Code → install the plugin. "1 skipped" in the desktop app's marketplace is expected (the full plugin is a zip, which the desktop doesn't install).
- **Where it works (measured 2026-12-08):** a plugin with its server added in the desktop runs in Claude Code, desktop Code mode and chats inside a Project; not in plain desktop chat or Cowork (its skills load there, no server tools). The `.mcpb` alone works in desktop Code mode and plain chat, so desktop users need only the `.mcpb` for the tools.
- **Update step:** unknown (O4): leave it marked open.

</frozen-after-approval>

## Code Map

- `src/OneNoteMcp.Server/Tools/PermissionTools.cs:35` -- `request_permission` description ("Shows the user a permission form in the chat …").
- `src/OneNoteMcp.Core/Access/FormRouteWords.cs` -- the asker texts (l.20, 24, 33, 38, 47, 56, 60, 64, 67, 74): "shows the user a permission form in the chat", "answers in the permission form in the chat". `GrantCli.Run(args)` builds the command text. `WriteGrantDialog.cs:55` `FormUserActionWith` says the same ("it shows the user …"); its l.48 fallback stays.
- `tests/OneNoteMcp.Tests/FormKindsTests.cs:687` `EveryMappedUserAction_NamesTheGrantCommand_AndItsFormTextDoesnt` -- asserts the form text never names the command or "terminal"; §4.9 reverses that for the fallback clause.
- `tests/OneNoteMcp.Tests/Contract/tool-contract.json` -- descriptions are in the snapshot (paste the printed JSON if it fails).
- `plugin/skills/guide/SKILL.md` -- l.8 tool counts, l.25 "In short, for a page", l.34 form wording, Tool map l.51 (`get_page_content`) and l.71, warnings table (no `dateMoved` row), l.188 render recipe. `references/page-writes.md` -- The basis, Page XML, recipes 1-3.
- `README.md` -- l.15 `get_page_content` row, l.23 `request_permission` row, l.51 `update_page_elements` row, l.258-280 Claude desktop app, l.424 agents' desktop step.
- `site/src/content/docs/` -- `features-and-limits.md` (what it can do; the two-apps table, whose guide row wrongly says upload a zip), `for-agents.md` l.65, `permissions.mdx` l.21, `install/desktop-app.mdx` (step 5, Updating l.61), `troubleshooting.md` (already right; check only).
- `tests/OneNoteMcp.Tests` packaging tests (`PluginPackagingTests`, `GuidePluginTests`, `GuideZipTests`) gate the guide and README.

## Tasks & Acceptance

**Execution:**
- [x] `PermissionTools.cs`, `FormRouteWords.cs`, `WriteGrantDialog.cs:55` -- reword to "should show / should appear in the chat"; each FormRouteWords text adds the fallback "if no form appears, the user can run <GrantCli.Run(the matching args)> instead"; `request_permission` says to retry when the user sees no form, whose `userAction` then gives the command (revoke: the `grant --revoke` command) -- §4.9.
- [x] `FormKindsTests.cs` -- the form text still leads with `request_permission`; a command it names comes after it, in the no-form clause; contract snapshot refreshed -- Verify.
- [x] `plugin/skills/guide/SKILL.md`, `references/page-writes.md` -- the §4.9 guide bullets: prefer `update_page_elements` for a few lines or rows (new recipe with an example), `update_page_content` for a new Outline or a rewrite; read with `compact: true` when editing; the Markdown read to find lines and IDs, never to build a `replace`; send only targets' hashes, merge the result's hashes and apply `meta.replacedObjectIds`; minimal OEs; send text back as read; `dateMoved` row; layout (`isLocked`, row count); `get_hierarchy` dates aren't a basis; SKILL.md:34 form wording; then `pack-guide.ps1 -Plugin`.
- [x] `README.md` -- real rows for `get_page_content` and `update_page_elements`, `request_permission` wording, the desktop section and agents' step (install, "1 skipped", update step open, where-it-works table).
- [x] `site/…/features-and-limits.md`, `for-agents.md`, `permissions.mdx`, `install/desktop-app.mdx` -- same facts in plain words; fix the guide row.

**Acceptance Criteria:**
- Given the named strings, when read, then none states the form as shown, and each names what to do (the grant command) when the user doesn't see it.
- Given the guide, README and site, when grepped for tool, argument and warning names, then each is shipped; none says **Check for updates** for the guide plugin or "failed validation".
- Given the suite, then build `-warnaserror` is clean, every test passes, `claude plugin validate --strict dist/stage/onenote` passes and the site builds.

## Implementation Notes

- Built 2026-12-08 by an implementer subagent; the build session finished it after the subagent's script limit cut it off, and reviewed its diff.
- Decision (alone): each FormRouteWords text names the grant command itself in a closing "If they don't see the form, they can run … in a terminal instead" clause (built with `GrantCli.Run`), so the agent can give it straight away; `FormKindsTests`/`FormRouteTests` now assert the command comes after `request_permission`, in that clause, instead of never appearing (§4.9 reverses entry 13's "no terminal" rule for the fallback only).
- Decision (alone): `WriteGrantDialog.FormUserActionWith` (before 30 s) adds "If the user doesn't see the form, retry this same call anyway…", since the command arrives on the retry; its 30-second fallback text is unchanged.
- Decision (alone): `UpdateCheck`'s desktop `updateAvailable` userAction named the wrong **Check for updates** step; it now says the guide plugin's update step isn't confirmed (O4, still open).
- `request_permission`'s description: the contract snapshot holds no descriptions, so it didn't change.
- Where-it-works table added to README (Claude desktop app) and features-and-limits; the plugin column is marked as tried with a test plugin, since `onenote-com-mcp` itself is a zip the desktop skips.
- The stage folder is `dist/stage/onenote-com-mcp` (CLAUDE.md's `dist/stage/onenote` is stale; not edited here).
- Build `-warnaserror` 0/0; unit suite 6749 passed, 4 skipped (pre-existing), 0 failed; `pack-plugin.ps1` then `claude plugin validate --strict dist/stage/onenote-com-mcp` passed, `guide-plugin` passed too; site `npm run build` (16 pages) and `check:install` passed. 2026-12-08. No live OneNote.
- Open: the desktop guide-plugin update step (O4) stays marked open in README, site and the update notice.

## Plan Change Log

## Review Triage Log

Pass 1 (quick lens, 2026-12-08): high 0, medium 2, low 1, false 0, maybe-false 0; 1 rejected, 1 deferred. Patches applied by the build session; build -warnaserror clean, 6749 passed, 4 skipped, 0 failed; plugin validate, site build and check:install pass.
- medium / patch -- `request_permission`'s description and the site's "Claude gives you a command" promised the grant command after 30 s for every kind, but file-path and new-notebook requests give other advice (`FilePathDialog.cs:112`, `CreateHierarchyUseCase.cs:305`). Now "says what the user can do instead (for a write or read grant, the grant command)", in the description, README row, features-and-limits, desktop-app and permissions pages.
- medium / patch -- "retry this same call anyway" before 30 s gives the same text back, so an agent could loop retries. `WriteGrantDialog.FormUserActionWith`, the description and SKILL.md now say to wait about 30 seconds, then retry.
- low / patch -- `request_permission`'s revoke clause still said "the form asks the user" as a fact; now "the form, which should appear in the chat, asks the user".
- low / rejected and deferred -- the plan's AC and Verification name `dist/stage/onenote`; fixing them edits this plan (rejected). CLAUDE.md names the same stale path: an agent-context file, so deferred.

## Design Notes

Form-route golden (write): "… it fails with a permissionRequestId, and request_permission with it should show the user a permission form in the chat. Wait for their answer, then retry. If they don't see the form, they can run `OneNoteMcp grant --write "<notebook name>"` in a terminal instead, then retry. Never run the grant command yourself."

The guide-update step: "The app's way to update an added plugin isn't confirmed yet; until it is, …" — no menu named. Tracked as O4.

## Verification

**Commands:**
- `dotnet build OneNoteMcp.slnx -warnaserror` -- expected: 0 warnings, 0 errors
- `dotnet test tests/OneNoteMcp.Tests` -- expected: all pass
- `pwsh -File scripts/pack-plugin.ps1`, then `claude plugin validate --strict dist/stage/onenote` -- expected: passes
- `npm run build` and `npm run check:install` in `site/` -- expected: success
