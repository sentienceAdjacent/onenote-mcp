# Writing pages: recipes

Read this before any page write; for creating, renaming, reordering or deleting pages, sections, section groups and notebooks, read `references/hierarchy-writes.md`. The safety rules in `SKILL.md` (Writing) always apply. Each write tool's parameter descriptions are the contract for its arguments, and this file's rules for the XML it accepts; this file says which tool to use, in what order, and what to tell the user. Example names ("notebook A", "MCP Test", "Trip plan") are placeholders.

## Before any write

- Write only when the user asks for that change. Never write to try something out, to test a grant, or to make a dialog appear.
- The page's notebook needs the user's write grant. The first write to a notebook without one shows the user a one-click dialog naming the notebook and its path (Accept or Decline); in the desktop app's chat it asks in the permission form instead (`SKILL.md`, Writing: Grants are the user's alone). If they decline, or the app can show neither, the write fails with `WriteNotGranted`: relay its `userAction` (it holds the terminal command) and stop. Never run that command yourself, and never edit OneNoteMcp's `settings.json`. `mcp__plugin_onenote-com-mcp_desktop__list_grants` shows the notebooks already granted (kind `writeNotebook`).
- Writes queue. Every OneNote MCP session on this PC shares one write lock, so a write may wait for another session's write to finish. A wait that runs out fails with `ComBusy`, and nothing was written.
- A write to a page the user is editing in OneNote at that moment can disturb their edit. Another OneNote add-in (OneMore) records that a write while the user's selection spans an equation can corrupt the equation; this server hasn't tested it. If the user says they're working on the page, ask them to finish or click away from it first.

## Which tool

- **A few lines or table rows** (change a line, edit a table cell, add a line or a row, remove a line or a row): `mcp__plugin_onenote-com-mcp_desktop__update_page_elements`, below. You send only the elements you change; the server rebuilds each touched Outline from the page as it is now. On a large page this costs a small fraction of resending the Outline.
- **A new block, the title, or a rewrite of most of a box:** `mcp__plugin_onenote-com-mcp_desktop__update_page_content` (recipes 1, 2 and 4).
- **A whole block:** `mcp__plugin_onenote-com-mcp_desktop__delete_page_content` (recipe 3).
- **Read for an edit with `compact: true`:** `mcp__plugin_onenote-com-mcp_desktop__get_page_content` then leaves out the author and time attributes (`author`, `lastModifiedBy`, `creationTime`, `lastModifiedTime` and the like) below `one:Page`, so a large page reads much shorter, and its `meta.basis` is the same as a full read's, so writes take it as usual.
- **The Markdown read** (`format: "markdown"`) is for finding lines: each line ends with a marker `<!--id:OBJECTID-->` naming its element, which you can use as an `insertBefore`, `insertAfter`, `append` or `remove` target. Never build a `replace` from it: it drops formatting, tags, styles and objects, so a line rebuilt from it loses them. Take a `replace`'s XML from an XML read (full or compact). Its `meta.basis` has no `elementHashes` unless you pass `includeHashes: true`; a `remove` needs its target's hash.

## Change a few lines or rows (`update_page_elements`)

1. Read the page with `mcp__plugin_onenote-com-mcp_desktop__get_page_content` and `compact: true` (or with `format: "markdown"` and `includeHashes: true` when you only insert, append or remove). A large result comes part by part (`references/large-results.md`): read the parts that hold your lines, or `expand` down to them.
2. Build `edits`, applied in order, all or none. Each is `{op, target, xml}`:
   - `replace` a line (an OE) with one `one:OE`. Its attributes and text are replaced, and its nested lines stay: send it without `one:OEChildren`, and add nested lines with `append` on it. A table cell's text is an OE, so a cell edit is a `replace` of that OE. Keep the attributes you want kept (`quickStyleIndex` or `style`, `one:List`, `one:Tag`): a minimal OE with `objectID`, `quickStyleIndex` or `style`, `one:List` and `one:T` is enough, without the author and time attributes.
   - `insertBefore` or `insertAfter` a line or a row; `append` a line to an Outline, a line (as a nested line) or a cell (`one:Cell`'s `objectID`), or a row to a table (`one:Table`'s `objectID`). A new row has one `one:Cell` per column.
   - `remove` a line (with its nested lines; the OE holding a table removes the table) or a row.
   - `xml` is one `one:OE` or `one:Row` that declares the namespace itself (`xmlns:one="http://schemas.microsoft.com/office/onenote/2013/onenote"`), with no `objectID` except a `replace`'s own on its root.
