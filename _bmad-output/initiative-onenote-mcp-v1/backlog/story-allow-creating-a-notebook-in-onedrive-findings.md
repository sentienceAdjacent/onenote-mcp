---
title: 'Findings: creating a notebook in OneDrive'
type: 'probe-findings'
findings_for: '26'
status: 'draft'
created: '2026-11-30'
machine: 'One PC, one personal OneDrive account, OneNote desktop. The OneNote build was not recorded. Probe: tests/OneNoteMcp.Integration/WriteProbes/CloudNotebookCreateProbes.cs'
evidence: 'Live sessions on 2026-11-30 and 2026-12-01 with Phill, on throwaway notebooks; times are UTC. The probe records stay outside the repo.'
---

# Findings: creating a notebook in OneDrive

**Draft.** Labels: **measured** is from a probe record; **seen** is what Phill saw or sent in a screenshot; **inferred** is reasoned from those. Each row is one run. Calls are `OpenHierarchy(url, "", type)`, with URLs in the form `https://d.docs.live.net/<account>/Documents/<name>/`. Account IDs are left out.

## Short answer

1. **Creating works** (measured): at an address that held nothing, `cftNotebook` made the notebook and the read-back path equalled the URL.
2. **`cftNotebook` never refused an existing folder** (measured): an open notebook, a closed notebook with content, and a plain folder all returned success.
3. **Today's three grant checks don't protect a closed notebook** (measured): reopened, it gets a new ID, its path matches, and it lists no children for at least 2 seconds; its section was listed by the 5-second read. A create that trusted them would grant write to an existing notebook.
4. **`cftNone` told the two apart online, and only online** (measured): `0x80042006` (hrFileDoesNotExist) at addresses holding nothing, success at everything that existed, spelling variants included. The check opens what it finds, and turned a plain folder into a notebook.
5. **Offline, `cftNone` answered `0x80042006` for a closed notebook that exists** (measured, one run), the same as for an address never used. So `0x80042006` is not evidence that nothing is there.

## What was measured

| Step | Call and target | Result |
|---|---|---|
| A | `cftNone`, nothing there | `0x80042006` in 339 ms; nothing in OneNote or OneDrive (seen) |
| A | `cftNotebook`, same URL | ok, 5.9 s; path exactly the URL; no children at any read, 0 to 10 s; in OneNote and OneDrive, both "Up to date", no dialog (seen). The foreground window changed during the call; what took it is not known |
| B | `cftNotebook`, the notebook open | ok, 475 ms; same ID, no copy |
| B | `cftNone`, the notebook open | ok, 219 ms; same ID |
| C | `cftNotebook`, closed notebook with a section and a page | ok, 2.6 s; **new ID**, same path, **0 children through 2 s**, section by 5 s, page by 10 s |
| C | `cftNone`, same state | ok, 3.0 s; 0 children through 2 s, section and page by 5 s |
| D | `cftNotebook`, a plain folder with one text file | ok, 2.4 s; no children; the text file unchanged and `Open Notebook.onetoc2` added (seen); sync not checked |
| E | `cftNone`, a plain folder with one text file | ok, 3.3 s; the same as D; "Up to date" (seen) |
| F | `cftNone`, closed notebook, no final slash | found; read back with the slash |
| F | `cftNone`, closed notebook, upper case | found; read back in capitals, and OneNote shows the name in capitals (seen); one folder in OneDrive (seen) |
| H | `cftNone`, closed notebook, online | ok, 2.7 s; new ID; 0 children through 2 s, section and page by 5 s |
| H | `cftNone`, an address never used, online | `0x80042006` in 236 ms |
| H | `cftNone`, closed notebook, **network off** (2026-12-01) | **`0x80042006` in 29 ms** |
| H | `cftNone`, an address never used, network off (2026-12-01) | `0x80042006` in 10 ms |
| H | both again, back online (2026-12-01) | the closed notebook found in 3.8 s with a new ID, 0 children through 2 s, section and page by 5 s; the other `0x80042006` in 228 ms |

On 2026-12-01 no interface was up and a TCP connect failed, before and after both offline calls. The first try on 2026-11-30 made no call offline: the probe watched for 180 s and TCP connections kept working; the cause is not known. The notebook had been closed while the network was off, after a check that it was "Up to date" (seen).

## What this rules out

- The grant can't rest on `0x80042006` from a check first (H).
- The grant can't rest on "not open before, path matches, empty": C passes all three.
- A single read of the children straight after the call is not evidence that the notebook is new.
- Comparing addresses has to ignore case and the final slash, as the path key does.
- A check with `cftNone` is not free of effects: it leaves an existing notebook open, and turns a plain folder into a notebook.

## Not measured

- `cftNotebook` offline; a timeout; a signed-out account; OneDrive down with the network up; OneNote set to work offline.
- A notebook made in OneDrive between the check and the create.
- A business or SharePoint account. Phill keeps those refused.
- How long a large notebook stays empty after it opens.
