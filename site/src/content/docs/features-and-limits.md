---
title: Features and limits
description: What OneNote MCP can do, what it can't, and how it differs between Claude Code and the Claude desktop app.
---

## What it can do

Ask Claude in plain words; it picks the right steps. It can:

- **find and read**: list your notebooks, sections and pages, search them, and read pages, including tables, tags, images and attachments. A long page can be read in a shorter form, or as plain text with simple formatting (Markdown);
- **change pages**: add pages and subpages, add or change content, and remove blocks or lines. To change a few lines or table rows on a long page, Claude sends only those, not the whole block, which is much quicker and cheaper;
- **organise**: create sections, section groups and notebooks; rename, reorder, move and merge them; make a page a subpage;
- **delete and restore**: delete pages, sections and section groups to the recycle bin or for good, bring them back, and [undo changes](/undo-and-recovery/);
- **export**: save a page, section or notebook as a PDF, Word file or other format, and open a OneNote package (a `.onepkg` file) as a separate copy;
- **work with OneNote's window, only when you ask**: show a page, follow a OneNote link, let you pick a section in OneNote's own picker, tell which page you're looking at, sync a notebook, and close or reopen a notebook.

## What you need

- **Windows 10 or 11.**
- **The OneNote desktop app** that comes with Microsoft 365, **open in a window** while you use Claude (minimised is fine). The "OneNote for Windows 10" app from the Microsoft Store won't work: it doesn't let other programs in.
- **Claude Code or the Claude desktop app** (or another app that can run tools like this; see [For developers](/install/for-developers/)).
- **OneNote and Claude running the same way**: normally both as yourself, not with "Run as administrator". If one runs as administrator and the other doesn't, nothing works (see [Troubleshooting](/troubleshooting/#run-as-administrator-mismatch)).

## How it keeps your notes safe

- **Reading** never changes anything, and needs no permission, except for password-protected sections: those need your [permission](/permissions/) for each section.
- **Your screen** stays as it is. OneNote isn't brought to the front and doesn't move to another page unless you ask for that. When you do (showing a page, following a link, picking a section, closing or opening a notebook), OneNote may or may not come to the front. Creating something, such as a new notebook, can bring it forward too. It never closes OneNote.
- **Logs** on your PC record only reference numbers, error codes and timings, never what's in your notes.
- **Writing** happens only in notebooks you've allowed, by answering a question in Claude Code, the permission form in the desktop app's chat, or a command you type. Only one change runs at a time on your PC, even with several chats open.
- **Deleting for good** needs that permission plus your yes for each delete, or a lasting permission you give for that notebook with a typed command. A copy is kept first, for 30 days.
- **Undo**: before every change or delete, a copy of what changes is saved on your PC, so pages can be [brought back](/undo-and-recovery/).
- **Changes made meanwhile**: if a page changed since Claude read it, Claude's edit is refused and nothing is written; Claude reads it again first. If only the page's "last changed" time moved (OneNote does that on its own, for example while the page is on screen) and its content didn't, the edit goes ahead. For sections, section groups and notebooks this check is weaker (it only compares the time they last changed). And it's best effort: if another program changes a page that isn't open in OneNote, only the part Claude is changing is compared.

## Limits

### Search

- **Search can miss new pages** for a while, until Windows has indexed them, and a notebook that is still syncing can be incomplete. Claude says its results may be incomplete; a page it didn't find may still be there.
- **Search can match a page's old text** if another program (another OneNote add-in, or a second Claude chat using this tool) changed the page while it wasn't open in OneNote. To keep repeat searches fast, OneNote MCP remembers each page's text in memory until the page changes; changes made in OneNote itself are always seen. Restarting Claude clears it, and you can turn it off in the [settings file](/undo-and-recovery/#how-long-copies-are-kept) with `"search": { "cacheMaxMB": 0 }`. OneNote MCP also fills that memory in the background when it starts, one page at a time, so your first search is quick too; it never reads password-protected sections for this, and `"search": { "fillCacheAtStart": false }` turns just that off. It only speeds up searches over as many pages as that memory holds.

### Images and files