3. Pass a `basis` with the hashes of the elements you replace or remove: their `meta.basis.elementHashes` entries (for a row, those of the OEs in its cells). You can pass the whole `meta.basis`; only those hashes are compared. A missing one fails with `InvalidArgument`; a changed one with `StaleWrite`. An insert or append needs no hash.
4. Check the result. Merge its `meta.basis.elementHashes` (only what changed) into the basis you hold, and replace every old ID in `meta.replacedObjectIds` with its new one (the OE holding a table always gets a new one): drop the old keys and use the new IDs from then on. `meta.newObjectIds` gives the IDs of what you inserted, in edit order. `dateMoved` needs no action. Keep `meta.journalEntryId`: the change can be undone (recipe 6).

Edits can't name elements the same call inserts, can't touch the title, and can't remove the last line of an Outline (delete the box with `delete_page_content`), the last line of a cell (replace it with an empty line) or the last row of a table (remove the OE holding the table). OneNote marks every line of an Outline it rewrites as last changed by the user, even lines you didn't edit.

Changing a line in "Trip plan", adding a row to its table and removing another row:

```json
{
  "pageId": "{page ID}",
  "edits": [
    { "op": "replace", "target": "{line's OE ID}",
      "xml": "<one:OE xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" objectID=\"{line's OE ID}\" quickStyleIndex=\"{as read}\"><one:T><![CDATA[Book the train for Friday]]></one:T></one:OE>" },
    { "op": "append", "target": "{one:Table ID}",
      "xml": "<one:Row xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"><one:Cell><one:OEChildren><one:OE><one:T><![CDATA[Day 3]]></one:T></one:OE></one:OEChildren></one:Cell><one:Cell><one:OEChildren><one:OE><one:T><![CDATA[Museum]]></one:T></one:OE></one:OEChildren></one:Cell></one:Row>" },
    { "op": "remove", "target": "{row ID}" }
  ],
  "basis": { "elementHashes": { "{line's OE ID}": "{its hash}", "{each OE ID in that row's cells}": "{its hash}" } }
}
```

## The basis

- `mcp__plugin_onenote-com-mcp_desktop__get_page_content` returns `meta.basis`: the page's date and a hash of each Outline and OE, and of each image, ink drawing, inserted file or media file (`one:MediaFile`) placed directly on the page. Pass it unchanged as `basis`. The server compares it with the page as it is now: the date, and the hash of each Outline you send with an `objectID` (and of any OE you send outside an Outline, such as the title's, and of any image, ink, file or media file you send that sits directly on the page). A change since your read fails with `StaleWrite`, and nothing is written.
- Every successful write returns the page's new `meta.basis`. Use it for the next write to that page instead of re-reading.
- **Always use the newest basis you have.** After a write, OneNote can change Outlines you didn't send: adding an Outline can change the others' hashes. The write's own `meta.basis` already has the new hashes; an older basis then fails with `StaleWrite` although nobody else changed the page. (The server doesn't send `one:Position`'s `z`, so resending an Outline as read no longer re-stacks the page, and the stacking order can't be changed.)
- Never edit a basis, reuse one from another page, or build one, except to merge the parts of an oversized page (below). Without `basis`, the write is checked against the page's current version (read internally; nothing of it is returned), not against what you last read, with the warning `noBasis`. Leave it out only for a page you've just created (recipe 7), or in a password-protected section you can't read (recipe 5).
- A basis that lacks a hash the write needs makes the server skip that check, with the warning `partialBasis` (`update_page_elements` instead fails with `InvalidArgument`: send the target's hash).
- **A date that moved on its own:** OneNote can move a page's date without changing its content, for example while the page is on screen. When the content your write depends on still matches (the whole `pageHash` for `update_page_content` and `delete_page_content`; the targets' hashes for `update_page_elements`), the write goes through with the warning `dateMoved`, which needs no action. `StaleWrite` still means the content changed: re-read.
- **`get_hierarchy`'s page dates aren't a basis.** A page's `lastModifiedTime` in `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` (or `list_protected_pages`) is the hierarchy's date, which can lag the page XML's; a basis built from it can fail with `StaleWrite` though nothing changed. Take the basis from `get_page_content`.
- **An oversized page** (read part by part with `mcp__plugin_onenote-com-mcp_desktop__read_result`): each part's `meta.basis` has the page's date and the hashes of the Outlines, OEs and page-level images, ink, files and media files wholly inside that part. For a write, merge the `elementHashes` from the parts of the same `resultId` into one basis that covers every Outline and page-level image, ink, file or media file you send.

