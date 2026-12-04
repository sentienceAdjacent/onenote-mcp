# Integration tests: pre-run checklist

This is for a full run against a real OneNote:

```
ONENOTE_MCP_INTEGRATION=1 dotnet test tests/OneNoteMcp.Integration
```

Use only test notebooks. Never run this against your own notes. Each item names the test class it comes from.

## 1. The run is serial

`xunit.runner.json` turns off parallel test collections (backlog 57). All tests share one OneNote and one STA thread, so you need no extra arguments. Do not add parallel switches.

Tests marked "hitl" or "scenario" (everything in `WriteProbes/`, `BallastFixture`, `FixtureCapture`, `HtmlLocalRefProbe`, and the `Scenario_*` tests in `LifecycleScenarioTests`) also need `ONENOTE_MCP_SCENARIO=<name>`. A plain run skips them. This list does not cover them.

## 2. Notebooks that must be open

OneNote desktop must already be running. The suite never starts it.

| Notebook | Who makes it | Used by |
| --- | --- | --- |
| `MCP Test` | The suite creates it, with a `Seed` section and one page (`TestNotebook`). | Nearly every class |
| `MCP Test Cloud` | You. The suite only finds it. A OneDrive notebook. | `SoftDeleteIntegrationTests` (every test skips without it), `CreateHierarchyIntegrationTests`, `UpdateHierarchyIntegrationTests` (L7), `PermanentDeleteIntegrationTests` (every test skips without it) |
| `MCP Test Throwaway 1112-034716 a` | You. A local notebook (`Round2.LocalThrowawayName`). | `PublishIntegrationTests`, `OpenPackageIntegrationTests`, `MoveHierarchyObjectIntegrationTests`, `MergeSectionsIntegrationTests`, `RestoreFromRecycleBinIntegrationTests` |
| `MCP Test Throwaway 1112-034716 b` | You. A local notebook. | `OpenNotebookIntegrationTests`, `CloseNotebookIntegrationTests` |

A test that cannot find its notebook skips. It does not fail, so read the skip list at the end.

### What the suite makes by itself

Stamped sections, groups, pages and throwaway notebooks. It deletes them again. The `Seed` section and page in MCP Test are made on demand.

### What you make by hand

- `Ballast Vault`, a section in MCP Test that you password-protect (`BallastContent.VaultSectionName`). Story 17's Ballast scenario creates the section. The password is your step. Needed by `ProtectedSectionIntegrationTests`, `PublishIntegrationTests`, `SetPageLevelIntegrationTests`, `MoveHierarchyObjectIntegrationTests`, `MergeSectionsIntegrationTests`, `PermanentDeleteIntegrationTests` (P7).
- `Soft delete 5.5 Vault`: a password-protected section holding nothing real. Make one in MCP Test and one in MCP Test Cloud (`SoftDeleteIntegrationTests`, L4).
- `Soft delete 5.5 Locked group`: a section group in MCP Test with one password-protected section in it (`SoftDeleteIntegrationTests`, L7).
- `Soft delete 5.5 L3`: a page in MCP Test Cloud (`SoftDeleteIntegrationTests`, L3). Show it in OneNote and type one letter.
- `Restore 3.5 Vault group`: a section group in MCP Test, holding the protected section `Restore 3.5 Vault` (`RestoreFromRecycleBinIntegrationTests`, S1).
- `Probe 5.4 Protected` and `Probe 5.4 Locked`: two password-protected sections in MCP Test (`UpdateHierarchyIntegrationTests`, L5).

## 3. Protected sections: unlock or lock first

Unlock these before the run:

- `Ballast Vault`. `PublishIntegrationTests`, `SetPageLevelIntegrationTests`, `MoveHierarchyObjectIntegrationTests` and `PermanentDeleteIntegrationTests` skip if it is locked.
- `Soft delete 5.5 Vault`, in MCP Test and in MCP Test Cloud (L4).
- `Restore 3.5 Vault` (`RestoreFromRecycleBinIntegrationTests` skips if it is locked).
- `Probe 5.4 Protected` (`UpdateHierarchyIntegrationTests`, L5).

Lock these before the run:

- The section inside `Soft delete 5.5 Locked group` (L7).
- `Probe 5.4 Locked` (L5).

`ProtectedSectionIntegrationTests` passes with the Ballast Vault locked or unlocked.

## 4. The local throwaway must hold no password-protected section

`PublishIntegrationTests` (`TheThrowawayNotebook_ExportsAsAPackage_WithNoRefusal`) asserts that `MCP Test Throwaway 1112-034716 a` has no encrypted section (backlog 58). If it has one, the test fails, and it does not skip.

Before the run, open that notebook and delete:

- Any password-protected section left over from earlier runs.
- Any leftover probe sections.

## 5. Steps that need you during the run

**Pause file.** These tests wait for you: `PublishIntegrationTests`, `SetPageLevelIntegrationTests`, `MoveHierarchyObjectIntegrationTests` (two pauses), `MergeSectionsIntegrationTests`. Each writes its instruction to:

`%LOCALAPPDATA%\OneNoteMcp-Test\probes\pause.txt`

The console also prints a line that starts with `PAUSE`. Do what it says, then:

- Delete `pause.txt` to continue.
- Or overwrite it with the word `skip` to skip that step.

The wait ends after 1800 s. Set `ONENOTE_MCP_PROBE_PAUSE_SECONDS` to change that. After the limit, the test fails with a timeout.

**Vault-lock pauses.** The instruction says: in OneNote, press Ctrl+Alt+L to lock the password-protected sections. Then continue. Ctrl+Alt+L locks every protected section, so unlock the ones in section 3 again once that test has finished. Otherwise, later tests that need them unlocked skip.

**Modal-dialog tests.** Run these alone, never in the full run:

- `PermanentDeleteIntegrationTests.P5_BackupFailure_UnderAnOpenOptionsDialog`: open File > Options first, then use `--filter P5_`.
- `UpdateHierarchyIntegrationTests.L9`: open File > Options and set `ONENOTE_MCP_PROBE_MODAL=1`. Without that variable it skips.

**Quick filing.** `QuickFilingIntegrationTests` opens a section picker in OneNote. Stay at the screen. Leave the picker open for the short wait. After about 20 s, pick a section in that old picker. You have 3 minutes.

**Showing a page.** `OpenNotebookIntegrationTests` and `CloseNotebookIntegrationTests` skip if a throwaway b page is on screen. Show a page of MCP Test in OneNote first. For L3, show `Soft delete 5.5 L3` and type one letter.

## 6. OneNote and read grants

Turn on File > Options > Advanced > Passwords > "Enable add-in programs to access password protected sections when they are unlocked". With it off, OneNote keeps protected sections from every add-in, even unlocked ones (README, `ToolErrors`). The protected-section tests probably fail then. No test checks the option itself.

Read grants: you need none. Every class writes a temporary `settings.json` and adds the grants it needs there. It never uses your real settings.
