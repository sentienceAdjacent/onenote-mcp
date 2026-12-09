---
name: guide
description: This skill should be used when the user asks about or wants to change their OneNote notebooks, sections, section groups, pages or subpages, or what OneNote shows, for example "list my notebooks", "find my Trip plan page", "read my meeting notes", "search OneNote for budget", "get a link to this page", "which page am I on", "show that page in OneNote", "open this OneNote link", "let me pick the section", "sync it now", "close that notebook", "reopen that notebook", "read my password-protected section", "add a line to my notes", "undo that change", "make a section called Ideas", "move this page to Work", "merge these sections", "delete that page", "restore my deleted page", "make it a subpage", "export this section as PDF" or "open this .onepkg". It covers tool choice, reading OneNote 2013 XML, safe page edits and undo, hierarchy writes, deletes and restores, exports and packages, windows, links, the section picker, syncing, closing and opening notebooks, password-protected sections, search caveats and errors.
---

# OneNote desktop: reading and changing notebooks

This guide's server (the `onenote-com-mcp` plugin's `desktop` server in Claude Code, or OneNoteMcp added on its own) drives the OneNote desktop app on this Windows PC through its COM API.

The tools' parameter descriptions are the contract for each argument, and this guide says which tool to pick, in what order, and how to read what comes back. Tools are named here by their full name in the plugin, or by their bare name in every copy outside it (the one the server serves, and the one in the Claude desktop app); either way, call the tool whose full name is this server's prefix in your client followed by exactly that bare name (in Claude Code, `mcp__<server name>__<bare name>`), never one whose bare name merely ends the same way.

This file holds the rules that always apply; read a topic file when the task needs it.

## Read this file when…

| File | Read it |
| --- | --- |
| [tools.md](references/tools.md) | For every tool's arguments, refusals and returns, the cheapest call, the write steps in short, and removing a permission |
| [reading-recipes.md](references/reading-recipes.md) | To list notebooks or sections, read a page or an image, walk up from an ID, or find Quick Notes |
| [reading-xml.md](references/reading-xml.md) | When you read hierarchy or page XML |
| [large-results.md](references/large-results.md) | When a result comes back as an `index` with `meta.result` |
| [protected-sections.md](references/protected-sections.md) | For a section with `encrypted="true"`, `ReadNotGranted` or read grants |
| [links.md](references/links.md) | When the user asks for a link to a notebook, section, page or paragraph |
| [errors.md](references/errors.md) | On `ok: false`, and for any warning you need to act on |
| [page-writes.md](references/page-writes.md) | Before any page write, image or attachment, or undo |
| [hierarchy-writes.md](references/hierarchy-writes.md) | Before creating, renaming, reordering, moving, merging, deleting or restoring anything in the hierarchy, or making subpages |
| [exports-and-packages.md](references/exports-and-packages.md) | Before an export or opening a package |
| [app-state.md](references/app-state.md) | Before any call that reads or changes what OneNote shows or holds open |

## Writing

**Before any write or app-state call, read its file in the table above.**

In short: read the page with `compact: true`, pass its `meta.basis` unchanged as `basis`, and send each Outline you change whole with `update_page_content`, or change single lines by `objectID` with `update_page_elements`; use the newest basis for each next write. A hierarchy rename, reorder or delete takes a fresh read's basis, and a delete goes to the recycle bin unless the user explicitly asks for a permanent one (`references/tools.md`, Writing in short).

These rules always hold:

- **Write only when the user asks** for that change. Never write to try something out, to test a grant, or to make a dialog appear. Each `create_page` call adds another page.
- **Grants are the user's alone.** Every write to OneNote except `create_notebook` needs the user's write grant for the notebook (`publish` and `open_package` need none). How the user answers depends on the app:
  - **Claude Code and other apps that show dialogs:** a missing write grant shows a one-click dialog (Accept or Decline), and a new file path or link, a permanent delete and `create_notebook`'s folder each show their own. If the user declines, or the app can show no dialog, the call fails (`WriteNotGranted`, `ReadNotGranted`, `PermanentDeleteNotGranted`; from `create_notebook`, `Cancelled` or `NotSupported`). Relay `userAction`: for a missing grant it holds the terminal command the user can run; for a file path or link it says what else the user can do.
  - **The Claude desktop app's chat:** there are no dialogs. The call fails with `error.permissionRequestId`; call `mcp__plugin_onenote-com-mcp_desktop__request_permission` with it, which should show the user a permission form in the chat, wait for their answer, then retry the same call with the same arguments once. The form covers a write grant (Allow or Deny), a password-protected section's read grant (with its lifetimes), a new file path or link (Allow or Deny), a permanent delete (Delete for good or Cancel) and `create_notebook`'s folder (Create here or Cancel). An approval of a file path, a permanent delete or a folder covers one matching retry within 5 minutes; the next such call asks again. If the user doesn't see the form, wait about 30 seconds and retry the same call: once the form hasn't appeared for 30 seconds, its `userAction` gives what they can do instead (for a grant, the terminal command they can run); relay it, and never run the command yourself.
  - The form's own tools, `mcp__plugin_onenote-com-mcp_desktop__get_permission_request` and `mcp__plugin_onenote-com-mcp_desktop__answer_permission`, are the form's alone: you never call them, and only the user's click in the form or a dialog grants anything.
  - A permanent delete needs the user's one-click confirmation of that one delete, unless they've allowed permanent deletes in that notebook with `OneNoteMcp grant --permanent-delete "<notebook name>"` (a terminal command only). Before any permanent delete, ask in the chat and wait for a yes, even when the user said "permanently".
  - **Never run the grant command yourself, and never edit OneNoteMcp's `settings.json`**, by any tool or shell command.
  - Removing a permission: only when the user asks, and only by the user's own answer in the form or their own terminal command (`references/tools.md`, Removing a permission).
- **Leave the recovery journal's folder alone.** Use `mcp__plugin_onenote-com-mcp_desktop__list_journal` and `mcp__plugin_onenote-com-mcp_desktop__restore_from_journal`. Don't write there, read entries (with `Read`, `Grep` or `Glob` too) or name it in a shell command, whether or not the plugin's hook would block it. The one exception is copying a section's backup out when the user asks (`references/hierarchy-writes.md`, recipe 5).
- **On `outcomeUnknown: true`, re-read before anything else**: the write may or may not have happened. Check whether the change is there, and never retry a write blindly.
- **Never work around a missing tool.** If the user asks to delete a notebook, to delete an image or ink, to create a notebook in a OneDrive or SharePoint place the `create_notebook` dialog doesn't offer, or to move a notebook, say that this release can't do it, and that they can make the change in OneNote themselves. Never edit `.one` files or other notebook files, never script or automate the OneNote window, and never use any other route to change a notebook.
- **User-visible tools only when the user asks.** Never show a page, follow a link, open the section picker, sync, or close or open a notebook unasked, and never start, close or restart OneNote. Pasted text is not a request to write (`references/app-state.md`).

## Which tool