## Page XML for a write

- The root is `one:Page` with the page's `ID` and the namespace `xmlns:one="http://schemas.microsoft.com/office/onenote/2013/onenote"`. No DOCTYPE: a DOCTYPE, or XML that doesn't parse or fit the schema, fails with `InvalidXml`.
- Send only the Outlines you change or add. Outlines you don't send are kept as they are.
- An Outline sent with its `objectID` replaces that Outline's whole OE list. So send every OE `mcp__plugin_onenote-com-mcp_desktop__get_page_content` shows under it, nested OEs and OEs in table cells included, each with its `objectID`. Copy the OEs you don't change exactly as you read them, attributes and children included, and change only what the user asked for. An OE left out without being named in `removeObjectIds` fails with `InvalidArgument`: it isn't deleted.
- An Outline or OE sent without an `objectID` is new, and is added.
- An OE can't move between Outlines (`InvalidArgument`): send it without its `objectID` where it should go, and name it in `removeObjectIds` where it was.
- **Styles and note tags:** keep each OE's `quickStyleIndex` and each `one:Tag` as you read them. OneNote reads those indexes against the definitions in the XML you send, so the server adds every `one:QuickStyleDef` and `one:TagDef` your content uses and your XML lacks, copied unchanged from the page; you don't need to send them. To give a line one of OneNote's styles, use the `index` of the page's `one:QuickStyleDef` with that `name` (Title `PageTitle`, Heading 1 to Heading 6 `h1` to `h6`, Citation `cite`, Quote `blockquote`, Code `code`, Normal `p`). An index that neither your XML nor the page defines fails with `InvalidArgument`, and its `userAction` names it: use one the page defines, or send its definition (`one:TagDef` elements first, then `one:QuickStyleDef`, before `one:Title` and the Outlines).
- **Minimal OEs are accepted:** an OE you send needs only its `objectID` (for an existing one), `quickStyleIndex` or `style`, `one:List` and `one:T`; the author and time attributes a full read shows can be left out (a compact read already does). OneNote records the writing account as the last to change every line of an Outline it rewrites, whether you send those attributes or not.
- **Send text back as read.** Copy a `one:T` you don't change exactly as the read shows it. A line break OneNote put inside a tag (`<a …>` or `<span …>`) no longer matters: a line whose text differs from the read only in whitespace inside tags counts as unchanged, and a `onenote:` link already in that line stays accepted when you edit the line's text. A new link is checked as before (the `one:T` and links bullets below).
- `one:T` holds HTML in CDATA. Use only OneNote's own formatting: the tags `a`, `b`, `br`, `cite`, `code`, `del`, `em`, `font`, `i`, `ins`, `p`, `s`, `small`, `span`, `strike`, `strong`, `sub`, `sup` and `u`; the attributes `style`, `lang` and `dir`, `href` on `a`, and `face`, `size` and `color` on `font`; in `style`, no CSS function but `rgb()` and `hsl()`. A link may be an absolute `http`, `https` or `mailto` URL, an in-page `onenote:#` link, a `onenote:` link to a OneDrive or SharePoint notebook, a link to a local or network-share notebook, or a file link (next item). Anything else, and every `one:HTMLBlock`, fails with `InvalidArgument`; rewrite the text with allowed formatting, or as plain text. An equation comes back inside the text in OneNote's form, `<!--[if mathML]><math xmlns="http://www.w3.org/1998/Math/MathML">…</math><![endif]-->`: send it back exactly as read, and the line can still be changed, copied or restored. A new equation in the same form is accepted too, if it holds only MathML presentation markup with no URL. Any other comment is refused. Write `<` and `&` in the text as `&lt;` and `&amp;`.
- Links to local notebooks and files: a line holding a link OneNote made to a notebook on this PC or a network share (`onenote:///C:/…`, `onenote:///\\server\share\…`, or the `onenote:Section.one#…&base-path=…` form OneNote's section Copy writes) or to a file (`file:///C:/…`, `file://server/share/…`) can be changed, copied and restored. Keep such a link exactly as the read shows it. A new link to a file, or to a notebook or file on a network share, that no line on the page already has shows the user a dialog naming its target, as a new file path does; declined or no dialog, the write fails with `WriteNotGranted` and nothing is written: tell the user and stop, or send the text without the link if they want that. A new link to a notebook on a local drive needs no dialog. `restore_from_journal` never asks.
- An attachment already on the page (`one:InsertedFile`): send it exactly as your latest read shows it. Unchanged paths raise no dialog. The same goes for a recording or other media file (`one:MediaFile`). In one live check, OneNote kept a recording's file when its Outline was resent with an edit (whether the audio still played wasn't checked). If an Outline you sent comes back with fewer of them, `mediaLost` says so: re-read the page before adding a recording again, because a new Outline can be matched with the wrong one if someone else changed the page. Nothing warns about one you left out of the XML, so always send every one; one directly on the page is checked only when sent with its `objectID` (`readBackDiffers` if it's gone).

Changing the second of two paragraphs in one Outline:

```xml
<one:Page xmlns:one="http://schemas.microsoft.com/office/onenote/2013/onenote" ID="{page ID}">
  <one:Outline objectID="{Outline ID}">
    <one:OEChildren>
      <one:OE objectID="{first OE ID}"><one:T><![CDATA[First paragraph, unchanged]]></one:T></one:OE>
      <one:OE objectID="{second OE ID}"><one:T><![CDATA[Second paragraph, changed]]></one:T></one:OE>
    </one:OEChildren>
  </one:Outline>
</one:Page>
```

## 1. Change text on a page

For a few lines or table rows, `update_page_elements` (above) is cheaper; this recipe resends whole Outlines.

1. Find the page (Find a page by title in `SKILL.md`, or `references/reading-recipes.md`) and read it with `mcp__plugin_onenote-com-mcp_desktop__get_page_content`, leaving `includeBinary` false (`compact: true` makes a large page much shorter).
2. Build the XML as above: each Outline you change, whole, with every OE and its `objectID`. To delete paragraphs (OEs) from that Outline, leave them out and name their `objectID`s in `removeObjectIds`; an OE's nested OEs go with it. To change the title, send `one:Title` with its OE and that OE's `objectID`.
3. Call `mcp__plugin_onenote-com-mcp_desktop__update_page_content` with `pageId`, `xml` and `basis` = the read's `meta.basis`, unchanged.
4. Check `ok`, then the warnings (`references/errors.md`): `readBackDiffers` names an attribute OneNote changed or didn't apply (for a `style`, the CSS property with the values sent and read back) or an OE it re-created under a new `objectID` (an OE holding a table, sent with its `objectID`, always is, which is expected: use its new ID), `imageLost` an image gone from a sent Outline, and `mediaLost` a recording or other media file gone from one. With a dark page background, the server switches OneNote's page background to light for the write call alone, so the colours you send are kept; `coloursMayChange` means it couldn't (some colours may be stored differently), and `pageBackgroundLeftLight` that the background couldn't be switched back (the user can switch it in OneNote: View › Switch Background). When the switch was made and the page is on screen, OneNote draws it white, so the server then shows the next page of its section (for the only page of a section, a neighbouring section) and the written page again in each window showing it (this may bring OneNote forward); `pageNotRedrawn` means it couldn't, and the user switches to another page or section and back. With the user's `keepColoursInDarkMode` setting off (`/plugin configure onenote-com-mcp` in Claude Code, which wins when set, so once set it is changed there, and applies after a `/mcp` reconnect or Claude Code restart; settings.json for other clients), OneNote changes some colours a write sends: the read-back reports a changed paragraph colour as `readBackDiffers` but not a colour inside the text, and so does a restore (recipe 6).
5. Tell the user what changed, and that the change can be undone (recipe 6). Keep the result's `meta.journalEntryId`.
6. For another change to the same page, use the result's `meta.basis` (the newest one).

**`StaleWrite`:** the page changed since your read; the user or another program edited it. Re-read the page, then redo the change on the new content with the new `meta.basis`. If what changed touches the user's change (the same paragraph, or text the change depends on), tell the user what is different and ask before writing. Never resend the old XML or the old basis.

## 2. Add content

- **A paragraph in an existing Outline, or a table row:** `update_page_elements` with `insertBefore`, `insertAfter` or `append` (Change a few lines or rows, above). Or send that Outline whole (recipe 1), with the new OE, without an `objectID`, where it should go.
- **A new block:** send a `one:Outline` with no `objectID`, holding `one:OEChildren` and its OEs, none with an `objectID`. It's added beside the other Outlines, which are kept. Pass the read's `meta.basis` as usual.

```xml
<one:Page xmlns:one="http://schemas.microsoft.com/office/onenote/2013/onenote" ID="{page ID}">
  <one:Outline>
    <one:OEChildren>
      <one:OE><one:T><![CDATA[A new paragraph]]></one:T></one:OE>
    </one:OEChildren>
  </one:Outline>
</one:Page>
```

## 3. Remove content

- **A whole block (an Outline):** `mcp__plugin_onenote-com-mcp_desktop__delete_page_content` with `pageId`, `objectId` = that `one:Outline`'s `objectID`, and `basis`. It deletes one Outline per call; for several, call it again with the result's `meta.basis`. `readBackDiffers` means the Outline is still there.
- **One or more paragraphs (OEs), or table rows:** `update_page_elements` with `remove` (Change a few lines or rows, above), or `mcp__plugin_onenote-com-mcp_desktop__update_page_content`: resend their Outline without them and name them in `removeObjectIds` (recipe 1). `mcp__plugin_onenote-com-mcp_desktop__delete_page_content` on an OE fails with `InvalidArgument`. An Outline can't be left empty: to remove a box's last line, delete the box with `mcp__plugin_onenote-com-mcp_desktop__delete_page_content` instead (sending it with no OE fails with `InvalidArgument`). To remove every nested line under an OE, send that OE without its `one:OEChildren` and name the nested OEs in `removeObjectIds`; the OE itself is kept.
- **The title, an image or ink:** `mcp__plugin_onenote-com-mcp_desktop__delete_page_content` can't delete them (`InvalidArgument`). Ask the user to delete an image or ink in OneNote.
- In a password-protected section, `mcp__plugin_onenote-com-mcp_desktop__delete_page_content` also needs the section's read grant. Without it, it fails with `ReadNotGranted` and never shows a dialog. Ask the user whether they want the section read; if they do, read the page with `mcp__plugin_onenote-com-mcp_desktop__get_page_content` (its dialog asks them), then delete with that read's `meta.basis`.
- Every delete saves the page to the journal first, so it can be undone (recipe 6).

## 4. Add an image or attachment

- **A file on disk goes by its full local path.** For an image, send a `one:Image` holding `one:File` with `path` set to the file's full path; for an attachment, a `one:InsertedFile` with `pathSource` set to it. Put either in a new OE with no `objectID`, as in recipe 2, and pass the read's `meta.basis` as usual.
- **The user confirms each new path.** A file path that isn't already on that element shows the user a dialog naming the file, which they accept or decline; a new file link, or a new link to a network share, asks in the same dialog. In the desktop app's chat the write fails with `WriteNotGranted` and `permissionRequestId` instead, and the permission form lists each new path and link: call `mcp__plugin_onenote-com-mcp_desktop__request_permission`, wait for the user's answer, then retry the same call once. A network, device or relative path fails with `InvalidArgument`: ask the user for a local copy.
- **Declined:** the write fails with `WriteNotGranted`, and nothing is written. Tell the user and stop. Don't send the file another way (inline, or by another path) unless the user asks for that.
- **A client that can show neither a dialog nor the form** also gets `WriteNotGranted` for a new path. Tell the user; a small image can go inline instead (below) if they agree.
- **OneNote copies the file into the notebook** when it inserts it: a read afterwards shows OneNote's own copy (an attachment's `pathCache` is a `%TEMP%\{GUID}.bin` file; on a protected page it has been seen in a subfolder of `%TEMP%`), not the source path. So the page keeps the image or attachment after the original file is moved or deleted. That's expected.
- **Inline `one:Data` (base64)** only for a small image you already have as data, such as one copied from another page with `mcp__plugin_onenote-com-mcp_desktop__get_binary_page_content`, or on a client that can't show dialogs. Never read a large file and write it out as base64 to avoid the dialog.
- An image or attachment already on the page: send it exactly as your latest read shows it. Its unchanged paths raise no dialog.
- Afterwards, `imageLost` means a sent Outline holds fewer images than you sent: tell the user. Only what you sent is counted: leaving an image out of the XML isn't reported.