- **Images in notebooks stored online** often aren't on this PC until OneNote downloads them, and until then Claude can't see them. It says so instead of failing. To get them: in OneNote, turn on File > Options > Sync > "Download all files and images", or ask Claude to show the page in OneNote, which downloads its images, then ask it to read the page again.
- **A File Printout** (a document printed onto a page) can't be read as a document. The page images of the printout can.
- **Adding a file from your PC** to a page asks you first, for each new file (see [Permissions](/permissions/#files-and-links-on-a-page)). OneNote keeps its own copy of the file. Only files on this PC's own drives can be added, named by their full location; files on a network share are refused.
- **OneNote leaves temporary copies** of attachments and recordings in your Windows temp folder each time it reads a page that holds one, and never deletes them. That's OneNote's behaviour. Bringing back an older version of such a page can depend on those copies (see [Undo and recovery](/undo-and-recovery/#what-cant-be-brought-back-this-way)).
- **Files on password-protected pages**: when Claude reads such a page, OneNote can leave an **unencrypted** copy of its attachments or recordings in a temp folder, which can stay there after you lock the section again. OneNote MCP can't remove it; Claude tells you when it may have happened. You can delete those copies yourself, but cleaning out the whole temp folder can lose copies that a later restore needs. Recordings can't be password-protected in OneNote anyway.

### Permissions

- **Permissions protect against mistakes, not against harmful software.** They stop Claude changing or reading what you didn't allow. They don't stop another program already running as you.
- **A permission belongs to a place**, a notebook's or section's folder or OneDrive address. If a different section later appears at a place you allowed, it is allowed too, without asking.
- **The question in Claude Code is one click.** A Claude Code setting that answers questions automatically could answer it, and runs with nobody watching refuse it, so nothing is allowed.
- **In Claude Code, the plugin guards your settings.** It stops Claude from editing the file where your permissions are kept, from running the permission command or the uninstall command, from starting a second copy of OneNote MCP, and from changing the recovery journal (it may copy one section backup out). It is best effort: a deliberately disguised command could get past it, and it doesn't stop other programs. The Claude desktop app has no such guard; there, Claude is only told not to.
- **The desktop app's permission form** appears only for apps that say they are the Claude desktop app's chat. Apps name themselves, so this is a compatibility check, not proof. The safety rests on Claude never being able to answer the form itself. The line the form puts in the chat counts as a message from you. The file where the form keeps its pending questions isn't guarded in the desktop app. The form has been tried in the Claude desktop app for Windows only.

### Your notes on disk

- **The recovery journal holds copies of your notes** on your PC, for 30 days by default, section backups and deleted attachments and recordings included. Copies from password-protected sections are encrypted, but programs running as you can still read them. Removing OneNote MCP with its clean-up step deletes them (see [Your notes and privacy](/privacy/)).

### What it can't change

- **It can't delete or move a notebook.** To delete one, close it (in OneNote, or ask Claude) and delete its folder yourself.
- **It can't delete images or ink** (handwriting and drawing) on a page.
- **A new notebook in OneDrive** can only go into your personal OneDrive, in a folder that already holds a notebook open in OneNote. Work or school OneDrive and SharePoint aren't offered.
- **Web page code on a page**: Claude can't add a block of web page code (HTML) to a page, or formatting beyond what OneNote itself uses.
- **Don't edit a page while Claude is changing it.** A change to a page you're typing in at that moment can disturb your edit; another OneNote add-in found that it can even damage an equation you have selected. This hasn't been tested here, so finish, or click away from the page, before asking Claude to change it.
- **Sometimes a change can't tell whether it happened.** If OneNote stops responding, disconnects or crashes in the middle, the result says the **outcome is unknown**. Claude checks the page before doing anything else. It never repeats a change by itself.

## How the two apps differ

| | Claude Code | Claude desktop app |
|---|---|---|
| **How you install it** | The plugin: two commands in Claude Code ([Install](/install/claude-code/)) | The extension: drag a `.mcpb` file onto the app's Extensions page ([Install](/install/desktop-app/)) |
| **How it asks permission** | A question in the terminal, Accept or Decline | A [permission form](/permissions/) that should appear in the chat; you then press Enter to send its line. If it doesn't appear, Claude tells you what to do instead (for a permission, a command to type in a terminal) |
| **Removing a permission** | A command you type in a terminal | Ask Claude; the form asks you to confirm. The terminal command works too |
| **Large results** (a long page, a whole notebook's list of pages) | Arrive whole, or in parts Claude reads one by one | The same way, in parts Claude reads one by one: tried in December 2026 with a large notebook's list of pages |
| **The built-in guide** that teaches Claude to use the tools well | Comes with the plugin | Not loaded by the chat from the extension. Add the small guide plugin, `onenote-com-mcp-guide`, under Customize > Plugins ([Install](/install/desktop-app/)) |
| **Guarding your settings from Claude** | The plugin blocks Claude from editing them | No guard; Claude is only told not to |
| **The app's own approval of each tool** | Claude Code's usual tool approvals | The extension's "Tool permissions" may ask you to approve each tool Claude uses |
| **Keep colours on a dark page background**, **Check for updates** | Switched in `/plugin configure onenote-com-mcp` | Switched on the extension's Configure page |
| **Tried in** | Windows terminal, December 2026 | Claude desktop app for Windows, December 2026 |

### Where the tools work in the desktop app

Measured in December 2026:

| Where you chat | The extension (`.mcpb`) | A plugin that carries the server, added in the desktop app (tried with a test plugin) |
|---|---|---|
| The desktop app's Code mode | Yes | Yes |
| A chat inside a Project | Not checked | Yes |
| A plain chat | Yes | No: its guide loads, but not its tools |
| Cowork | Not checked | No: its guide loads, but not its tools |

So in the desktop app the extension is all you need for the tools; the guide plugin adds the guide. The `onenote-com-mcp` plugin itself comes as a zip, which the desktop app skips: it is for Claude Code.

Both apps share the same permissions, settings and recovery journal on your PC: a permission you give in one counts in the other, except a "for 5 minutes" read permission, which stays with the chat that asked.