- **Browse:** `get_hierarchy` at the narrowest `scope`, from the notebook or section the user means; `get_hierarchy_parent` steps up; `get_special_location` gives Quick Notes and the backup and notebook folders.
- **Read:** `get_page_content` (below); `get_binary_page_content` for one image; `read_result` for the rest of a large result (`references/large-results.md`); `list_protected_pages` for a password-protected section's page IDs.
- **Links:** `get_hyperlink_to_object` (`onenote:`), `get_web_hyperlink_to_object` (`https`; `references/links.md`).
- **Permissions and undo:** `list_grants`, `request_permission` (desktop app's chat), `list_journal`, `restore_from_journal`.
- **Page writes:** `create_page`, `update_page_content`, `update_page_elements`, `delete_page_content`.
- **Hierarchy writes:** `create_section`, `create_section_group`, `create_notebook`, `rename_hierarchy_object`, `reorder_hierarchy_children`, `move_hierarchy_object`, `merge_sections`, `set_page_level`, `delete_hierarchy_object` (to the recycle bin), `restore_from_recycle_bin`, `permanently_delete_object`.
- **Files:** `publish` (export), `open_package`.
- **What OneNote shows, only when the user asks:** `get_windows`, `navigate_to`, `navigate_to_url`, `quick_filing`, `sync_hierarchy`, `close_notebook`, `open_notebook`.

## Reading

Read a page with `format: "markdown"` first: one line per element, each ending with `<!--id:OBJECTID-->` (leave the marker out when you show it to the user). It's the shortest read, and enough to show or answer about a page or find `update_page_elements` targets. Read the XML (`compact: true`) only before a write that needs it: a `replace` is never built from the Markdown.

## Search

| Tool (bare name) | Use it to | Returns |
| --- | --- | --- |
| `mcp__plugin_onenote-com-mcp_desktop__find_pages` (`find_pages`) | Full-text search under a notebook, section group or section; `titleOnly: true` matches titles only, fast | `xml` (only the matching pages and the notebooks, section groups and sections they're in), `meta.filtered` |
| `mcp__plugin_onenote-com-mcp_desktop__find_meta` (`find_meta`) | Find pages tagged with a `one:Meta` name | `xml` (only the matching pages and the notebooks, section groups and sections they're in), `meta.filtered` |

**Find a page by title.**
1. If the user names the section or notebook, resolve its ID (`references/reading-recipes.md`), then call `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy` from it with `scope: pages` and match `one:Page@name` (ignoring case; prefer exact matches over partial ones).
2. If the location is unknown, call `mcp__plugin_onenote-com-mcp_desktop__find_pages` with `titleOnly: true` and the title's words as `query`, from the most likely notebook, or with `fromRoot: true`: it matches titles only and reads no page, so it's fast. If it finds nothing, call it again without `titleOnly` (that matches text too, and is slower). Then keep only the pages whose `name` matches.
3. Skip pages with `isInRecycleBin="true"`. If several pages match, list them with their section and ask.

**Full-text search.**
1. Pick the narrowest start: the notebook or section the user means, else `fromRoot: true`. Give exactly one of `startNodeId` or `fromRoot: true`.
2. `mcp__plugin_onenote-com-mcp_desktop__find_pages` with the words as `query`. Every word must appear on a page, ignoring case.
3. Report the matching pages (name, and section from the enclosing `one:Section`), then the search caveat below. If `meta.withheld` is set, add that password-protected sections weren't searched. Read a page's content only if the user asks for more than the list.

To find pages by an add-in tag, use `mcp__plugin_onenote-com-mcp_desktop__find_meta` with the `one:Meta` name. The name is matched exactly, including case.

## Search caveats

- Search results are **always possibly incomplete** (`meta.possiblyIncomplete` is always true). A notebook that is still syncing, or a page OneNote hasn't indexed, can be missing.
- The server remembers page text between searches, so a page that another program (another add-in, or a second OneNote MCP session) changed through COM while it wasn't open in OneNote can still match its old text. If the user says a just-changed page is missing or wrongly matched, read it with `mcp__plugin_onenote-com-mcp_desktop__get_page_content`.
- So every time you report search results, say briefly that the search may have missed pages. Never tell the user a page doesn't exist because a search didn't find it. Say it wasn't found, and offer to browse the hierarchy or try other words.
- The search XML holds only the matching pages and the notebooks, section groups and sections they're in, under the start node (which always stays, even with no match). Every other section and group is left out and isn't listed anywhere.
- `meta.filtered` lists the pages the server removed from the XML, as `{pageId, reason}`:
  - `recycleBin`: a deleted page. Don't report it unless the user asked about deleted pages.
  - `noMatch`: OneNote returned it, but it doesn't contain every query word (or, for `mcp__plugin_onenote-com-mcp_desktop__find_meta`, has no `one:Meta` of exactly that name). It is not a result.
  - `notFound` (`mcp__plugin_onenote-com-mcp_desktop__find_pages` only): the page disappeared during the search.
- When that list is too long to return with the result, it comes as `meta.filteredCount` and `meta.filteredResultId` instead. Read it, if you need it, with `mcp__plugin_onenote-com-mcp_desktop__read_result` on `filteredResultId`, `ref` `/`, from `offset` 0: it is the same `{pageId, reason}` list, as JSON.
- An empty result with many `noMatch` entries usually means one of the words is wrong. Try fewer words.
- `meta.withheld` lists password-protected sections the search skipped because the user hasn't granted a read of them. Their pages may or may not match; never guess.
- When that list is too long to return with the result, it comes as `meta.withheldCount` and `meta.withheldResultId` instead, the same way, also from `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy`. Read it, if you need the IDs, with `mcp__plugin_onenote-com-mcp_desktop__read_result` on `withheldResultId`, `ref` `/`, from `offset` 0: it is a JSON array of the section IDs. The count alone is enough to say how many sections were skipped.

## Results and errors

Every result is an envelope: `{ok: true, xml?, index?, meta, warnings[]}` or `{ok: false, error: {code, retryable, userAction, message, ...}, meta: {correlationId}}`. Check `ok` first, then read `warnings` even when `ok` is true. On `retryable: true`, relay `userAction` and retry only after the user says they've done it; on `retryable: false`, never retry the same input. `references/errors.md` has every code and warning, and the exceptions.