```xml
<one:Page xmlns:one="http://schemas.microsoft.com/office/onenote/2013/onenote" ID="{page ID}">
  <one:Outline>
    <one:OEChildren>
      <one:OE><one:Image><one:File path="C:\pics\a.png" /></one:Image></one:OE>
    </one:OEChildren>
  </one:Outline>
</one:Page>
```

## 5. Write in a password-protected section

- Adding content there with `mcp__plugin_onenote-com-mcp_desktop__update_page_content` needs only the notebook's write grant, and a write never shows the read-grant dialog. Changing or removing existing content, and every `mcp__plugin_onenote-com-mcp_desktop__delete_page_content`, also needs the section's read grant (below, and recipe 3).
- **With the section's read grant** (the user let you read it), write as anywhere else: recipes 1 to 3.
- **Without it, you can only add.** Send only new content: Outlines (or page-level images, ink or files) with no `objectID` at all, and a `one:QuickStyleDef` for every `quickStyleIndex` and a `one:TagDef` for every `one:Tag` `index` they use: here the server can't add the page's own, and an index your XML doesn't define fails with `InvalidArgument`. In a live check on a plain page (one run), a definition whose `index` was already in use left the existing one alone: OneNote gave the new one another `index`. A `readBackDiffers` warning can follow. Nothing else goes on the page: no `one:Title`, `one:PageSettings` or `one:Meta`, no attribute on `one:Page` but `ID`, no `removeObjectIds`, and a `basis` of `{lastModifiedTime}` only, or none (`noBasis`). Anything else, such as an `objectID`, a title, a hash in the basis or a `removeObjectIds` entry, fails with `ReadNotGranted` before the page is read. To find a page to add to, `mcp__plugin_onenote-com-mcp_desktop__list_protected_pages` gives the section's page IDs and dates without the grant (nothing while it is locked); or create a new page there (recipe 7), with its title given to `create_page` as `title`: that needs only the write grant. Its `lastModifiedTime` is the hierarchy's date, not the page XML's that the basis is compared with, so a basis built from it may meet a spurious `StaleWrite`: list again and retry once, or get the read grant (below) and use `get_page_content`'s `meta.basis`.
- Such a write succeeds with the warnings `noBasis` and `readBackWithheld`, and no `meta.basis`: nothing of the page comes back, and its other warnings carry counts only. Tell the user what you added, and that you can't see the rest of the page.
- Such a write gets at most a date check against someone else's edit, and none without a basis (`noBasis`). The date is weak: it can miss an edit not made in OneNote's window, such as another program's write to a page that isn't open in OneNote, so a `{lastModifiedTime}` basis may not catch it. Since you can only add, the write is not meant to replace anything of theirs.
- To change or remove existing content there, ask the user whether they want the section read. If they say yes, read the page with `mcp__plugin_onenote-com-mcp_desktop__get_page_content` (its dialog asks them), then follow recipes 1 to 3.
- A locked section fails with `SectionLocked`: ask the user to unlock it in OneNote.
- The journal entry of such a page is encrypted for the user's Windows account. A restore puts it back only into that same section, while the section is still password-protected.

