# Probe for spike #302: ID-only stub lines

Question: when an Outline is re-sent with an untouched line as `<one:OE objectID="..."/>` (no text), does that line keep
(a) its text and formatting and (b) its "last modified by"? Writes to OneNote: run against a test notebook only.

- `new --section <sectionId> --out <dir> [--no-tag]`: creates a page with lines A (bold), B and C (To Do tag), saves
  `before.xml`, re-sends the Outline with A and C as stubs and B changed to "Line B edited", saves `after.xml`.
- `existing --page <pageId> --oe <objectId> --out <dir>`: on a page with lines from two accounts, re-sends the first
  Outline with every line as a stub except `--oe`, whose first T gets " (edited)" appended. A stubbed line that has
  nested lines keeps an OEChildren of stubs, so its children aren't dropped by omission.

Stdout is JSON lines (`write`, `sent`, `oe` per line, `summary` with the yes/no for (a) and (b)); `--out` gets
`before.xml`, `sent.xml`, `after.xml` (and `seed-sent.xml` in `new`). The update passes the page's
`lastModifiedTime` as UTC with `force: false`; a refused update is reported with its HRESULT and the page is still read
back. Uses its own early-bound `IApplication` declaration (`Interop.cs`).

Run: `dotnet run --project spikes/probe-302-stub-lines -- new --section <id> --out <dir>`
