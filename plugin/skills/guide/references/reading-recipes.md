# Reading recipes

Read this to list notebooks or sections, read a page as text or read an image, deal with an image that isn't on this PC, walk up from an ID, or find Quick Notes. Finding pages (by title, full-text or by tag) is in `SKILL.md`. Example names below (such as "Work" or "Trip plan") are placeholders.

**List notebooks.**
Call `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` with no arguments. Report each `one:Notebook@nickname`.

**List the sections of a notebook by name.**
1. `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` with no arguments. Find the notebook whose `nickname` (else `name`) matches the user's words. If several match, or none, ask which one.
2. `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` with `startNodeId` set to that notebook's `ID` and `scope: sections`. Report the sections, grouped under their section groups, and leave out the recycle-bin group. If the user wants only top-level items, use `scope: children` instead.

**Read a page as text.**
1. Get the page ID (the recipes above, or Find a page by title in `SKILL.md`).
2. `mcp__plugin_onenote-com-mcp_desktop__get_page_content` with `pageId` and `format: "markdown"`: the server renders it for you (the title as a heading, lines with their indents, list marks and heading marks, tables, and placeholders such as `[image]`). Leave out the `<!--id:…-->` marker at the end of each line when you show it to the user.
3. Read the XML (leaving `includeBinary` false) only when you need what the Markdown leaves out (formatting, tags, styles and objects): before a write, with `compact: true` (`references/page-writes.md`; a `replace` is never built from the Markdown), or for an image's `callbackID` (Read an image, below). To render the XML as text yourself: render the title, then each Outline's paragraphs in order, with indentation for nested OEs, headings from `quickStyleIndex`, Markdown tables, `[ ]`/`[x]` for To Do tags, and `[image]` or the attachment name where those appear.

**Read an image.**
1. `mcp__plugin_onenote-com-mcp_desktop__get_page_content` with `includeBinary` false, and find the `one:Image` the user means. Take its `one:CallbackID@callbackID`.
2. `mcp__plugin_onenote-com-mcp_desktop__get_binary_page_content` with the `pageId` and that `callbackId`. `meta.binary` is the base64 image. Its type isn't stated: a value starting `iVBOR` is PNG, `/9j/` is JPEG, `R0lG` is GIF.
3. If the result has a `binaryUnavailable` warning and no `meta.binary`, the image isn't stored on this PC (common in notebooks stored online), or the callbackID was wrong. Check that you copied the callbackID from the default XML. If you did, follow **Missing images** below.
4. If the callbackID was a page-level `one:XPSFile`'s, the warning says it is a File Printout: the printout document itself can't be read through OneNote's API. Tell the user, and read the printout's page images (`one:Image` with `isPrintOut="true"`) instead if they want them.

**Missing images.**
Images in notebooks stored online often aren't on this PC until OneNote downloads them. Showing the page in OneNote downloads them (in the one page measured, within 2 seconds; large pages or slow connections may take longer), but it changes what OneNote shows and may bring OneNote forward, so never do it unasked.
1. Tell the user the image (or, from `mcp__plugin_onenote-com-mcp_desktop__get_page_content` with `includeBinary`, the `meta.binaryUnavailable` images) isn't on this PC. Mention that OneNote's File > Options > Sync > "Download all files and images" keeps images on this PC from then on.
2. Ask whether to show the page in OneNote now so it downloads the images. Make clear it will change the page OneNote shows, and may bring OneNote to the front.
3. Only if the user says yes: call `mcp__plugin_onenote-com-mcp_desktop__navigate_to` with the page's ID as `hierarchyId`. Then call `mcp__plugin_onenote-com-mcp_desktop__get_binary_page_content` again with the same `pageId` and `callbackId` (or re-read the page). If it still gives `binaryUnavailable`, don't retry again: the images may still be downloading, or OneNote may not have shown the page. Ask the user whether OneNote shows the page with its images (then you may read it once more, or show it once more if they ask), or to use the Sync setting, and stop.
4. If the user says no, or says nothing about it, don't call `mcp__plugin_onenote-com-mcp_desktop__navigate_to`. A request to read or show an image is not a request to change what OneNote shows.

**Walk up from a page ID.**
1. `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy_parent` with the page ID gives its section. Call it again with each `meta.parentId` until it returns the empty string, which means the previous ID was the notebook.
2. To name each level, call `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` with `startNodeId` set to that ID and `scope: self`.

**Quick Notes.**
`mcp__plugin_onenote-com-mcp_desktop__get_special_location` with `location: unfiledNotesSection` gives the Quick Notes section's file path, not its ID. To read it, find the `one:Section` whose `path` matches that path in a `scope: sections` hierarchy, comparing without regard to case or a trailing `\` or `/`. If none matches, the notebook holding Quick Notes isn't open in OneNote; tell the user.