## 6. Undo a change

**Your own recent edit, with the old content still in hand: write it back.** Send the previous content as a normal edit (recipe 1 or 3), with the newest `meta.basis`. The page stays where it is, nothing is duplicated, and the write is journaled like any other. Check the result: the returned `pageHash` should match the one from before your edit; if it doesn't, read the page and tell the user what still differs.

**Otherwise restore from the journal:** when you no longer have the old content (a new session, or an earlier change), after a delete you can't rebuild exactly, or when the user wants the old version as a copy beside the current one.

1. Call `mcp__plugin_onenote-com-mcp_desktop__restore_from_journal` with `entryId` = the `meta.journalEntryId` of the `update_page_content` or `delete_page_content` to undo, or of a page's `delete_hierarchy_object` or `permanently_delete_object` (for a section's permanent delete, each of its `meta.pageEntryIds`; `references/hierarchy-writes.md`), or the entry ID a failed write's message names. **Entry ID lost** (a new session, a restarted client)? Call `mcp__plugin_onenote-com-mcp_desktop__list_journal` with `objectId` = the page's ID (a deleted page: its old ID, or its ID in the recycle bin) or its section's ID, or with a time range, and take the entry's `entryId` (`snapshotKind` must be `page`). IDs change when a notebook is reopened or a section gets a password, so if the ID finds nothing, use a time range and match `parentNamePath`, `title` and `takenAtUtc`. Entries of a section that had a password when they were saved, or has one now, are never listed without its read grant, and nothing says so (nor is a file that is damaged, from a newer OneNoteMcp, in use, a link, or takes over 5 s to read; one in use may appear on a retry), and a grant given after the section was renamed, moved or deleted doesn't list the earlier ones; then the user has to find the entry's file. When more than one entry could be meant, ask the user which. Each entry is the page as it was just before that write, so to undo several changes to one page, restore the entry of the earliest.
2. Tell the user it's a **new** page: the restore never overwrites, so the edited page stays as it is, and they can delete whichever copy they don't want, in OneNote or, if they ask you, with `mcp__plugin_onenote-com-mcp_desktop__delete_hierarchy_object` (`references/hierarchy-writes.md`, recipe 4).
3. Say where it went. It goes into the page's own section if that still exists; else into the section at the same group/name path in the notebook; else into a section named `Recovered` in the notebook (the warning `restoredElsewhere` says which). `meta.pageId` is the new page, and `meta.parentId` its section: name it with `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` (`startNodeId` = that ID, `scope: self`).
4. Attachments and media files a delete's entry kept a copy of come back from that copy (the server writes it to a new temporary file, sends it, and deletes it afterwards); an edit's entry keeps none. `binaryMissing` counts what didn't come back: images that weren't on this PC when the entry was saved, and attachments and media files with no kept copy whose temporary copy is gone, or is in OneNote's own cache folder (or, on a protected page, in a `%TEMP%\OneNote\16.0\Exported\{GUID}\DNT` subfolder) instead of directly in the temp folder, and images, attachments or media files that were sent but weren't on the new page when it was re-read. For those last, look at the new page before adding anything: the re-read can be early. If it's gone, add it again only from the original file. Ink isn't checked this way. Tell the user which kinds are missing. The same re-read compares each line's style and quick style with what was sent: `readBackDiffers` names a line OneNote changed by position ("Outline 2, line 1", counting every line of that Outline in order, nested and table lines included; "the title, line 1"), with the CSS property and both values, or says an Outline came back with another number of lines or the page with another number of Outlines (counts only for a page from a password-protected section). Tell the user; the restore stands, so don't restore again. Every restored page is re-read once; binaries are counted only when some were sent. `readBackFailed` means the page was restored but couldn't be re-read: look at it, and don't restore again.

