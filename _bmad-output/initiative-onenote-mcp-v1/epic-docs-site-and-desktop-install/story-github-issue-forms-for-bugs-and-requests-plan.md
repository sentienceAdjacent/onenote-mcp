---
title: 'GitHub issue forms for bugs and requests'
type: 'feature'
ticket: '6'
created: '2026-12-04'
status: 'built'
route: 'oneshot'
route_source: 'auto'
review: 'quick'
review_source: 'pinned'
lenses_ran: ['quick']
review_loop_iteration: 0
followup_review_recommended: false
context: []
warnings: []
deferred:
  - summary: >-
      Blank issues stay enabled, so someone on GitHub can skip both forms (and their public-content note and bug/request label), and such an issue would not show on the site's Bugs or Backlog lists.
    evidence: |-
      No .github/ISSUE_TEMPLATE/config.yml exists before or after this change; GitHub enables blank issues by default. Turning them off (blank_issues_enabled: false) changes how the repo accepts issues, which the story and design do not decide; owner call.
    location: >-
      .github/ISSUE_TEMPLATE/config.yml (absent)
    severity: medium
baseline_revision: '330a4c00d5a97cde2999883443fc6e93cdbc47ce'
---

<intent-contract>

## Intent

**Problem:** People and agents with GitHub access have no structured way to file a bug or a feature request; the docs site design (`docs/superpowers/specs/2026-12-04-docs-site-design.md`, "Also in scope", "The Worker" `POST /api/submit`) asks for GitHub issue forms that match the site form's fields.

**Approach:** Add two issue forms under `.github/ISSUE_TEMPLATE/`: `bug.yml` (label `bug`) and `request.yml` (label `request`). The issue title is the form's title field; the body asks for what happened or what you'd like, steps (bug only), version (optional) and a name or handle for credit (optional, public). Each opens with a plain-words note that the issue is public and must not contain note content. Verify: opening a new issue on GitHub offers both forms, and each files with its label.

</intent-contract>

## Implementation Notes

Oneshot: two small YAML files (about 70 lines), no code paths, no tests to wire.

- Files: .github/ISSUE_TEMPLATE/bug.yml, .github/ISSUE_TEMPLATE/request.yml.
- Kind is the choice of form; the issue's own title is the site form's title field, so it is not repeated in the body.
- Steps (bug only) is optional, like version and name; only "What happened?" / "What would you like?" is required. The design names no required set beyond the main text.
- Field ids steps, version and name match the site's pre-fill keys. The main text uses what-happened / what-you-would-like rather than body, to avoid any clash with GitHub's own body query parameter.
- No config.yml: turning blank issues off is not in the story (deferred, owner call).

## Plan Change Log

## Review Triage Log

### 2026-12-04 — Review pass
- verdicts: 5 findings — high 0, medium 1, low 3, false 1, maybe-false 0
  - `[low]` `[patch]` Version placeholder 0.10.0 is stale; Directory.Build.props line 4 is 0.12.0-rc.1 and pre-1.0 versions carry -rc.N — placeholder changed to "for example 0.12.0-rc.1" in both forms.
  - `[low]` `[patch]` Name field promised credit by GitHub name, which the design never decides — reworded to "Shown publicly with your report. Leave it blank if you don't want a name shown." in both forms.
  - `[low]` `[reject]` Main-text field ids differ from the site's `body` pre-fill key — the design asks for matching fields, not matching URL keys; agents with GitHub access file with gh (design, "How agents submit"), and an id of `body` risks clashing with GitHub's own body parameter, so the fix is not a direct correction.
  - `[false]` `[reject]` Plan's verification checks have no recorded outcome / python has no yaml — the check ran with `uv run --with pyyaml --with jsonschema python -I` (both VALID); outcomes are recorded under Auto Run Result. Its fix is also a plan edit.
  - `[medium]` `[defer]` No config.yml, so blank issues bypass the forms and labels — pre-existing GitHub default, not caused by this change; disabling it is an owner decision (see deferred).

## Verification

**Commands:**
- Validate both files against SchemaStore's `github-issue-forms.json` schema with a throwaway Python check in the scratchpad -- expected: both valid.
- `gh label list` -- expected: `bug` and `request` both exist, so the forms' labels apply.

**Manual checks (if no CLI):**
- After the branch is pushed (by the owner), github.com/sentienceAdjacent/onenote-mcp/issues/new/choose lists "Bug report" and "Feature request"; each files with its label.

## Auto Run Result

- **Summary:** Two GitHub issue forms, Bug report (label `bug`) and Feature request (label `request`), with the site form's fields: title (the issue title), what happened / what you'd like, steps (bug only), version (optional), name or handle (optional, public), and a note that the issue is public and must not hold note content.
- **Files:** `.github/ISSUE_TEMPLATE/bug.yml` — bug form; `.github/ISSUE_TEMPLATE/request.yml` — request form; this plan.
- **Review:** quick lens, 5 findings: 2 low patched, 1 low rejected, 1 false rejected, 1 medium deferred (pre-existing). Follow-up review recommended: false (no high, fewer than two medium patched).
- **Verification (2026-12-04):** SchemaStore `github-issue-forms.json` validated with `uv run --no-project --with pyyaml --with jsonschema python -I check.py`: both files VALID, before and after the patches; a deliberately broken form (type `textare`) was reported INVALID, so the check bites. `gh label list`: `bug` and `request` both exist. Name grep over the new files: no matches.
- **Residual risk:** the story's Verify (forms offered on GitHub, each files with its label) can only be seen after the branch is pushed; GitHub reads issue forms from the default branch, so it shows after merge. Changes are left uncommitted, per the dispatcher's rules.
