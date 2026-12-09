# Reading the XML

All XML is in the OneNote 2013 schema, namespace `http://schemas.microsoft.com/office/onenote/2013/onenote`, prefix `one:`. It's OneNote's own XML: the server never edits it, and only leaves out whole pages, such as recycle-bin pages in search results and pages of a password-protected section the user hasn't granted. The result names the pages it filtered (`meta.filtered`) or the sections it withheld (`meta.withheld`).

## Hierarchy XML

- Nesting: `one:Notebooks` > `one:Notebook` > `one:SectionGroup` (any depth) > `one:Section` > `one:Page`.
- Every node has an `ID` and a `name`. A notebook also has a `nickname`, which is what OneNote shows; match the user's words against `nickname` first, then `name`.
- IDs are opaque strings. Copy them exactly; never build, shorten or parse one. A page ID that starts like its section's ID is a coincidence to ignore, and a page's ID can change when it is moved to the recycle bin or to another section.
- **Recycle bin:** each notebook holds a `one:SectionGroup` with `isRecycleBin="true"` (named `OneNote_RecycleBin`). Its sections have `isDeletedPages="true"` and its pages have `isInRecycleBin="true"`. Skip all of these unless the user asks about deleted pages.
- **Password-protected sections:** a section with `encrypted="true"` has a password. With `locked="true"` too, it is locked: its pages can't be read until the user unlocks it in OneNote (the result also carries a `sectionLocked` warning). Even unlocked, its content needs the user's permission (see `references/protected-sections.md`).
- **Subpages:** `one:Page@pageLevel` is 1 for a top-level page and 2 or 3 for a subpage. Pages are listed in section order, so a subpage belongs to the nearest earlier page with a lower level.
- `lastModifiedTime` and `dateTime` (created) are UTC.
- `one:Meta` (`name`, `content`) can appear on a page in hierarchy XML; these are the tags `mcp__plugin_onenote-com-mcp_desktop__find_meta` searches.

## Page XML

- `one:Page` (with `ID`, `name`, `pageLevel`) starts with definitions and settings (`one:TagDef`, `one:QuickStyleDef`, `one:Meta`, `one:PageSettings`), then `one:Title`, then the content: `one:Outline` elements, and page-level `one:Image` or `one:InsertedFile`.
- **Title:** `one:Title/one:OE/one:T`.
- **Text:** each `one:Outline` is a text box. Inside it, `one:OEChildren` holds `one:OE` paragraphs, and an OE's own `one:OEChildren` holds its indented children. Each OE has an `objectID`.
- **`one:T` holds HTML inside CDATA**, such as `<![CDATA[Plan <span style='font-weight:bold'>B</span>]]>`. For plain text, drop the tags and decode entities. Keep `<a href="...">` targets when the user wants links.
- **Headings:** an OE's `quickStyleIndex` points at a `one:QuickStyleDef@index`. Its `name` is `h1`…`h6` for headings. Treat every other name (`p`, `PageTitle`, `cite`, `blockquote`, `code` and so on) as body text. OneNote's own style names map to these: Title is `PageTitle`, Heading 1 to Heading 6 are `h1` to `h6`, Citation is `cite`, Quote is `blockquote`, Code is `code`, Normal is `p`.
- **Lists:** an OE with `one:List/one:Bullet` or `one:List/one:Number` is a list item.
- **Order:** read Outlines in document order. If the layout matters, `one:Position` (`x`, `y`) places each one on the page.
- **Tables:** `one:Table` > `one:Row` > `one:Cell` > `one:OEChildren` > `one:OE`. `hasHeaderRow="true"` means the first row is the header. When you send it with its `objectID`, the OE that holds a table comes back under a new one after every write of its Outline (in a live check the table, rows, cells and their OEs kept theirs): `readBackDiffers` says it's expected. Use the new ID, which is also in `meta.basis`; a write that sends the old one fails with `UnknownObjectId`. Render small tables as Markdown tables.
- **Table layout:** `one:Columns` holds a `one:Column` per column (`index`, `width`, `isLocked`). A width you set holds only with `isLocked="true"`; otherwise OneNote may re-fit the column. In a large result's index (`read_result`), a `one:Table` entry's `children` counts its rows, plus one when the table has a `one:Columns` element.
- **Images:** `one:Image` (inside an OE, or directly on the page). In the default XML it holds `one:CallbackID@callbackID`, the handle for `mcp__plugin_onenote-com-mcp_desktop__get_binary_page_content`. With `includeBinary` true it holds `one:Data` (base64) instead, and images whose binary isn't on this PC are left out of the XML; `meta.binaryUnavailable` counts them. An `alt` attribute, when present, describes the image.
- **Attachments:** `one:InsertedFile` has `preferredName` (the file name shown), `pathSource` (where the file came from) and `pathCache` (OneNote's temporary copy). Report the file name, and don't open files from the paths in the XML. Each read of a page with an attachment or recording can make OneNote leave a new copy of the file in `%TEMP%` (`{GUID}.bin`, a new name every time), which OneNote never deletes; that's OneNote's behaviour, not something to clean up. Sometimes `pathCache` names a file in OneNote's own cache folder instead. A delete's journal entry keeps its own copy of the page's attachments and recordings, so `restore_from_journal` brings those back whatever form OneNote used; for any other entry it sends only a copy still directly in `%TEMP%`, and leaves the rest out (`binaryMissing`). On a protected page it has been seen in a subfolder of the temp folder, an unencrypted copy: see `fileCopyMayRemain` in `references/errors.md`. To keep an attachment when you resend its Outline, send it exactly as your latest read shows it. Send a recording or other media file (`one:MediaFile`) the same way: `mediaLost` warns if an Outline you sent comes back with fewer of them, but nothing warns about one you left out.
- **Note tags:** `one:Tag` on an OE (`index`, `completed`) refers to the `one:TagDef` with the same `index`, whose `name` says what it is ("To Do", "Important"). A To Do with `completed="true"` is checked.
- **Page tags:** `one:Meta` (`name`, `content`) is data attached by add-ins or tools, not visible text.
- Ignore `one:PageSettings`, `one:Size` and authorship or time attributes unless asked.
- `meta.basis` records the version that was read. Pass it unchanged as `basis` when you write the page (see `SKILL.md`, Writing); a read that won't lead to a write can ignore it.