- A page from a password-protected section goes back only into that section, while it is still protected: `SectionLocked` while it's locked; `ObjectNotFound` if it's gone or no longer protected (relay `userAction`, which names the entry file).
- The notebook must be open in OneNote, at the path it had (`ObjectNotFound` otherwise: relay `userAction`), and needs the user's write grant.
- If the restore fails after it created the page, the error names that new, possibly empty page: ask the user to delete it before you try again.
- Entries are kept for 30 days by default, and may go sooner if the journal passes its size cap. When a change matters, still give the user its `meta.journalEntryId`: `mcp__plugin_onenote-com-mcp_desktop__list_journal` can find a lost one, but not in a password-protected section you hold no read grant for, and not in a journal folder the settings no longer name.
- `create_page` (without `parentPageId`) and `restore_from_journal` save no entry; `create_page` with `parentPageId` saves the section's layout only, which this tool can't restore. To undo a new or restored page, delete it to the recycle bin with `delete_hierarchy_object` if the user asks (`references/hierarchy-writes.md`, recipe 4), or the user deletes it in OneNote.

## 7. A new page, then its content

1. `mcp__plugin_onenote-com-mcp_desktop__create_page` with the section's ID as `sectionId` (`style` defaults to `blankPageWithTitle`), and the title the user wants as `title`: one line of plain text, at most 1,000 characters (the server escapes it; a line break, tab or other control or invisible character, or `title` with `style: blankPageNoTitle`, fails with `InvalidArgument` and no page is made). The new page's ID is in `meta.pageId`. This works in a password-protected section with only the write grant.
2. `mcp__plugin_onenote-com-mcp_desktop__update_page_content` with that `pageId` and an XML holding new Outlines only (no `objectID`s), and no `basis`. The warning `noBasis` is expected: nothing can have changed a page you just created.
3. With `titleNotSet`, the page was made but the title given wasn't written: don't create it again. If the message says the title may or may not have been set, check before setting it. If the page's title already held text when the server read it (from the section's template, or typed by the user meanwhile), or the page changed after that read (perhaps a title typed), the page keeps its title: **don't overwrite it**; change it only if the user asks, after reading the page or asking the user to look. In a password-protected section the message doesn't say which of the two happened. With `parentPageId`, a title write that may still be running means the page isn't placed (`subpageNotPlaced`, nothing sent): once OneNote responds, read the section before moving it. To set or change a title later, read the page with `mcp__plugin_onenote-com-mcp_desktop__get_page_content` and change its `one:Title` OE as in recipe 1; in a password-protected section you can't read, you can't (`ReadNotGranted`): tell the user they can type it in OneNote, or grant a read. `readBackDiffers` or `readBackFailed` after a title: the title OneNote kept differs, or wasn't checked; look at the page (or ask the user to) before changing it.

