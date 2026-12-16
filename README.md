# OneNote MCP

[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor-GitHub-ea4aaa?logo=githubsponsors&logoColor=white)](https://github.com/sponsors/sentienceAdjacent) [![Support on Ko-fi](https://img.shields.io/badge/Support-Ko--fi-FF5E5B?logo=kofi&logoColor=white)](https://ko-fi.com/sentienceadjacent)

> [!TIP]
> **OneNote MCP is free, and built and tested in spare time.** If it saves you time, please [sponsor it on GitHub](https://github.com/sponsors/sentienceAdjacent) or [buy a coffee on Ko-fi](https://ko-fi.com/sentienceadjacent). It pays for fixes and for testing against each new OneNote and Claude release.

A local [MCP](https://modelcontextprotocol.io) server that lets Claude Code, the Claude desktop app and other MCP clients read and manage the notebooks in your **OneNote desktop app** on Windows. It talks to OneNote through its COM automation API on your own machine. No cloud account, Microsoft Graph or sign-in is involved.

> **Status: early preview.** The read tools work, and preview builds are published as GitHub prereleases. The write tools are in preview, with write grants, stale-edit checks and the recovery journal that protect them: page writes, creating, renaming, reordering, moving, merging and deleting sections, section groups and pages, subpages, restoring from the recycle bin, exports and opening OneNote packages. The app-state tools, which act on what OneNote shows and holds open only when you ask, are in preview too: showing a page, following a `onenote:` link, picking a section in OneNote's own picker, listing OneNote's windows, syncing, and closing and opening notebooks (see [Opening, closing and syncing notebooks](#opening-closing-and-syncing-notebooks)).

## Support this project

OneNote MCP is free and open source, and it is built and tested in spare time. Donations pay for time on fixes and on testing against new OneNote and Claude releases. If it saves you time, you can support it through [GitHub Sponsors](https://github.com/sponsors/sentienceAdjacent) or [Ko-fi](https://ko-fi.com/sentienceadjacent). Bug reports and sharing the project help just as much.

## What it does

**Reads, which never change anything:**

| Tool | What it does |
|---|---|
| `get_hierarchy` | notebooks, section groups, sections and pages as OneNote's XML, at any depth (`scope`); `compact: true` gives a shorter list with names, IDs and kind flags only |
| `get_hierarchy_parent` | the parent of a page, section or section group |
| `get_page_content` | a page as OneNote's own XML, with a `basis` (the version Claude read) that the write tools check an edit against. Binaries are optional. With `compact: true` it leaves out each line's author and time attributes, so a large page reads much shorter and the `basis` stays the same; with `format: "markdown"` it returns the page as Markdown for reading, one line per element, each ending with a marker that names the element's ID (`includeHashes: true` adds the hashes a removal needs). The Markdown can't be written back |
| `get_binary_page_content` | one image or attachment, base64 |
| `find_pages` | full-text search, including pages Windows Search hasn't indexed yet; recycle-bin pages are filtered out, and the result holds only the matching pages and the notebooks, section groups and sections they're in; each page matched on its text comes with an excerpt of up to 200 characters around the match (`meta.snippets`; none for password-protected sections); `titleOnly: true` matches page titles only, without reading any page, which is much faster |
| `find_meta` | find pages carrying a given `one:Meta` tag; the result holds only the matching pages and the notebooks, section groups and sections they're in |
| `get_hyperlink_to_object` / `get_web_hyperlink_to_object` | `onenote:` and web links to a notebook, section, page or paragraph. Claude gives the `onenote:` link, which opens in the OneNote app, when you ask for a link, and the web link only when you ask for a web link or one to share. In the Claude desktop app's chat, though,, where a `onenote:` link can't be clicked, Claude gives the web link and offers to open the page in OneNote |
| `get_special_location` | OneNote's backup, unfiled-notes and default notebook folders |
| `read_result` | reads a result that was too large to return whole, part by part (see below). It never calls OneNote |
| `list_grants` | lists your grants: the notebooks you've allowed Claude to write to, the notebooks where you've allowed permanent deletes without a dialog each time, and the password-protected sections you've allowed it to read, how and until when. It can't create or change a grant |
| `request_permission` | Claude desktop app only: should show you the permission form in the chat for a request that is waiting for you (a write, a protected-section read, a permanent delete, files or links on a page, a new notebook's folder, a new export folder), or, with `kind: revoke` and a grant from `list_grants`, asks you whether to remove that grant (see [Write grants](#write-grants)). It grants nothing itself. If you don't see the form, Claude retries after about 30 seconds and tells you what to do instead (for a write or read grant, the `OneNoteMcp grant` command to run in a terminal) |
| `get_permission_request` / `answer_permission` | the permission form's own tools, offered only on the form's connection, never to Claude: they fetch the request's words and send your answer (with a chosen folder where the form asks for one) |
| `list_journal` | lists [recovery journal](#recovery-journal) entries, newest first, by page or section ID and time, so Claude can find an entry ID it lost. Each entry's ID, the tool that made it, what and where it was, and when; never content, and no title unless the section is found open and unprotected at that moment. It changes nothing |
| `list_protected_pages` | lists the pages of a password-protected section (or one under an export, opened-copies or backups folder) by ID and last-modified date only, sorted by ID, without your read grant: never a title, text or level. So Claude can see how many pages the section has and when each last changed, and name one to you, but reading one still needs your read grant. A locked section lists nothing. It changes nothing |

**User-visible, only when you ask:**

| Tool | What it does |
|---|---|
| `close_notebook` | closes an open notebook in OneNote, by its ID, which removes it from OneNote's notebook list. It needs no write grant and changes no content, and it never forces the close: it first asks OneNote to sync the notebook and waits about 10 s, so an edit Claude just made isn't lost. If OneNote was showing the notebook, its view may go blank, and a notebook stored online may show a "syncing changes" box until it is done. Every ID in the notebook changes when you reopen it; your grants for it are kept |
| `open_notebook` | opens an existing local notebook in OneNote by its folder (such as the path `close_notebook` reports), which adds it to OneNote's notebook list. It never creates anything: the folder must already hold a notebook (a `.onetoc2` file) and not sit inside another notebook's folder, and URLs, network, device and relative paths, files (`.one`, `.onepkg`), folders inside OneDrive and folders without a `.onetoc2` are refused before anything is sent to OneNote. A notebook stored online, or in a OneDrive folder, you reopen in OneNote yourself. A notebook that's already open is returned as it is. It needs no write grant and gives none; the notebook gets new IDs, and its sections may take a few seconds to list |
| `navigate_to` | shows a notebook, section group, section or page in OneNote, optionally selecting one object on it. It changes what OneNote shows and may bring it to the front, so the plugin's `guide` skill tells Claude to call it only when you explicitly ask, for example to download a page's missing images. It uses OneNote's first window, or the window you mean when Claude passes one of `get_windows`' handles. It changes no content |
| `navigate_to_url` | follows a `onenote:` link (one you paste, or one `get_hyperlink_to_object` gave) to a page, section or notebook stored online (OneDrive or SharePoint) that is open in OneNote, in the window OneNote picks or the one you mean when Claude passes one of `get_windows`' handles. It changes what OneNote shows and may bring it to the front, so the `guide` skill tells Claude to call it only when you ask. It refuses web links, links into notebooks on this PC (Claude uses `navigate_to` with the object's ID for those), links into notebooks that aren't open (it never opens one) and anything that doesn't look like OneNote's own links, before OneNote sees them. OneNote can accept a link and land somewhere else (a deleted page, a locked section), so afterwards it checks OneNote's current window and says whether it reached the target, and whether what it opened is in the notebook's Recycle Bin (a deleted page's link opens it there; Claude then offers to restore it). The link itself is never logged. It changes no content |
| `quick_filing` | shows OneNote's own section picker, with a title Claude sets, so you can point at a section instead of naming it; Claude gets the section you choose. It may bring OneNote forward but doesn't block it, and it waits up to 5 minutes for you. Cancel or Esc chooses nothing. After 5 minutes Claude stops waiting, and the picker may stay on screen until you close it; a choice made in it then is ignored. The `guide` skill tells Claude to call it only when you ask to choose a place. It changes no content |

**App state, only when you ask:**

| Tool | What it does |
|---|---|
| `get_windows` | lists OneNote's open windows and what each shows (notebook, section group, section and page), which one you're in, and whether it's a quick note, so Claude can tell which page you're looking at. It changes nothing on screen, but the `guide` skill tells Claude to call it only when you ask, or refer to what you're looking at ("this page"). A window on a page of a password-protected section you haven't granted reads names the section without the page |
| `sync_hierarchy` | asks OneNote to sync a notebook, section group, section or page. It changes nothing on screen, but the `guide` skill tells Claude to call it only when you ask for a sync, never on its own after a write. A success means OneNote accepted the request, not that the sync ran or finished: OneNote doesn't report that, so the result carries a `syncRequested` warning. Check File > Info > View Sync Status in OneNote to see how it went |

**Writes, only in notebooks you grant (first preview):**

| Tool | What it does |
|---|---|
| `create_page` | adds an empty page at the end of a section, and returns its ID; with `parentPageId`, a subpage of that page, after its subpages; with `title`, the page gets that title (plain text, one line, up to 1,000 characters), also in a password-protected section you haven't granted a read of. An empty or blank `title` counts as none. If the page is made but its title isn't set, it says so with a `titleNotSet` warning, and the page is kept; a title already on the page (from the section's template, or one you typed meanwhile) is never overwritten. If the title may still be being written when OneNote stops responding, a subpage isn't placed (`subpageNotPlaced`). It works only in a notebook you've granted: in Claude Code, the first write to a notebook raises a dialog where you click Allow, in the Claude desktop app's chat a permission form, or you grant it with `OneNoteMcp grant --write "Notebook name"` (see [Grants](#grants)); otherwise it fails with `WriteNotGranted`. In a password-protected section it needs only that write grant, never a read grant, except with `parentPageId`, which also needs your read grant for that section |
| `update_page_content` | changes a page with OneNote's own page XML, checked against the version Claude last read: if the page changed since, it fails with `StaleWrite` and nothing is written (if only its last-modified date moved, OneNote doing that on its own while the content still matches, it goes through with a `dateMoved` warning). Outlines it doesn't send are kept; an OE can be deleted only by naming it. Each write first saves the page to the [recovery journal](#recovery-journal), then re-reads it and warns about any attribute OneNote changed or didn't apply, and when a block of content it sent comes back with fewer images or recordings than were sent (`imageLost`, `mediaLost`); one Claude leaves out of what it sends isn't reported. Claude calls it only when you ask to change a page. It needs the same write grant as `create_page`; in a password-protected section you haven't granted a read of, it can only add new content. |
| `update_page_elements` | changes single lines (OEs) and table rows of a page by their IDs: replaces, inserts, appends or removes them, several in one call, all or none, without Claude resending the page. It is the cheaper way to change a few lines or rows: in a live check, adding 16 rows of 9 cells to a table sent about 18,000 characters; the same change made by resending the block was reported to take about 514,000 tokens. The server rebuilds each block it touches from the page as it is now, so content added elsewhere meanwhile is kept; OneNote marks every line of a rewritten block as last changed by you. Only the elements it replaces or removes are checked against the version Claude last read (`StaleWrite` if one changed); if only the page's date moved, the write goes through with a `dateMoved` warning. The result gives the new elements' IDs, and the IDs OneNote changed (the line holding a table always gets a new one). It can't change the title or leave a block, cell or table empty. It takes the same journal entry, checks and write grant as `update_page_content`, and Claude calls it only when you ask to change a page. |
| `delete_page_content` | removes one Outline (a block of content) from a page, checked against the version Claude last read: if the page changed since, it fails with `StaleWrite` and nothing is deleted (if only its last-modified date moved and the page still matches, it goes through with a `dateMoved` warning). It deletes whole Outlines only; single paragraphs (OEs) are removed with `update_page_content`, and it can't delete images or ink. Each delete first saves the page to the recovery journal, then re-reads it to check the Outline is gone. Claude calls it only when you ask to remove a block of a page. It needs the same write grant as `create_page`, and in a password-protected section also your read grant for that section (Claude reads the page first, which asks). |
| `restore_from_journal` | brings back a page as it was before an `update_page_content`, `delete_page_content` or `delete_hierarchy_object`, from the [recovery journal](#recovery-journal) entry that write saved (its `meta.journalEntryId`; entries are kept 30 days). It never overwrites: it makes a new page in the page's own section, else in the section at the same group/name path, else in a `Recovered` section it creates in the notebook. A page from a password-protected section goes back only into that section, while it is still protected. Attachments and recordings the entry kept a copy of (a delete's entry, see [Recovery journal](#recovery-journal)) come back from that copy; images missing from the snapshot, and other attachments and recordings whose temporary copy is gone, aren't restored, and the result says how many; when it sent any image, attachment or recording, it also re-reads the new page and counts those OneNote didn't keep. A section's or section group's entry from `delete_hierarchy_object` can't be restored this way: the result says it is in the notebook's recycle bin. Claude calls it only when you ask to bring back a page's earlier version. It needs the same write grant as `create_page`. |
| `create_section` | adds an empty section to a notebook or section group, by the parent's ID and the section's name (`.one` is added unless the name ends with it), and returns its ID. A name with a path separator, `..`, a character Windows can't hold in a file name, a control, invisible or text-direction character, a reserved name or a leading or trailing space or dot, or one longer than 128 characters, is refused. If a section of that name is already there, it returns that one with an `alreadyExisted` warning and creates nothing; a section group of that name there is refused. Claude calls it only when you ask for a new section. It needs the same write grant as `create_page`. |
| `create_section_group` | adds an empty section group to a notebook or section group, with the same name rules, existing-name behaviour and write grant as `create_section`. A name with a `.` works too: OneNote can't create such a group directly, so the server creates it without the `.` and renames it to the name you asked for in the same call. In a notebook stored on OneDrive, where that rename never reaches OneDrive, a name with a `.` is refused: create that group in OneNote. |
| `create_notebook` | creates a notebook and opens it in OneNote. In Claude Code it shows you a dialog to choose where it goes: a folder on this PC (prefilled with the folder Claude proposes, or OneNote's default notebook folder when it isn't inside OneDrive), or a folder of your personal OneDrive that already holds a notebook open in OneNote. If the folder you choose on this PC doesn't exist yet, you're first shown its full path and asked whether to create it, with any missing folders above it (in the permission form: **Create folder and notebook** or **Cancel**); nothing is created until you say yes, and Cancel creates nothing. On this PC the notebook gets its own new folder, which must not exist yet or be empty, and must not be inside another notebook (open or closed: a folder holding a `.onetoc2` file counts), OneNoteMcp's own folders, a OneDrive-synced folder (your Documents folder may be one: pick a OneDrive folder in the list instead) or a network share. In the Claude desktop app's chat the [permission form](#write-grants) asks the same instead; a client that can show neither can't create notebooks. Because you chose the place, a new notebook on this PC gets a write grant automatically (`list_grants` shows it as `created`); if that can't be saved, or OneNote hands back a notebook that already holds sections, the notebook is still created, with a `createdNotGranted` warning and no grant. In OneDrive the name can't contain `#` or `%`, a place that already has a saved write grant is refused, and the server first asks OneNote whether something is already there; if so, nothing is created, but OneNote has opened what it found (left open, and a plain folder may have become a notebook). A notebook created in OneDrive never gets a write grant automatically, because nothing proves it is new: the call waits 10 seconds, reads it back and always adds `createdNotGranted`, which says when it may be a notebook you already had. Business OneDrive and SharePoint aren't offered. OneNote's API can't delete a notebook: close it (`close_notebook`, or in OneNote) and delete its folder yourself. |
| `rename_hierarchy_object` | renames a section, section group or notebook (for a notebook, the name OneNote shows; its folder keeps its name), with `create_section`'s name rules. A name another section or section group under the same parent already uses, or another open notebook's name, is refused. A page is renamed by editing its title. Locked sections, and section groups in a notebook stored on OneDrive (whose rename never reached OneDrive in testing), are refused: rename those in OneNote. Each rename first saves the node's hierarchy to the recovery journal, then re-reads it. Renaming a password-protected section ends its read grant, so you're asked again. Renaming a section group that holds one ends it too. A rename that would move a section onto a location where you hold a read grant (for example where a granted section was before it was renamed) is refused, so a rename can never hand one section's grant to another. Claude calls it only when you ask to rename something. It needs the same write grant as `create_page`. |
| `reorder_hierarchy_children` | puts the sections and section groups of a notebook or section group, or the pages of a section, in a new order. Claude must list every child once, so nothing is left out or moved to another parent; sections stay before section groups, and a page moves with its subpages. The notebook list itself can't be reordered. Each reorder first saves the parent's hierarchy to the recovery journal, then re-reads it. Claude calls it only when you ask to reorder or sort. It needs the same write grant as `create_page`. |
| `delete_hierarchy_object` | moves a page, section or section group to its notebook's recycle bin, where you can restore it in OneNote. A page goes to Deleted Pages under a new ID (returned as `meta.recycleBinId`; the warning `recycleBinIdMissing` means it couldn't be told apart, and the delete still happened); a section keeps its ID; a section group dissolves, its sections going to the recycle bin one by one. It needs the notebook's write grant, and saves a recovery-journal entry first: a page's can be restored as a new copy with `restore_from_journal`, while a section's or group's only records its layout. A notebook, a page in a password-protected section (delete it permanently instead: here, which needs your read grant for the section, or in OneNote), a page with subpages (delete those first), a locked section or a group holding one, and anything already in the recycle bin are refused. |
| `permanently_delete_object` | deletes a page, a section or an empty section group for good, skipping the recycle bin, checked against the version Claude last read (`StaleWrite` otherwise). Besides the notebook's write grant it needs your confirmation: a dialog (in the Claude desktop app's chat, the [permission form](#write-grants)) names what will go and asks you to confirm that one delete with one click, unless you've given the notebook a [permanent-delete grant](#permanent-delete-grants). A copy is kept first: a page in the recovery journal; a section as a OneNote [backup](#backups) file plus each of its pages in the journal (each restorable as a new page with `restore_from_journal`); an empty group as a journal record. If the backup can't be made, nothing is deleted; OneNote can't back up an empty section, so one is refused (delete it to the recycle bin instead). A section already in the recycle bin can be deleted this way. Notebooks, password-protected sections, groups that hold anything, a page in the recycle bin and Deleted Pages (empty the recycle bin in OneNote), and a page with subpages are refused. A page in a password-protected section also needs your read grant for that section, given before the call (Claude reads the page first, which asks): without it nothing is deleted and no dialog is shown, even with a permanent-delete grant. Claude calls it only when you explicitly ask to delete something permanently. |
| `move_hierarchy_object` | moves a page to another section, or a section or section group to another notebook or section group, checked against the version Claude last read. It needs the write grant of every notebook it touches. A page gets a new ID and moves without its subpages, which stay behind as top-level pages. Nothing leaves a password-protected section this way: such a page, section, or a group holding one, is refused (move it in OneNote). A section or group can't go from a cloud (OneDrive or SharePoint) notebook into another notebook's section group in one step: move it to that notebook's root first. Both places are saved to the recovery journal first, as a record. Claude calls it only when you ask to move something. |
| `merge_sections` | copies every page of one section to the end of another, in the same notebook or another, under the same grants as a move. The source section stays as it was; delete it afterwards if you want it gone. Merging twice makes a second set of copies. A password-protected source is refused; copies into a protected section stay encrypted. Claude calls it when you ask to merge sections or to copy every page of one section into another. |
| `set_page_level` | makes a page a subpage (level 2 or 3) or a top-level page, with its own subpages moving by the same amount. A level that wouldn't sit under a parent page is refused, with which page is in the way. In a password-protected section it also needs your read grant. Claude calls it only when you ask. |
| `restore_from_recycle_bin` | brings a deleted page or section back out of the recycle bin: where you say, or, by default, where it was deleted from (known when Claude deleted it; for one you deleted in OneNote, Claude asks you where it goes). A page comes back with a new ID, as a top-level page; a section group comes back section by section. When several deleted items match what you asked for, Claude lists them (where each was, and when it was deleted) and asks you which before restoring. If an item's recycle-bin ID has gone stale (the notebook was reopened, say) and it is matched by name to several deletes, nothing is restored and Claude asks you which. A password-protected section, or one under the opened-copies folder or the backups folder, or a loose OneNote copy in an export folder, goes back only where it was, still protected (a password-protected one also locked). Claude calls it only when you ask to restore something. |
| `publish` | exports a page, a section or a notebook to a file: PDF, XPS, Word, MHTML, HTML, EMF (a page only), a OneNote section file, or a OneNote package (`.onepkg`, the only format for a notebook). Files go only under your [export folders](#export-folders), and a full path in another folder asks you to add it; nothing is ever overwritten. A section group is exported section by section. It needs no write grant and changes nothing in OneNote. Exporting a password-protected section, or a page in one, needs your read grant and gives an unencrypted file, which Claude tells you; a notebook package keeps protected sections encrypted. Claude calls it only when you ask for an export. |
| `open_package` | opens a OneNote package (`.onepkg`) as a separate copy: it unpacks it into a new folder in `%USERPROFILE%\.onenote-mcp\opened` and opens that in OneNote, beside the original. See [Opened packages](#opened-packages). Claude calls it only when you ask to open a package. |

Results are always OneNote's own XML, so tables, tags, ink, images and attachments survive the trip. The server never edits it: it only leaves out whole pages, such as recycle-bin pages in search results and pages of a password-protected section you haven't granted, and the result names the pages it filtered or the sections it withheld. When something is degraded, such as a cloud image that isn't on this PC, a locked section or search results that may be incomplete, the result says so in `warnings` instead of failing.

**Grants.** Claude writes only in notebooks you've granted, deletes permanently only with your confirmation or permanent-delete grant, and reads a password-protected section's content only with your read grant for that section. It can't grant itself any of them: see [Grants](#grants).

**Large results.** A result up to `results.inlineMaxChars` characters (100,000 by default) comes back whole. Its text is one line of JSON (the result's `meta` and `warnings`), then the XML exactly as OneNote returned it, not escaped into JSON. A bigger result, such as a long page or a whole notebook's pages, is kept in the server's memory and comes back as an index: one entry per child element, with its size and a label (a section's or page's name, or the first 80 characters of an element's text). `read_result` then returns any element, run of elements, deeper index, or character range of it, each an exact substring of what OneNote returned, so nothing is lost or rewritten. A stored result lasts 30 minutes after its last read, and is never written to disk.

The plugin also installs a `guide` skill that teaches Claude to use the tools well: when to page a large result, what each warning means, how to change a page safely and undo the change, how to create, rename, reorder, move, merge, delete and restore sections, section groups and pages and undo each, how to make subpages, export and open packages, when it may show pages, follow links, open the section picker, sync, and close and open notebooks (only when you ask), and never to grant access, edit OneNoteMcp's files, or run the grant or uninstall commands itself.

## Requirements

- Windows 10 or 11
- **OneNote desktop** (Microsoft 365, `ONENOTE.EXE`), **running in a window** (minimised is fine). The Windows 10 "OneNote for Windows" store app has no COM API.
- Claude Code, the Claude desktop app, or any MCP client that can run a local stdio server
- Run the server at the same privilege level as OneNote, normally *not* as administrator

## Safety model

| | |
|---|---|
| **Reading** | Allowed on every notebook, except the content of password-protected sections, which needs your read grant for that section (see [Grants](#grants)). Reads never change anything. |
| **Focus** | The server never brings OneNote to the front or moves your view unless you ask. The five user-visible tools, `navigate_to`, `navigate_to_url`, `quick_filing`, `close_notebook` and `open_notebook`, change what OneNote shows or holds open; the `guide` skill tells Claude to call them only when you ask, and no other tool calls them. Whether one brings OneNote forward varies, so none promises either way. A create (such as `create_notebook`) may also bring OneNote forward. It never closes or kills OneNote itself. |
| **Logs** | IDs, error codes and timings only, never note content. |
| **Writing** | Only in a notebook you've granted, by clicking Allow in a confirmation dialog (Claude Code) or in the permission form in the chat (Claude desktop app), or with `OneNoteMcp grant --write` (see [Grants](#grants)). The model can't grant itself access. Writes run one at a time across every server process on this PC. |
| **Permanent delete** *(preview)* | Needs the write grant plus your confirmation for each delete, or a permanent-delete grant for the notebook (see [Permanent-delete grants](#permanent-delete-grants)). A copy is kept first, for 30 days (see [Backups](#backups)). |
| **Undo** | Before every change to a page, rename, reorder or delete, the server saves what it changes to a local journal: a page as a compressed snapshot, which `restore_from_journal` brings back as a new page; a section, section group or notebook's layout as a record. A section's permanent delete also keeps a OneNote backup file (see [Recovery journal](#recovery-journal)). |
| **Stale edits** | A write is refused with `StaleWrite` if the page changed since Claude read it (its last-modified date moved, or what the write changes differs), and nothing is written. For a section, section group or notebook, only its last-modified date is compared, a weaker check. Best effort: on a page that isn't displayed in OneNote, an edit another program makes through COM doesn't move the page's last-modified date, so only the comparison of the content Claude is changing catches it. |

**Limits, stated honestly:**
- Search results may be incomplete while Windows Search catches up. Results always say `possiblyIncomplete`.
- To make repeat searches fast, `find_pages` remembers each page's text in memory (never on disk) until the page's last-modified time changes. A page that another program (another add-in, or a second OneNote MCP session) edits through COM while it isn't open in OneNote keeps its old time, so a search can match it against its old text until it next changes or the server restarts. Edits made in OneNote itself are seen. Set `search.cacheMaxMB` to `0` to turn this off. Each server process also fills the cache in the background when it starts, most recently changed pages first, a few pages at a time and pausing while any of its own tool calls runs, so the first search after a start is fast too; pages in password-protected sections are never read for it. Set `search.fillCacheAtStart` to `false` to turn just the fill off. The cache only helps searches whose candidate pages fit in it: when a search has more candidate pages than `search.cacheMaxMB` holds, each repeat of it reads most or all of them again.
- **Missing images.** Images in notebooks stored online often aren't on this PC until OneNote downloads them, and the API can't read them until then. They're reported as unavailable (`binaryUnavailable`) instead of failing, and the server never fetches them by itself. Two ways to get them: turn on File > Options > Sync > "Download all files and images" in OneNote, or ask Claude to show the page in OneNote (`navigate_to`, which changes what OneNote shows and may bring it to the front), which downloads its images (in the one page measured, within 2 seconds; large pages or slow connections may take longer), then read it again.
- A File Printout's printout document (`one:XPSFile`) can't be read through the API at all. It's reported as unavailable too; the printout's page images are separate images.
- **Grants** (read and write) guard against mistakes and casual misuse, not against hostile software already running as you. A grant belongs to its section's or notebook's location (its file, folder or OneDrive URL), so a different section that later appears at a granted location inherits the grant without asking. The grant dialog is one click, Allow or Deny, so a Claude Code elicitation hook can answer it automatically, and headless runs cancel it (so nothing is granted). The plugin blocks Claude from changing `settings.json`: a `PreToolUse` hook denies any file write in its folder (`%USERPROFILE%\.onenote-mcp`, and the old `%APPDATA%\OneNoteMcp`), any shell command that names it or either folder (written as `%USERPROFILE%`, `~`, `$HOME`, `%HOMEDRIVE%%HOMEPATH%` or a full path; `.onenote-mcp-other` is a different folder), any shell command that runs the grant command or `uninstall` (whose `--purge` deletes it), and any shell command that starts OneNoteMcp itself in any other way (only your MCP client starts it, so Claude can't start copies of it that pretend to be the desktop app's chat and permission form and approve its own request), and the skill tells Claude never to edit it or run the grant command. The same hook denies Claude any file write in the [recovery journal](#recovery-journal)'s folder and any shell command that names it (or that names `.onenote-mcp\journal` or `OneNoteMcp\journal` under any folder), even one that only reads, except one plain copy of a [backup](#backups) out of it; if `journal.path` is a drive root, your profile or another system folder, only file writes under the journal's own file names are denied. `Read`, `Grep` and `Glob` aren't checked, so an entry can still be read with them. That block works in Claude Code only (other clients have no such hook), and is best effort: a deliberately disguised shell command can get past it, and nothing stops another program from editing these files.
- **The permission form** (Claude desktop app) is offered only to apps that name themselves as the desktop app's chat or form connection (`clientInfo.name`). That name is self-declared, so it is a compatibility gate, not proof: the safety rests on the chat's connection never being offered the answering tools, and on the form answering only requests made by another connection. The form's chat line arrives as a message from you. Nothing guards `approvals.json` in the desktop app, which runs no plugin hook; in Claude Code the plugin's hook guards it like `settings.json`. The form has been tried in the Claude desktop app for Windows only.
- **The journal holds copies of your note content** on disk, section backups and a deleted page's attachments and recordings included, for 30 days by default, and DPAPI encryption of protected-section entries doesn't keep them from programs running as you (see [Recovery journal](#recovery-journal)). `OneNoteMcp uninstall --purge` removes it (see [Uninstall](#uninstall)).
- **What writes can't do.** Claude can add pages, change and add content, remove blocks and paragraphs, restore a page from the journal, create sections, section groups and notebooks, rename, reorder, move and merge them, make subpages, delete pages, sections and section groups, to the recycle bin or permanently, restore them from the recycle bin, export, and open packages. It can't delete a notebook (close it, in OneNote or with `close_notebook`, then delete its folder yourself), move a notebook, or delete images or ink, and it can create a notebook in OneDrive only in your personal account, in a folder that holds an open notebook. `update_page_content` refuses `one:HTMLBlock`, and HTML in page text beyond OneNote's own formatting.
- **Images and attachments from a file.** Claude adds a file from your PC by its full local path, and each new path shows you a dialog naming the file (in the Claude desktop app's chat, the [permission form](#write-grants)), to accept or decline; declining, or a client that can show neither, writes nothing. OneNote copies the file into the notebook when it inserts it, so the page keeps it after you move or delete the original. Network, device and relative paths are refused.
- **A page you're editing.** A write to a page you're editing in OneNote at that moment can disturb your edit: another OneNote add-in (OneMore) records that a write while your selection spans an equation can corrupt the equation. This server hasn't tested it; finish, or click away from the page, before asking Claude to change it.
- **A write can't always tell whether it happened.** If OneNote times out, disconnects or crashes during a write, the result says `outcomeUnknown`, and Claude is told to re-read the page before doing anything else. The server never retries a write by itself.
- **OneNote's temporary copies of attachments and recordings.** When a page with an attachment or recording is read, OneNote can leave a new copy of the file each time in `%TEMP%` (`{GUID}.bin`), and never deletes it; that's OneNote's behaviour. A delete's journal entry keeps its own copy of the page's attachments and recordings (see [Recovery journal](#recovery-journal)), so those come back whatever OneNote did with its copies since. For any other entry (an edit's, an entry the journal couldn't keep a file in, or one saved before the journal kept copies), `restore_from_journal` depends on OneNote's copies: such an attachment or recording comes back only while its copy is still directly in `%TEMP%`. OneNote sometimes keeps the copy in its own cache folder (`%LOCALAPPDATA%\Microsoft\OneNote\16.0\cache`) instead, as it did after a restart; then `restore_from_journal` leaves that attachment or recording out and says so (`binaryMissing`). It never sends OneNote a file from the cache folder.
- **Files on password-protected pages.** Reading a page that holds an attachment or a recording, in a password-protected section or one under an export, opened-copies or backups folder, can make OneNote leave an unencrypted copy of the file on this PC. One was seen for an attachment, in a subfolder of `%TEMP%` (`OneNote\16.0\Exported\{GUID}\DNT\{GUID}.bin`), and it was still there 10 minutes after the section was locked (one test). A recording's copy was named in the same place in a later test (its content wasn't checked). The server can't remove it. `get_page_content` tells you with a `fileCopyMayRemain` warning; searches and writes, which can read such a page too, don't. `restore_from_journal` also decrypts a protected page's kept attachments and recordings into temporary files in `%TEMP%` to send them to OneNote, and deletes them after it has re-read the new page; if one can't be deleted, its result carries `fileCopyMayRemain` too, and a restore that fails says so in its error message. You can delete OneNote's temporary copies yourself (Claude is told not to), but a wide clean-up of `%TEMP%` can lose the copies `restore_from_journal` needs to bring back attachments and recordings the journal didn't keep itself. Recordings can't be password-protected anyway: Microsoft says OneNote keeps them as separate files without a password ([Protect your notes with a password](https://support.microsoft.com/en-us/onenote/onenote-help-and-learning/protect-your-notes-with-a-password)).

## Grants

Claude can't give itself access. There are three kinds of grant, and only you can give them:

- A **write grant** for a notebook lets the write tools change it, until you revoke it.
- A **permanent-delete grant** for a notebook you've granted writes to lets Claude delete in it permanently without a dialog for each delete, until you revoke it.
- A **read grant** for one password-protected section lets Claude read that section's content, for as long as you choose.

No tool can create a grant. `list_grants` shows them all, and the plugin blocks Claude from running the grant command or editing `settings.json`, where they're saved (see the Limits above).

### Write grants

- **In Claude Code**, the first write to a notebook you haven't granted raises a dialog that names the notebook and its path. Click Allow to grant writes to it until you revoke them; nothing is typed. Declining, cancelling, or a client that can't show dialogs grants nothing, and the write fails with `WriteNotGranted`. Time spent on the dialog doesn't count against the write's deadline.
- **In a terminal**, with any client: `OneNoteMcp grant --write "Notebook name"`. It matches the notebook's displayed name, shows the match and its path, and grants only when you type `yes`. It refuses to run without an interactive terminal, so a program can't run it for you. Either way the grant is keyed by the notebook's path and saved in `settings.json` (`notebooks`), and `list_grants` shows it (kind `writeNotebook`).
- **A new notebook on this PC** made with `create_notebook` gets its write grant automatically, because you chose its place in the dialog. One made in your OneDrive doesn't: the first write to it raises the dialog above. A place in OneDrive that already has a saved write grant (say, of a notebook you deleted) is refused, until you remove that grant with `grant --revoke --write`.
- **In the Claude desktop app's chat**, which has no dialogs, the first write to a notebook you haven't granted fails with `WriteNotGranted` and a `permissionRequestId`. Claude then calls `request_permission`, and a permission form should appear in the chat with the same words as the dialog and Allow and Deny. Allow saves the write grant (`list_grants` shows it with `prompt: form`), and the form puts one line in the chat's message box, "Permission form: you allowed the write Claude asked for. Claude will retry.", which names no notebook. Press Enter to send it, and Claude retries. The app shows a "Use caution" note above the box; the line only reports your answer. Deny refuses that write; a later retry asks again. The form fetches the request's words with `get_permission_request` and sends your answer with `answer_permission`; both are the form's alone, offered only on the form's own connection, never to Claude, and they refuse a request made on the same connection. If Claude asked for the form and it hasn't appeared within 30 seconds, the next retry's `userAction` also gives the terminal command, and the same request stays answerable, so a late form still works; a request lasts 10 minutes.
- **The other asks in the desktop chat** use the same form, so you go to a terminal only if the form doesn't appear:
  - **A permanent delete** (in a notebook without a permanent-delete grant) shows the dialog's words; **Delete for good** confirms this one delete, **Cancel** keeps it. Nothing is typed.
  - **Files or links on a page** (new file paths, new links to files or network shares) lists each one; **Allow** or **Deny**.
  - **A new notebook** offers the folder box (prefilled as in the dialog) and your OneDrive folders; **Create here** or **Cancel**. A local folder you choose there gets the automatic write grant, as in the dialog.
  - **Removing a permission**: ask Claude to remove a grant; it calls `request_permission` with `kind: revoke` and the grant from `list_grants`, and the form asks **Remove** or **Keep it**. Remove does what `OneNoteMcp grant --revoke` does; removing a protected-section read grant also ends a "for 5 minutes" answer from the form. On a `settings.json` that is invalid (two grants with the same key included) or written by a newer version, `request_permission` refuses (and so does the form, if the file goes bad after Claude asked); the terminal command stays the way out.
  - Each Allow for a delete, files or a folder counts for the one call Claude retries, within 5 minutes; a second retry asks again. If the object, the files or the OneDrive folders changed meanwhile, the form asks again.
- **Revoke a write grant** with `OneNoteMcp grant --revoke --write "Notebook name"`; it revokes the notebook's permanent-delete grant too. The next write to that notebook asks again. If `settings.json` is invalid because two grants have the same key, the matching `--revoke` still runs and removes them all.
- A grant follows the notebook's path. Closing and reopening the notebook, or renaming it in OneNote, keeps it; moving or renaming its folder, or its OneDrive item, changes the path, and `list_grants` then shows the grant as `notebookNotOpen` until you grant the new location.
- **In a password-protected section**, the write grant is enough to write, and it never lets Claude read the section. Without your read grant for the section, Claude can only add new content there (and can't set or change a page's title), since it can't see what it would change, and `delete_page_content` and a page's permanent delete are refused until you grant a read. Such a write is usually sent with no basis (`noBasis`), so nothing is compared; at most it gets a date check. The date, when given, can miss an edit not made in OneNote's window, such as another program's write to a page that isn't open in OneNote (an edit on another device isn't measured), so Claude may add to a page changed a moment ago. Such a write is not meant to replace anything you wrote.

### Permanent-delete grants

`permanently_delete_object` skips OneNote's recycle bin, so besides the notebook's write grant it needs your say-so for each delete:

- **In Claude Code**, each permanent delete raises a one-click dialog that names what will go and where, and says the recovery journal keeps a copy for 30 days; nothing is typed. Accepting confirms this one delete only: nothing is stored, so the next permanent delete asks again, and Claude can never turn a confirmation into a lasting permission. Declining, cancelling, or a client that can't show dialogs deletes nothing, and the call fails with `PermanentDeleteNotGranted`.
- **To skip the dialog in one notebook**, run `OneNoteMcp grant --permanent-delete "Notebook name"` in a terminal. It needs the notebook's write grant (it refuses a notebook without one), matches the notebook like `--write`, and grants only when you type `yes`; it refuses to run without an interactive terminal. There is no dialog that grants it. It's saved with the notebook's write grant in `settings.json` (`notebooks`), and `list_grants` shows it as its own row (kind `permanentDeleteNotebook`).
- **Revoke** it alone with `OneNoteMcp grant --revoke --permanent-delete "Notebook name"`; the write grant stays. Revoking the write grant with `grant --revoke --write` revokes this one too.
- Without the notebook's write grant, no permanent delete runs, whatever you confirm.

### Read grants for password-protected sections

A section with a password stays private even after you unlock it in OneNote. Claude sees that it exists, but its pages are left out of hierarchy listings and searches (`meta.withheld` names the section by ID, or, in a result too large to hold that list, the stored list `meta.withheldResultId` names does, and one `readNotGranted` warning counts such sections), and reading inside it fails with `ReadNotGranted`, until you grant a read of that one section:

- **In Claude Code**, reading one of its pages raises a dialog. Pick from one list and allow it, with nothing to type: **this section, for 5 minutes** (the default), **1 hour**, **8 hours**, **24 hours**, **7 days** or **until I revoke it**. For any other number of hours (1 to 168), use the terminal command below. Declining, or a client that can't show dialogs, grants nothing.
- **In the Claude desktop app's chat**, the read fails with `ReadNotGranted` and a `permissionRequestId`, and the permission form offers the same choices (see [Write grants](#write-grants)). **This section, for 5 minutes** from the form is held in `approvals.json` for the chat's server alone; longer choices are saved in `settings.json` like the dialog's.
- **In a terminal**, with any client: `OneNoteMcp grant --read-section "Section name"`. It lists the matches if several open sections share the name, and offers hours or until revoked. It refuses to run without an interactive terminal, so a program can't run it for you.
- **Revoke** with `OneNoteMcp grant --revoke --read-section "Section name"`. `list_grants` shows what's stored.

**OneNote copies in an export folder, and anything under the backups or opened-copies folder, count as password-protected.** A loose `.one` or `.onepkg` file under one of your export folders (a `.one` export you opened in OneNote by double-clicking it), and any section or notebook under the journal's `backups` folder or the opened-copies folder (a backup you opened, or an opened package), is treated exactly as a password-protected one, whether or not it has a password: reading it needs your read grant, and the same writes are refused. A copy made outside OneNote can't say whether it was protected, so its location decides. A `.one` counts as loose unless a `.onetoc2` file sits in its folder or a folder above it, up to the export folder (one above the export folder doesn't count); a real notebook in an export folder is never affected, section groups included, so you can keep notebooks there. A copy you move or rename out of the export folders, or a `.onetoc2` file put beside it, stops counting: that's an accepted gap, as for any copy you make yourself. While `settings.json` is unreadable, the folders from its last good read keep counting (at startup, only the default export folder and the backups folder). Journal entries made before this rule for such sections stay as they were written until they expire; restoring one into a section that no longer counts as protected is refused. If such a folder is inside OneDrive, OneNote may later report a copy by a OneDrive web address; it counts as protected unless its local file is found inside a notebook there. An `exportRoots` entry that is your OneDrive folder, or one folder below it, is too broad to tell copies from your own cloud notebooks: reads warn `settingsInvalid` and writes are disabled until you change it.

Without a grant, Claude can still list a protected section's pages by ID and last-modified date with `list_protected_pages` (nothing while it is locked): that tells it how many pages there are and when each last changed, never a title or content. A grant is for one section, keyed by its file path: renaming or moving the section means granting again. OneNote won't move a page from a password-protected section to its recycle bin (deleting one is permanent), but pages deleted before a section was protected stay readable there. **This section, for 5 minutes** lets Claude read the whole section (pages, listings and searches) for that long, then asks again. It's held in memory by that one server process, never saved, can't be revoked, and `list_grants` shows it while it lasts; the minutes are `readGrants.onceMinutes` in `settings.json` (1 to 60, default 5). A grant for hours or until revoked that can't be saved (because `settings.json` is invalid) works the same way, with a `grantNotSaved` warning. Pages of protected sections are never kept in the search cache, even under a grant. Saved grants live in `settings.json` (`protectedSections`). A large result read under a grant for hours or until revoked can be paged with `read_result` only while that grant lasts. One read under the 5-minute grant stays pageable for the stored result's life, `results.ttlMinutes` after the original call (default 30), even after the window ends; `read_result` never asks.

**OneNote's own switch for add-ins.** OneNote has an option, "Enable add-in programs to access password protected sections when they are unlocked" (File > Options > Advanced > Passwords). While it is off, OneNote keeps password-protected sections from every add-in, this server included: a section you've unlocked still looks locked (`locked="true"`, with no pages), its reads fail with `SectionLocked`, and listings carry a `sectionLocked` warning. Both name the option. So leaving it off is a way to keep protected sections away from every add-in, this server included, whatever you grant. With it on, your read grant for the section is still needed.

### Where `OneNoteMcp` is

A plugin or desktop app install doesn't put the exe on your PATH. The plugin's copy sits in its install folder, `%USERPROFILE%\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp\<version>\OneNoteMcp.exe` (the newest `<version>` folder). Run it by its full path, in quotes, and in PowerShell with `&` in front: `& "$env:USERPROFILE\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp\<version>\OneNoteMcp.exe" grant --read-section "Section name"`. The Claude desktop app's extension keeps it at `%APPDATA%\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote-com-mcp\server\OneNoteMcp.exe`: `& "$env:APPDATA\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote-com-mcp\server\OneNoteMcp.exe" grant --read-section "Section name"`. When a read or write is refused, the error's `userAction` names the exact path of the exe that's running.

## Recovery journal

Before every write that changes or deletes something, the server saves what it is about to change to a local journal: one compressed file per entry, written before the change is made. If it can't be saved, the write doesn't run (`JournalFailed`). The write's result carries the entry's ID (`meta.journalEntryId`). What each write saves:

- `update_page_content`, `delete_page_content`, and a page's `delete_hierarchy_object` or `permanently_delete_object`: the whole page, its XML and the images it has on this PC.
- A page's `delete_hierarchy_object` or `permanently_delete_object` (a section's permanent delete's pages included), and a `delete_page_content` whose block holds an attachment or recording, also keep a copy of the page's attachments and recordings, read from where OneNote's own read of the page names them: directly in `%TEMP%`, in its `OneNote\16.0\Exported\{GUID}\DNT` subfolder (seen for a password-protected page), or in OneNote's default cache folder. `update_page_content` never copies them. The limits are 50 MB per file, 200 MB per entry and 500 MB for all the copies together, and a copy is never made if it would leave less than 1 GB free on the journal's drive. A file over a limit, or one that can't be read, is left out and the delete still goes through: the result's `filesNotKept` warning counts them by kind and reason. Copies never push out an entry.
- `rename_hierarchy_object` and `reorder_hierarchy_children`: the layout of the node or of the parent whose children move (names, IDs and order), not page content.
- `move_hierarchy_object`: the layout of both places, where it was and where it goes. `merge_sections`: the destination's. `restore_from_recycle_bin`: where it goes. `set_page_level`, and `create_page` with `parentPageId`: the section's.
- A section's or section group's `delete_hierarchy_object`: its layout. Its pages stay in OneNote's recycle bin.
- A section's `permanently_delete_object`: each of its pages, one entry each (`meta.pageEntryIds`), then a OneNote [backup](#backups) of the whole section with its own entry. An empty section group's: a record of it.
- `create_page` (without `parentPageId`), `create_section`, `create_section_group`, `create_notebook` and `restore_from_journal` only add, so they save nothing; `publish` and `open_package` change nothing in your notebooks.

- **Undo.** To undo an edit it just made, Claude writes the old content back as a normal edit, so the page stays put and nothing is duplicated.
- **Restore.** For anything else (an earlier change, a delete, or when you want the old version as a copy), `restore_from_journal` brings the page back as it was before that write, as a **new** page. It never overwrites or merges: the edited page stays as it is, and you delete whichever copy you don't want in OneNote. The new page goes into the page's own section if that still exists, else into the section at the same group and name path in that notebook, else into a section named `Recovered` that it creates in the notebook, and the result says so. The notebook must be open in OneNote, at the same location, and needs your write grant.
- **What it can't restore.** `restore_from_journal` restores pages only. A rename's or reorder's entry, a section's or section group's entry from `delete_hierarchy_object`, a move's, merge's, recycle-bin restore's, `set_page_level`'s or subpage `create_page`'s layout entry, and a section backup return `NotSupported`, saying where the object or file is: rename, reorder, move or set the level back to undo those, delete a merge's copies, and restore a deleted section with `restore_from_recycle_bin` or from OneNote's recycle bin (a deleted section group's sections are there one by one).
- **What doesn't come back.** Images that weren't on this PC when the page was saved, such as cloud images OneNote hadn't downloaded. Attachments and recordings the entry kept a copy of come back from that copy: the server writes it to a new file in the temp folder, sends OneNote that file alone, and deletes it after re-reading the new page (or, if the restore timed out, once OneNote's call has ended). Others come back only while OneNote's temporary copy of them still exists directly in the temp folder (see the Limits above). The result counts what's missing (`binaryMissing`), including any image, attachment or recording that was sent but wasn't on the new page when it was re-read. Ink isn't checked this way.
- **Finding an entry.** Claude restores by the ID the write returned. If that ID is lost, for example in a new session, `list_journal` finds it by the page's or section's ID, or by time. It shows no page content, and a title only when the entry's section is found unprotected in an open notebook right then (so none while OneNote isn't running). It shows Claude which places were changed and when, in open and closed notebooks alike.
- **Password-protected sections in that list.** Entries of a section that had a password when they were saved, or has one now, are listed, without titles, only while you've granted a read of that section. Otherwise they're never listed, and Claude isn't told that any were left out. When the password can't be checked, because OneNote or the notebook is closed or the section was renamed, an entry saved before the section had one is listed, untitled: its IDs, kind and time, never its title or content. A page you move into a protected section keeps its older entries, with titles. A grant follows the section's path: one given after the section was renamed, moved or deleted doesn't list its earlier entries, and a new section at the old path takes over the old grant, and with it the listing.
- **Limits of that list.** It covers only the folder `journal.path` names now, newest first. After 20 seconds of reading the folder and its files it stops and returns what it found, with the time to go on from when there is one; if the file names alone take that long, it fails (`JournalFailed`). The OneNote read before that has its own timeout, and a journal folder on a network share that has stopped answering can hold it longer than the 20 seconds. Entry files that are damaged, written by a newer version, in use, links, or too slow to read (over 5 seconds) aren't listed, and nothing says so, since such a file may belong to a protected section. One that was in use may appear on a retry.
- **Where.** `%USERPROFILE%\.onenote-mcp\journal`, or the folder `journal.path` names in `settings.json` (a full path). Entries are named like `20261107T101112123-<pid>-<guid>.json.gz`. An entry's copies of attachments and recordings are in its `files` folder, named after the entry with the file's number on the page (`files\20261107T101112123-<pid>-<guid>.0.bin`).
- **How long.** Each server prunes the journal when it starts and then daily: entries older than `journal.retentionDays` (default 30) go, then the oldest go while the journal is bigger than `journal.maxSizeMB` (default 2048, that is 2 GB), but never the newest entry. An entry's copies of attachments and recordings go with it, but don't count toward `journal.maxSizeMB` (they have their own 500 MB); a copy left without an entry goes once it's older than `journal.retentionDays`. Both take whole numbers above 0. A value that isn't valid makes the whole `settings.json` invalid: writes then fail with `SettingsInvalid`, and pruning waits, until you fix it.

  ```json
  {
    "schemaVersion": 1,
    "journal": { "path": "D:\\OneNoteMcp\\journal", "retentionDays": 14, "maxSizeMB": 1024 }
  }
  ```

- **Password-protected sections.** An entry for a page in a protected section has its title and content encrypted with Windows DPAPI for your Windows account, and so are its copies of attachments and recordings. That keeps it from other accounts, from a copy of the disk and from a backup. It doesn't keep it from programs running as you: any of them can decrypt the entry for its 30 days, whereas OneNote locks the section again on its own timer. Such a page is restored only into that same section, while it is still password-protected (and unlocked).
- **Removing it.** The journal holds **copies of your note content**. `OneNoteMcp uninstall --purge` removes it, backups and copies of attachments and recordings included (see [Uninstall](#uninstall)).

### Backups

Before `permanently_delete_object` deletes a section, OneNote publishes a copy of it as a plain `.one` section file into a `backups` folder inside the journal folder, named after its journal entry (`backups\20261107T101112123-<pid>-<guid>.one`). The delete runs only once that file is complete; if it can't be made, nothing is deleted (`BackupFailed`). OneNote won't publish a section with no pages, so an empty section can't be deleted permanently: delete it to the recycle bin instead.

- **How long.** A backup belongs to its entry: it counts toward `journal.maxSizeMB` with it and is pruned with it, so it's kept for 30 days by default (`journal.retentionDays`). A backup left without an entry, by a delete that failed after the backup or by a crash, goes once it's older than that.
- **Where.** On this PC, outside OneDrive, unless you move the journal there with `journal.path`.
- **Not encrypted.** It's a plain section file that any program running as you can read, which is one reason password-protected sections can't be deleted permanently.
- **Restoring.** `restore_from_journal` can't restore a backup. The section's pages come back one by one, as new pages, from their own entries (`meta.pageEntryIds`). To get at the section itself, copy the backup out of the journal folder, or ask Claude to (the plugin allows that one copy, to a new file, or into an existing folder, on a local drive), and open the copy in OneNote (File > Open); whether that brings the section back as it was hasn't been tested. Never open the backup where it is: pruning and `uninstall --purge` delete it, with any edits made in it.

## Exports and opened packages

### Export folders

`publish` writes files only under your export folders: the `exportRoots` list in `settings.json`, by default `Documents\OneNote Exports`, created on first use. A file name Claude gives lands under the first one; a full path must be inside one of them. Nothing is ever overwritten: an existing file is refused (`FileExists`, whose message names the file's full path), and Claude asks you for another name.

**Paths with `~` or variables.** A path that starts with `~` or holds an environment variable (`%USERPROFILE%`, `$env:USERPROFILE`, `${env:USERPROFILE}`, `$HOME`) is refused in every tool that takes a file path; the server never expands or guesses it, and Claude asks you which folder you meant, offering the full paths of your Downloads, Desktop and Documents folders.

**Adding a folder from the chat.** When you ask for an export in another folder that already exists ("save it in my Downloads folder"), you're asked first: "Allow exports to your Downloads folder?", with the folder's full path. In Claude Code it's a dialog; in the Claude desktop app's chat it's the permission form. Allow adds the folder to the end of `exportRoots` (so the first one doesn't change) and records it in `exportRootsAdded` in `settings.json`; the export then goes ahead, and later exports there ask nothing. The question says so when the folder syncs to OneDrive (files saved there are uploaded) or is on a removable drive. Deny exports nothing. Some folders are never offered, and the export is refused (`ExportPathNotAllowed`) with the reason: the top of a drive, Windows and program folders, your profile folder itself and its application-data folders, other users' profiles and the shared ones such as Public, OneNoteMcp's own folders, your OneDrive folder and the folders directly in it (such as OneDrive\Documents: pick a folder inside it), a notebook's folder or a folder inside one, a folder named with a short (8.3) name, a network folder, and one that doesn't exist yet. To remove a folder you added this way, ask Claude in the desktop app's chat (it calls `request_permission` with `kind: revoke` and `grantKind: exportFolder`; `list_grants` lists these folders), or take it out of `exportRoots` yourself. Files already saved there stay, and a OneNote copy there (a `.one` export) still counts as password-protected. If you never wrote `exportRoots` yourself, the first folder you add this way sets `exportRootsIncludeDefault`, so the default folder stays first. Older OneNoteMcp versions ignore both; they see only the folders in `exportRoots`.

- **Changing them.** Only you can: edit `settings.json` yourself (Claude never edits it), with full local paths:

  ```json
  {
    "schemaVersion": 1,
    "exportRoots": ["D:\\Exports\\OneNote", "C:\\Users\\me\\Documents\\OneNote Exports"]
  }
  ```

- **Notebooks in them are fine.** Only loose OneNote copies (`.one`, `.onepkg`) in an export folder count as password-protected (see [Grants](#read-grants-for-password-protected-sections)); a notebook there is never affected. A `.one` or `.onepkg` export into a notebook's own folder, or a folder inside one, is refused, since it would join that notebook.
- **OneDrive.** On many PCs `Documents` is synced to OneDrive, so the default export folder is too, and exports land in OneDrive. That's fine for files. OneNote may report a notebook in such a folder by its OneDrive web address; those addresses count as under the export folder too. An export folder that is your OneDrive folder itself, or one folder below it, is too broad to tell apart from your own cloud notebooks: it still protects, but reads warn `settingsInvalid` and writes are turned off until you change it.
- **Exports of protected content aren't encrypted.** A page or section export of a password-protected section needs your read grant for it, and the file is plain: PDF, Word and the rest by nature, and `.one` because OneNote writes it in the clear. Claude tells you (`exportNotEncrypted`). A notebook package (`.onepkg`) keeps protected sections encrypted, so it needs no read grant.
- **A notebook needs a section to be packaged.** A notebook with no section outside its recycle bin is refused before OneNote is asked, because OneNote would open a dialog that blocks it until you close it. An empty section is enough.

### Opened packages

`open_package` unpacks a `.onepkg` into a new folder named after the package with the date and time, in `%USERPROFILE%\.onenote-mcp\opened`, and opens it in OneNote as a separate notebook beside the original. Copies an older version left in `%LOCALAPPDATA%\OneNoteMcp\opened` are still protected and cleaned up the same way.

- **Never in OneDrive.** A copy unpacked inside a OneDrive folder is converted into an online notebook by OneDrive's sync client while OneNote has it open, and OneNote then closes, so any destination in OneDrive is refused. If your profile folder is itself in OneDrive, `open_package` can't be used on that PC; open the package in OneNote (File > Open) instead, which uploads it properly.
- **Protected, read-only to Claude.** Every section of the copy counts as password-protected, so reading it needs your read grant, and Claude has no write grant to it.
- **Closing it.** Close the copy when you're done: in OneNote, or ask Claude to close it (`close_notebook`, see [Opening, closing and syncing notebooks](#opening-closing-and-syncing-notebooks)).
- **Cleanup.** When the server starts while OneNote is running, it deletes a copy's folder once the copy is closed and nothing in it has changed for more than 7 days. It only touches folders it made (they hold a `.onenote-mcp-opened` file). `OneNoteMcp uninstall --purge` deletes the copies too, skipping any still open (see [Uninstall](#uninstall)).

## Opening, closing and syncing notebooks

Claude can close a notebook, open a local one again, and ask OneNote to sync, each only when you ask. None needs a grant or changes your notes.

- **Closing** (`close_notebook`). Claude first asks OneNote to sync the notebook and waits about 10 seconds, so an edit it just made isn't lost, then closes it; it never forces a close. If OneNote refuses, let the notebook finish syncing and try again, or close it in OneNote. The notebook leaves OneNote's list, and if OneNote was showing it, its view may go blank. Every ID in the notebook changes when it's opened again, so Claude reads it afresh then, and OneNote may reset its colour. Your read and write grants for it are kept: they follow its path.
- **Reopening a notebook on this PC.** Ask Claude to open it again (`open_notebook`, with the folder the close reported), or open it in OneNote yourself: File > Open > Browse, then the notebook's folder. `open_notebook` never creates a notebook, and refuses web addresses, network and OneDrive folders, and folders that don't hold one. Its sections may take a few seconds to list, and OneNote's own notebook list may show it about a minute late.
- **Reopening a notebook stored online** (OneDrive or SharePoint). Open it in OneNote yourself, under the account that stores it (File > Open); Claude doesn't open a notebook by its web address. If it comes back with its sections "not available yet", or a bar saying it isn't syncing, close it and open it again in OneNote: that cleared it the one time it was seen.
- **Syncing** (`sync_hierarchy`). Claude asks OneNote to sync a notebook, section group, section or page. OneNote only accepts the request: it doesn't say when or whether the sync finishes, so Claude tells you it was requested, not done. File > Info > View Sync Status in OneNote shows how it went.

## Install

Only preview builds (`0.x` prereleases) exist so far.

### Claude Code plugin

```text
/plugin marketplace add sentienceAdjacent/plugins
/plugin install onenote-com-mcp@sentienceadjacent
```

If you added `sentienceAdjacent/onenote-mcp` as a marketplace before, first run `/plugin uninstall onenote-mcp@onenote-mcp` and `/plugin marketplace remove onenote-mcp`. If you have the plugin under its earlier name, `onenote`, see [Moving from `onenote`](#moving-from-onenote) first.

This installs the MCP server and fetches the matching pre-built `OneNoteMcp.exe` from GitHub Releases, pinned by SHA-256. No .NET SDK is needed. Updates come from `/plugin marketplace update sentienceadjacent`. The catalog lives in [sentienceAdjacent/plugins](https://github.com/sentienceAdjacent/plugins), and its tools appear as `mcp__plugin_onenote-com-mcp_desktop__*`. The same marketplace lists `onenote-com-mcp-guide`, the guide alone for the Claude desktop app's chat: don't install it in Claude Code, where the plugin already carries the guide.

### Claude desktop app

The Claude desktop app installs the server as an extension, `onenote-com-mcp.mcpb`, attached to newer releases (older ones don't have it). It holds the same `OneNoteMcp.exe` as the release.

1. **Download** `onenote-com-mcp.mcpb` and `onenote-com-mcp.mcpb.sha256` from the newest release on the [releases page](https://github.com/sentienceAdjacent/onenote-mcp/releases). Previews are listed as prereleases.
2. **Check the hash**, in PowerShell in the download folder. This prints `True`:

   ```powershell
   (Get-FileHash onenote-com-mcp.mcpb -Algorithm SHA256).Hash -eq (Get-Content onenote-com-mcp.mcpb.sha256).Split(' ')[0]
   ```

3. **Install** it in the app: open **Settings > Desktop app > Extensions** and drag `onenote-com-mcp.mcpb` onto the page ("Drag .MCPB or .DXT files here to install"). Double-clicking the file doesn't work: Windows doesn't open `.mcpb` files with the app.
4. **Confirm.** The install page shows "OneNote MCP". The extension isn't signed, so the app warns: "Installing will grant this extension access to everything on your computer. Any developer information shown has not been verified by Anthropic. Ensure you trust the source of this extension before installation." Install it if you trust this repository, then quit the app fully and start it again.

   To update, drag the newer `onenote-com-mcp.mcpb` onto the same page: it replaces the installed one (measured 2026-12-10, 1.0.0 to 1.1.0).

Its **Configure** page has the "Keep colours on a dark page background" switch (on unless you turn it off; see [How it works](#how-it-works)). For this extension the switch is the setting: `keepColoursInDarkMode` in `settings.json` is ignored. The same page lists the tools under "Tool permissions", where the app may ask you to approve each call; that is the app's own check. Writing to a notebook also needs your write grant, which the [permission form](#write-grants) asks for in the chat.

The desktop app's chat doesn't load the Claude Code plugin's `guide` skill or the one the server serves (see [Other MCP clients](#other-mcp-clients)). It gets the guide from its own small plugin, `onenote-com-mcp-guide`:

1. In the app, open **Customize > Plugins**, choose **Add > Add marketplace** and enter `sentienceAdjacent/plugins`.
2. Add the **onenote-com-mcp-guide** plugin from that marketplace.
3. Updating it: open **Customize > Plugins**, open **OneNote MCP guide** and choose **Update** when it shows (measured 2026-12-10).

If the app says that 1 plugin was skipped, that is expected: the marketplace also lists `onenote-com-mcp`, the Claude Code plugin, which comes as a zip the desktop app doesn't install. The guide still installs, and the tools come from the extension above.

Which install gives the tools where (measured 2026-12-08):

| Where you chat | The `.mcpb` extension | A plugin that carries the server, added in the desktop app (tried with a test plugin) |
|---|---|---|
| Claude Code | not used (install the Claude Code plugin) | yes |
| The desktop app's Code mode | yes | yes |
| A chat inside a Project | not checked | yes |
| A plain chat | yes | no: its skills load, but not its tools |
| Cowork | not checked | no: its skills load, but not its tools |

So in the desktop app, the `.mcpb` is all you need for the tools; the guide plugin adds the guide. The `onenote-com-mcp` plugin itself is a zip, which the desktop app skips. If you uploaded `onenote-com-mcp-guide.zip` under Customize > Skills before, remove that skill, so the guide doesn't show twice. Claude Code users skip all this: their plugin carries the guide. Releases still carry `onenote-com-mcp-guide.zip`, the same guide as a skill to upload, for other clients that take skill uploads.

### Moving from `onenote`

Earlier releases named the plugin and the desktop extension `onenote`. Both are now `onenote-com-mcp`, so the new one installs beside the old one rather than replacing it. Remove the old one first, but don't run `uninstall --purge`: your grants, settings and recovery journal aren't tied to the name, and the new install keeps using them.

- **Claude Code plugin:** run `/plugin uninstall onenote@sentienceadjacent`, then `/plugin marketplace update sentienceadjacent` and `/plugin install onenote-com-mcp@sentienceadjacent`, and restart Claude Code.
- **Claude desktop app:** remove the old "OneNote MCP" extension in **Settings > Desktop app > Extensions**, then install `onenote-com-mcp.mcpb` as above.

Some settings belong to Claude, not to the server, and start over: the plugin's "Keep colours on a dark page background" option is cleared, so `keepColoursInDarkMode` in `settings.json` applies again (on unless you turned it off there), the extension's **Configure** switch goes back to on, and tool-permission rules you wrote for the old tool names need writing again for `mcp__plugin_onenote-com-mcp_desktop__*`. The permanent-delete tool is now `permanently_delete_object`.

### Your own marketplace

To pin a version yourself, for example in a team marketplace, add an `archive` entry that points at a release zip and the hash from its `.sha256` asset:

```json
{
  "name": "onenote-com-mcp",
  "source": {
    "source": "archive",
    "url": "https://github.com/sentienceAdjacent/onenote-mcp/releases/download/v<ver>/onenote-com-mcp-<ver>-win-x64.zip",
    "sha256": "<the hex hash from onenote-com-mcp-<ver>-win-x64.zip.sha256>"
  }
}
```

Use a release whose zip is named `onenote-com-mcp-<ver>-win-x64.zip`: earlier zips hold a plugin named `onenote` (or, before `0.4.0-rc.4`, `onenote-mcp`), which wouldn't match the entry's name. You can also host the zip internally and point `url` at your copy: keep the same bytes, so the hash still matches.

### Other MCP clients

1. Download `OneNoteMcp.exe`, and its `.sha256` to check it, from the [releases page](https://github.com/sentienceAdjacent/onenote-mcp/releases). Previews are listed as prereleases. Put it in a folder of your choice.
2. Add it to your client's MCP config as a stdio server. For Claude Desktop, use `%APPDATA%\Claude\claude_desktop_config.json`:

   ```json
   {
     "mcpServers": {
       "onenote": { "command": "C:\\path\\to\\OneNoteMcp.exe" }
     }
   }
   ```

3. Restart the client.

Without the plugin, the server serves the plugin's guide itself, as an MCP skill named `guide` with bare tool names (Skills over MCP, in beta: Claude Code's `/skills` listed such a skill in our spike, while the Claude desktop app's chat loads neither it nor the server's short `instructions`), and the plugin turns this off with `ONENOTE_MCP_PLUGIN=1`, so the guide never shows twice.

Each tool tells Claude Code it may return up to 500,000 characters (`_meta["anthropic/maxResultSizeChars"]`), so results up to the inline limit reach the model whole. Other clients don't know that key, and may cut a result short or save it to a file well below 100,000 characters. For them, lower the inline limit in `%USERPROFILE%\.onenote-mcp\settings.json` to what the client shows whole, so larger results come back as an index instead:

```json
{
  "schemaVersion": 1,
  "results": { "inlineMaxChars": 20000 }
}
```

`results` takes whole numbers: `inlineMaxChars` 20,000 to 380,000 (default 100,000), `ttlMinutes` 1 to 1,440 (default 30; how long a stored result lives after its last read), and `maxStoreMB` 16 to 4,096 (default 256; past it, the least recently read results are dropped). A value out of range makes the whole file invalid, and the server then uses the defaults.

`search.cacheMaxMB` (0 to 1,024, default 64) caps the estimated size of what `find_pages` remembers between searches: each page's text and ID counted as UTF-16, plus a small fixed overhead per page; past it, the least recently used pages are dropped. `0` turns the cache off, so every search reads every candidate page again:

```json
{
  "schemaVersion": 1,
  "search": { "cacheMaxMB": 0 }
}
```

`readGrants.onceMinutes` (1 to 60, default 5) is how long the grant dialog's **this section, for N minutes** choice lasts:

```json
{
  "schemaVersion": 1,
  "readGrants": { "onceMinutes": 10 }
}
```

`search.fillCacheAtStart` (`true` or `false`, default `true`) fills that cache in the background when the server starts, so the first search doesn't have to read every page. It starts once Claude has connected, reads the most recently changed pages first, a few at a time (up to 5, or about 200 ms' worth), waits while any tool call of that server process runs, stops before the cache would pass `search.cacheMaxMB`, never reads pages in password-protected sections, and doesn't run when OneNote isn't open. To turn it off:

```json
{
  "schemaVersion": 1,
  "search": { "fillCacheAtStart": false }
}
```

As with `results` and `search`, a value out of range makes the whole file invalid: the server then uses the defaults, and your saved read grants count as absent until you fix it.

### From source

You need the .NET 10 SDK.

```powershell
git clone https://github.com/sentienceAdjacent/onenote-mcp
cd onenote-mcp
dotnet publish src/OneNoteMcp.Server -c Release -r win-x64 -o publish
```

Then point your client at `publish\OneNoteMcp.exe`, as in the previous section. In Claude Code without the plugin: `claude mcp add --scope user onenote -- "C:\path\to\onenote-mcp\publish\OneNoteMcp.exe"`.

### Uninstall

Removing the plugin, the desktop app extension or the exe leaves OneNoteMcp's own files behind: `settings.json`, with your read and write grants, the logs, and the recovery journal with its section backups, which hold **copies of your note content**. `OneNoteMcp uninstall --purge` removes them, so run it *before* you remove the exe:

1. **Quit** every Claude Code session, and any other client, that uses OneNoteMcp, so no server holds its log file open. For the Claude desktop app, first switch the extension off in **Settings > Desktop app > Extensions**, then quit the app fully, so it doesn't start the server again.
2. **Purge**, in a terminal, with the exe's full path. For the plugin (use the newest `<version>` folder):

   ```powershell
   & "$env:USERPROFILE\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp\<version>\OneNoteMcp.exe" uninstall --purge
   ```

   For the Claude desktop app's extension:

   ```powershell
   & "$env:APPDATA\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote-com-mcp\server\OneNoteMcp.exe" uninstall --purge
   ```

   It lists what it will remove and asks you to type `purge`. `--yes` skips the question, and is required where it can't ask, such as in a script. If another OneNoteMcp is still running, it warns first with that process's ID: quit it and run purge again. It removes `settings.json` only while no running server is writing it; if one is, it keeps that file, says so, and removes the rest.
3. **Remove the program.** For the plugin, from the same terminal: `claude plugin uninstall onenote-com-mcp@sentienceadjacent` (starting Claude Code first would start the server again, and with it a new log). For the Claude desktop app, start it and remove the extension in **Settings > Desktop app > Extensions**. For a manual or source install, delete the exe and its MCP config entry (`claude mcp remove --scope user onenote` in Claude Code).

What purge removes, and nothing else:

- `%USERPROFILE%\.onenote-mcp\settings.json` and the old `%APPDATA%\OneNoteMcp\settings.json`, and any `.settings.*.tmp` an interrupted save left beside it;
- the `onenote-mcp-*.log` files in `%USERPROFILE%\.onenote-mcp\logs` and the old `%LOCALAPPDATA%\OneNoteMcp\logs`;
- journal entries (files named like `20261107T101112123-<pid>-<guid>.json.gz`, and the same names with a leading `.` and a trailing `.tmp` that an interrupted write leaves) in the journal folder: `journal.path` from `settings.json`, or `%USERPROFILE%\.onenote-mcp\journal`, and the old `%LOCALAPPDATA%\OneNoteMcp\journal`. If `settings.json` can't be read, it uses that default and says so. It refuses a journal folder that is a drive or share root, your profile, `%APPDATA%` or `%LOCALAPPDATA%` themselves, Desktop, Documents, Windows or Program Files, or fewer than two folders below its root, and then removes nothing from it;
- section backups (files named like `20261107T101112123-<pid>-<guid>.one`) in that journal folder's `backups` folder, unless the journal folder was refused;
- copies of attachments and recordings (files named like `20261107T101112123-<pid>-<guid>.0.bin`, and the same names with a leading `.` and a trailing `.tmp`) in that journal folder's `files` folder, unless the journal folder was refused;
- pending-write records (files named like `20261107T101112123-<pid>-<guid>.pending`) in `%USERPROFILE%\.onenote-mcp\pending-writes` and the old `%LOCALAPPDATA%\OneNoteMcp\pending-writes`;
- the copies `open_package` made, in `%USERPROFILE%\.onenote-mcp\opened` and the old `%LOCALAPPDATA%\OneNoteMcp\opened`: each folder holding the `.onenote-mcp-opened` marker, with everything in it. It skips any copy OneNote still has open, and says which; close those in OneNote and run it again. To know what is open it asks OneNote, but only if OneNote is already running (it never starts it); if OneNote isn't running it can't tell, since OneNote reopens its notebooks when it starts, so it skips every copy and lists them. Start OneNote, close the copies, and run it again. A folder there without the marker is left alone;
- the page-background marker `dark-mode-switch.json` in `%USERPROFILE%\.onenote-mcp` and the old `%LOCALAPPDATA%\OneNoteMcp` (see [How it works](#how-it-works)). Purge first puts OneNote's page-background setting back if a server that has ended left it switched, then deletes the marker. If a running server owns the marker, or another write holds the lock, it keeps the marker, says so and exits with an error: close Claude Code and run it again;
- then each of those folders (`backups` and `files` before the journal folder, and the `pending-writes` and `opened` folders), and the `OneNoteMcp` folder above the logs and journal, but only once nothing else is left in it. It looks inside no other subfolder.

It prints every path it removed, kept or refused. It exits with 0 when done, 1 when something was refused or couldn't be removed (usually a log still in use: quit the client and run it again), and 2 on bad usage. It never removes `OneNoteMcp.exe`, the plugin's install folder or the extension's folder (that's step 3), and it never starts OneNote.

Large results are held in the server's memory only and vanish when it exits, so there are no result files to remove. Claude Code itself may save a large tool result to disk, under `~/.claude/projects/<project>/<session>/tool-results/`, when a result is bigger than it shows inline. Those files are Claude Code's, can hold note content, and neither uninstalling nor `--purge` removes them: delete them there if you need to.

## For agents installing this

Follow these steps in order, and stop to report to the user if any check fails. This section is complete on its own; the project is at https://github.com/sentienceAdjacent/onenote-mcp.

1. Confirm the OS is Windows. Check that `ONENOTE.EXE` exists (normally `C:\Program Files\Microsoft Office\root\Office16\ONENOTE.EXE`), and that OneNote is running in a window (`Get-Process ONENOTE | Where-Object MainWindowHandle -ne 0` returns it; minimised is fine).
2. Confirm the shell is **not** elevated: `([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrator')` must be `False`.
3. Install by one route. To download an asset (`onenote-com-mcp.mcpb`, `OneNoteMcp.exe`, or its `.sha256`) from the newest release, prereleases included, into a folder `$folder` the user chooses, run in PowerShell:

   ```powershell
   $release = (Invoke-RestMethod 'https://api.github.com/repos/sentienceAdjacent/onenote-mcp/releases?per_page=1')[0]
   foreach ($name in 'onenote-com-mcp.mcpb', 'onenote-com-mcp.mcpb.sha256') {   # or 'OneNoteMcp.exe', 'OneNoteMcp.exe.sha256'
       $asset = $release.assets | Where-Object name -eq $name
       if (-not $asset) { throw "Release $($release.tag_name) has no $name." }
       Invoke-WebRequest $asset.browser_download_url -OutFile (Join-Path $folder $name)
   }
   ```

   Then check the hash: `(Get-FileHash (Join-Path $folder '<file>') -Algorithm SHA256).Hash -eq (Get-Content (Join-Path $folder '<file>.sha256')).Split(' ')[0]` must print `True`.
   If the user already has the plugin or the desktop extension under its earlier name, `onenote`, remove that first and never purge it ([Moving from `onenote`](https://github.com/sentienceAdjacent/onenote-mcp#moving-from-onenote)): run `claude plugin uninstall onenote@sentienceadjacent`, or ask the user to remove the old "OneNote MCP" extension in **Settings > Desktop app > Extensions**. Otherwise both stay installed side by side.
   - **Claude Code plugin:** run `claude plugin marketplace add sentienceAdjacent/plugins` and then `claude plugin install onenote-com-mcp@sentienceadjacent` in a shell (the user can type `/plugin marketplace add sentienceAdjacent/plugins` and `/plugin install onenote-com-mcp@sentienceadjacent` in Claude Code instead). Ask the user to restart Claude Code so the tools load.
   - **Claude desktop app:** download and check `onenote-com-mcp.mcpb` and `onenote-com-mcp.mcpb.sha256` as above. You can't install it yourself: open the folder for the user (`explorer.exe $folder`) and ask them to open **Settings > Desktop app > Extensions** in the Claude desktop app, drag `onenote-com-mcp.mcpb` onto that page (double-clicking the file doesn't work), accept the warning that the extension isn't signed, and then quit the app fully and start it again. Then ask them to add the guide: **Customize > Plugins**, **Add > Add marketplace** `sentienceAdjacent/plugins`, add **onenote-com-mcp-guide**, and tell them a note that 1 plugin was skipped is expected. To update that plugin later, they open **Customize > Plugins**, open **OneNote MCP guide** and choose **Update** ([Claude desktop app](https://github.com/sentienceAdjacent/onenote-mcp#claude-desktop-app)).
   - **Other MCP clients, or Claude Code without the plugin:** download and check `OneNoteMcp.exe` and `OneNoteMcp.exe.sha256` as above. Then register it: `claude mcp add --scope user onenote -- "<folder>\OneNoteMcp.exe"` in Claude Code, or for another client a stdio server entry such as `{ "mcpServers": { "onenote": { "command": "<folder>\\OneNoteMcp.exe" } } }` in its MCP config. Ask the user to restart the client.
   - **From source:** check that `dotnet --list-sdks` lists a 10.0 SDK, then run `git clone https://github.com/sentienceAdjacent/onenote-mcp`, `cd onenote-mcp` and `dotnet publish src/OneNoteMcp.Server -c Release -r win-x64 -o publish`, register `publish\OneNoteMcp.exe` as in the previous route, and ask the user to restart the client.
4. Verify, after the user has restarted the client: call `get_hierarchy` through the client's own tools (the default scope is `notebooks`). It should list the user's notebooks. For the Claude desktop app, ask the user to type "list my OneNote notebooks" in a new chat there. Don't start `OneNoteMcp.exe` yourself to check it: the test is that the client loads it.
5. Don't edit `%USERPROFILE%\.onenote-mcp\settings.json` (or the old `%APPDATA%\OneNoteMcp\settings.json`), never run `OneNoteMcp grant` yourself, and never grant access yourself. Grants are the user's.
6. Uninstall only when the user asks. Never run `OneNoteMcp uninstall --purge` yourself: it deletes the user's grants and the recovery journal, so it is the user's to run (with the Claude Code plugin installed, its guard blocks it). Give the user these steps, in this order:
   1. Quit every client that uses OneNoteMcp. For the Claude desktop app, first switch the extension off in **Settings > Desktop app > Extensions**, then quit the app fully, so it doesn't start the server again.
   2. In a terminal, run purge with the full path of the exe they installed. Plugin (newest `<version>` folder): `& "$env:USERPROFILE\.claude\plugins\cache\sentienceadjacent\onenote-com-mcp\<version>\OneNoteMcp.exe" uninstall --purge`. Claude desktop app: `& "$env:APPDATA\Claude\Claude Extensions\local.mcpb.sentienceadjacent.onenote-com-mcp\server\OneNoteMcp.exe" uninstall --purge`. Manual or source install: `& "<folder>\OneNoteMcp.exe" uninstall --purge`. It asks them to type `purge`, and exits 1 if a server still holds its log open (quit that client and run it again).
   3. Remove the program. Plugin: `claude plugin uninstall onenote-com-mcp@sentienceadjacent` from the same terminal. Claude desktop app: start the app and remove the extension in **Settings > Desktop app > Extensions**. Manual or source install: delete the exe and its MCP config entry (`claude mcp remove --scope user onenote` in Claude Code). Purge never removes the exe; this step does.

## Files it uses

| Path | Contents |
|---|---|
| `%USERPROFILE%\.onenote-mcp\settings.json` | timeouts, large-result limits (`results`), the search cache cap (`search`), write and permanent-delete grants (`notebooks`), read grants for password-protected sections (`protectedSections`), the journal's folder and limits (`journal`), export folders (`exportRoots`), `keepColoursInDarkMode` (on unless set to `false`; in Claude Code, the plugin option below wins when set; in the Claude desktop app, the extension's switch decides and this key is ignored), and `updateCheck` (on unless set to `false`; see [Checking for updates](#checking-for-updates); the plugin option and the extension's switch win the same way). Optional |
| `%USERPROFILE%\.onenote-mcp\approvals.json` | the permission form's pending requests and short-lived answers (Claude desktop app): kinds, keys, names and paths, never note content; each request expires after 10 minutes |
| `%USERPROFILE%\.onenote-mcp\logs\` | logs: IDs and error codes only, never note content |
| `%USERPROFILE%\.onenote-mcp\journal\`, or `journal.path` | the [recovery journal](#recovery-journal): compressed page snapshots and hierarchy records, and in its `backups` folder the [section backups](#backups) of permanent deletes (`.one` files); copies of your note content |
| `Documents\OneNote Exports\`, or your `exportRoots` | [exports](#export-folders): files `publish` wrote |
| `%USERPROFILE%\.onenote-mcp\opened\` | [opened packages](#opened-packages): the copies `open_package` unpacked |
| `%USERPROFILE%\.onenote-mcp\pending-writes\` | one small record per write while OneNote makes it: start times, a process ID and a random ID, never note content. While another server process's record is under 15 minutes old, writes are refused with `ComBusy`, because OneNote may still be making that write |
| `%USERPROFILE%\.onenote-mcp\dark-mode-switch.json` | exists only while a page write has OneNote's page background switched to light: the server's process ID and start time, when it was written, and the setting's earlier value; never note content |

All of these live in one folder, `%USERPROFILE%\.onenote-mcp`, which the Claude desktop app and Claude Code both see (the desktop app keeps its own private copy of anything new written under `%APPDATA%` or `%LOCALAPPDATA%`). Older versions kept them in `%APPDATA%\OneNoteMcp` and `%LOCALAPPDATA%\OneNoteMcp`. The first time a newer server starts (or you run `OneNoteMcp grant`), it copies the old `settings.json`, with your grants, into the new folder, and marks the old file so an older server still running can only read. The old journal stays where it is and is still listed, restored from and pruned; new entries go to the new folder. **After upgrading, restart any Claude session that was already using OneNoteMcp**, so no older server keeps writing to the old folders. If the old `settings.json` is invalid or from a newer version, it isn't copied, and reads warn `oldSettingsNotCopied` until a `settings.json` exists in the new folder. A `journal.path` under `%APPDATA%` or `%LOCALAPPDATA%` makes reads warn `journalPathInAppData`, because the desktop app would write new entries to its private copy. `%USERPROFILE%` doesn't roam, so on a roaming profile your grants stay on this PC.

## How it works

```text
MCP client ──stdio──► OneNoteMcp.exe ──COM (one STA thread)──► OneNote desktop
```

- **One server process per client:** several can run at once.
- **COM calls go one at a time,** with timeouts. If OneNote restarts, the server reconnects.
- **The server lets go of OneNote 5 seconds after its last call.** While it holds on, closing OneNote's window doesn't end `ONENOTE.EXE`, and starting OneNote again then shows "OneNote is cleaning up". The delay is `timeouts.idleReleaseSeconds` in `settings.json` (whole seconds, default `5`). Above about 10, that message can come back when you restart OneNote soon after closing it. A OneNote with no open window counts as not running, so the server doesn't connect to one that is closing. That covers a OneNote that is still starting, or one another program started without a window. A minimised window counts as open, and the server doesn't refuse a OneNote it can't see at all (as when the server runs on another desktop). With `allowSilentActivation` on, the server connects anyway.
- **Writes go one at a time on the whole PC,** under a machine-wide lock that every server process shares, so two sessions never write at once; a write that can't get the lock in time fails with `ComBusy`, and nothing is written. A write one session left running in OneNote is seen by the others for up to 15 minutes, and refused the same way, but only between sessions whose OneNoteMcp version has this check: an older version running beside it neither records its writes nor is refused. Reads never wait for it. Each edit or delete of page content runs the same steps in order: check the grant, take the lock, read the page, validate, compare with the basis Claude sent, save the snapshot to the journal, write, read the page back, release the lock. Renames, reorders and deletes of sections, section groups and pages follow the same steps on the node they change: a permanent delete also checks your confirmation or permanent-delete grant first, and saves a section's pages and its backup before the delete; a rename or reorder reads the node back afterwards. A create checks the grant (none for a new notebook) and takes the lock too, but has no basis to compare and saves nothing to the journal.
- **Colours on a dark page background.** When OneNote shows pages on a dark background, it changes many colours a write sends and keeps the changed ones. So, for each page write or restore, the server sets OneNote's own setting `HKCU\Software\Microsoft\Office\16.0\OneNote\General\DarkModeCanvasLightsOn` to 1 (a light page background) for the moment of the write, then puts it back. A small marker file, `%USERPROFILE%\.onenote-mcp\dark-mode-switch.json`, lets the next server put it back if one crashes in between. If OneNote's background is left light, switch it back in OneNote (View › Switch Background). To turn this off in Claude Code, run `/plugin configure onenote-com-mcp` and turn off "Keep colours on a dark page background"; in the Claude desktop app, turn off that switch on the extension's Configure page (Settings > Desktop app > Extensions); in other clients, add `"keepColoursInDarkMode": false` to `settings.json`. The plugin option, when set, wins over `settings.json`; left unset, `settings.json` decides. The desktop app's switch is always set (on by default), so there it decides and `settings.json`'s `keepColoursInDarkMode` is ignored. The server reads the option from the environment variable `ONENOTE_MCP_KEEP_COLOURS_IN_DARK_MODE` (`true` or `false`), which other clients can set too. Once you've set the option in `/plugin configure`, change it there, since it then wins over `settings.json`; a change applies when you press Save (Claude Code reloads the plugin), or after an `/mcp` reconnect or a restart. With it off, OneNote changes some colours again.
- **Checking for updates.** <a id="checking-for-updates"></a>When it starts and then every 24 hours, each server process asks GitHub's public releases API whether a newer release of OneNoteMcp is out: one anonymous `GET https://api.github.com/repos/sentienceAdjacent/onenote-mcp/releases?per_page=20` with the header `User-Agent: OneNoteMcp`, no token, no redirects followed, and no notebook data or ID; GitHub sees your IP address, as with any web request. Before 1.0, previews (prereleases) count, except under the Claude Code plugin; from 1.0, only full releases do. The plugin counts only full releases at any version, since its catalog never offers a preview. When one is newer, the next successful tool result carries an `updateAvailable` warning, at most once every 24 hours per server process, and Claude tells you once: in Claude Code with how to update the plugin (`/plugin marketplace update sentienceadjacent`), elsewhere with the release's page. Nothing is downloaded or installed. The check runs in the background with a 10-second limit and never slows or fails a tool call; if it fails (no network, a GitHub rate limit), that is only logged, and that server process tries again 24 hours later (a newly started one checks at its start). To turn it off: in Claude Code, run `/plugin configure onenote-com-mcp` and turn off "Check for updates"; in the Claude desktop app, turn off that switch on the extension's Configure page; in other clients, add `"updateCheck": false` to `settings.json`, or set the environment variable `ONENOTE_MCP_UPDATE_CHECK` to `false`. As with the colours option, the plugin option or the variable, when set, wins over `settings.json`, and the desktop app's switch (on by default) decides there. Turned off, the server makes no request at all. If `settings.json` can't be used (it is invalid, or from a newer version), the check counts as off, unless the plugin option, the extension's switch or the variable turns it on.
- **App-state calls** (showing, following a link, the section picker, listing windows, syncing, closing and opening) **take no grant and change no notes,** so they save nothing to the journal. Opening and closing a notebook take the machine-wide write lock, so they never run between another session's write and its read-back; the others don't. Each has a 120 s deadline (the section picker's wait for you doesn't count). The server never retries one that changes what OneNote shows or holds open: if it times out or loses the connection while OneNote handles it, the result says the outcome is unknown, and Claude checks before calling again. Only listing the windows, which changes nothing, is retried once after a lost connection.
- **Large results stay in memory,** in each server process, keyed by a `resultId`. The server indexes them by the exact character positions of their elements and serves parts by those positions, so it never re-serialises XML. `read_result` reads only that memory and never calls OneNote. Logs record a stored result's ID and size, never its content.

The design decisions are in the [architecture spine](_bmad-output/initiative-onenote-mcp-v1/architecture-onenote-mcp/architecture-onenote-mcp.md).

## Contributing

Issues and pull requests are welcome. Every pull request needs the contributor agreement in [CONTRIBUTING.md](CONTRIBUTING.md).

## Cutting a release (maintainers)

1. **Bump `<Version>`** in `Directory.Build.props`, in a PR, and in the same PR run `pwsh -File scripts/pack-guide.ps1 -Plugin` so `guide-plugin/.claude-plugin/plugin.json` carries the new version (a unit test fails until it does). Use a new string every time, with a prerelease suffix for candidates (`0.4.0-rc.1`, `0.4.0-rc.2`, then `0.4.0`). Never reuse one: users who already have a version never download it again, even when it was rebuilt.
2. **Merge** the PR to `main`.
3. **Tag** the merge commit `v<Version>` and push the tag:

   ```powershell
   git tag v0.4.0-rc.1 origin/main
   git push origin v0.4.0-rc.1
   ```

`.github/workflows/release.yml` then:

- refuses the tag unless it is exactly `v<Version>` and its commit is on `main`, before building anything. It also refuses a version that already has a release;
- reruns every CI check on the tagged commit: the build with warnings as errors, the unit tests, the offline integration tests, `scripts/pack-plugin.ps1`, and `claude plugin validate --strict` on the staged plugin and on `guide-plugin`, then packs the Claude desktop app extension with `scripts/pack-mcpb.ps1` (the same exe bytes, checked after packing), and packs the desktop guide skill with `scripts/pack-guide.ps1`;
- publishes a GitHub Release, marked as a prerelease when the version has a suffix, with notes generated from the commits. Its assets are the plugin zip, the bare `OneNoteMcp.exe`, the desktop app extension `onenote-com-mcp.mcpb`, the guide skill `onenote-com-mcp-guide.zip`, and a `.sha256` for each. It downloads them back and checks the hashes;
- for a stable release only (no prerelease suffix), pins the catalog: its `pin-catalog` job (`.github/workflows/pin-catalog.yml`) starts the `sync` workflow in [sentienceAdjacent/plugins](https://github.com/sentienceAdjacent/plugins), which checks the new zip against its `.sha256` and commits the pin to that repo's `main`, then waits up to 8 minutes for the catalog to pin the tag (or a newer release). The catalog pins stable releases only, and a pin only moves forward by semver, so an older release never replaces a newer one. A prerelease is never offered through the catalog: try it from its release zip with `claude --plugin-dir`.

Nobody needs to run anything after tagging. If the `pin-catalog` job is red, the release is still published: read the job's error, which names the cause (most often an expired token, see below), fix it, and start the pin yourself with `gh workflow run sync -R sentienceAdjacent/plugins`, or run the job again with `gh workflow run pin-catalog -R sentienceAdjacent/onenote-mcp -f tag=v<Version>`. The catalog's own daily run is only a backstop: it can start hours late, and GitHub pauses scheduled workflows in a public repo after 60 days without activity (re-enable it from the Actions tab).

If a check fails, nothing is published: fix the cause and release a new version. Don't move the tag, and don't upload a rebuilt zip under an existing version. If only the catalog pin fails, the release itself is good: fix the cause and pin again as above. Release builds are unsigned for now.

### Catalog token

`pin-catalog` uses the repository secret `CATALOG_SYNC_TOKEN`: a fine-grained personal access token that can only drive the workflows of `sentienceAdjacent/plugins` (Actions: read and write). That lets it start, cancel, re-run, enable and disable that repo's workflows and delete their run logs; it can't change the catalog's files, and the sync still decides each pin itself from the public releases and their hashes. Any release or manual run of the job within 30 days of the token's expiry warns, and once it has expired the job fails with a message naming the cause. A run may not happen in that window, so the calendar reminder below is the real guard.

To create it, or to replace it:

1. On GitHub, open your profile picture menu, then **Settings**, **Developer settings**, **Personal access tokens**, **Fine-grained tokens**, and **Generate new token**.
2. **Token name:** `onenote-mcp release starts catalog sync`.
3. **Expiration:** one year from today. GitHub allows longer, or no expiry, unless the organisation's policy limits it, but a year keeps a forgotten token from lasting forever. Put a reminder in your calendar two weeks before.
4. **Description:** `Lets onenote-mcp's release workflow start the catalog's sync workflow.`
5. **Resource owner:** `sentienceAdjacent` (the organisation, not your own account).
6. **Repository access:** **Only select repositories**, then `sentienceAdjacent/plugins` only.
7. **Permissions:** under repository permissions, set **Actions** to **Read and write**. **Metadata: Read-only** is added by itself. Leave everything else at **No access**.
8. Select **Generate token** and copy it. If the organisation requires approval for fine-grained tokens, an owner approves it under the organisation's **Settings**, **Personal access tokens**, **Pending requests**; a request from an organisation owner is approved by itself.
9. In a terminal, run `gh secret set CATALOG_SYNC_TOKEN -R sentienceAdjacent/onenote-mcp`, paste the token when asked, and press Enter.
10. To check it without a release, run `gh workflow run pin-catalog -R sentienceAdjacent/onenote-mcp -f tag=v<the newest stable version>`. It starts the catalog's sync (which pins nothing new) and should go green within a minute or two.

To renew it before it expires, open the token on the same page, choose **Regenerate token**, pick a new date, and repeat steps 9 and 10.

## Acknowledgements

Much of what this project knows about OneNote's COM API, its XML and its quirks comes from [OneMore](https://github.com/stevencohn/OneMore) by Steven M Cohn and its [developer documentation](https://onemoreaddin.com/developers/Setup.htm). OneMore is a long-lived OneNote add-in, and its write-ups of measured behaviour and API defects saved us a lot of rediscovery; `restore_from_journal`, for one, re-creates a page the way its Duplicate Page does. This project's code is its own. No OneMore source is included.

## License

Free to use, change and share for any noncommercial purpose, and inside any organization for its own internal use, including at work. Selling it, licensing it for a fee, or offering it as part of a paid product or service needs a separate license. Ask at license@sentienceadjacent.com. Forks and copies must keep the same terms and the attribution notice.

The exact terms are the [PolyForm Noncommercial License 1.0.0 plus an internal-use permission](LICENSE.md). Third-party components keep their own licenses ([notices](THIRD-PARTY-NOTICES.md)).

If this saves you time, you can [support the project](https://github.com/sponsors/sentienceAdjacent) or [Ko-fi](https://ko-fi.com/sentienceadjacent).