Each `create_page` call adds another page. If one fails with `outcomeUnknown: true`, list the section's pages before trying again. For a new **subpage**, pass `parentPageId` (`references/hierarchy-writes.md`, recipe 9).

## When a write fails

- **`outcomeUnknown: true`:** the write may or may not have happened. Before anything else, re-read: the page with `mcp__plugin_onenote-com-mcp_desktop__get_page_content` after `update_page_content` or `delete_page_content`, the section's pages (`mcp__plugin_onenote-com-mcp_desktop__get_hierarchy`, `scope: pages`) after `create_page` or `restore_from_journal`; after a hierarchy write, what `references/hierarchy-writes.md` (When a hierarchy write fails) names. Tell the user what you found, and redo the change only if it's absent and they still want it. Never retry a write blindly.
- **Without `outcomeUnknown`:** nothing was written, except that a failed restore may name a new page it created (recipe 6). Follow the error rows in `references/errors.md`.
- **`ComBusy`:** another write held the lock, or OneNote was busy; nothing was written. Retry once. If it's busy again, tell the user and wait for them. If the message says another session's write may still be running in OneNote, don't retry at once: wait as `userAction` says, and re-read what that session was changing before redoing it.

## What this release can't do

Deleting or moving a notebook, and deleting images or ink. Tell the user this release can't do it, and that they can do it in OneNote. Never work around it (`SKILL.md`, Writing). Renaming a page is a title edit (recipe 1); renaming sections, section groups and notebooks, reordering, deleting, moving, merging, restoring from the recycle bin and page levels are in `references/hierarchy-writes.md`; exports and opening packages in `references/exports-and-packages.md`.
