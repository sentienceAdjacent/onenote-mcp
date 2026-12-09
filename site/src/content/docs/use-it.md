---
title: Use it
description: Everyday things to ask Claude to do in OneNote, in plain words, and what happens when you do.
---

Once OneNote MCP is installed, you ask Claude in plain words, the way you'd ask a person, and it works in OneNote for you. You don't need special commands. Keep OneNote open in a window while you do (minimised is fine).

- **Reading** your notebooks needs no permission, except password-protected sections (see [Permissions](/permissions/#reading-a-password-protected-section)).
- **The first time Claude changes a notebook**, it asks your permission for that notebook. After that it goes ahead. See [Permissions](/permissions/#writing-to-a-notebook) for what the question looks like in each app.
- **Before every change**, a copy of what changes is saved on your PC, so most changes can be [undone](/undo-and-recovery/).

The names below (Recipes, Trip plans, Garden Plans, Packing list, Family) are made up: use your own.

## Find things

> "What notebooks do I have?"

Claude lists the notebooks open in OneNote.

> "Find my notes about the boiler service and tell me when it's next due."

Claude searches your notebooks, reads the page it finds and tells you the date. It also tells you that search results may be incomplete: a page written in the last little while may not show up yet (see [Good to know](#good-to-know)).

> "Which OneNote page am I looking at? Give me the gist."

Claude names the page OneNote is showing and sums it up. It only looks when you ask.

## File notes away

> "Save a summary of this chat as a new page in my Garden Plans section."

Claude writes a new page with a title and the summary. If this is the first change in that notebook, it asks your permission first. The same works for text you paste into the chat from an email or another app.

> "Make a new page in Recipes with this week's meals as a table."

Claude adds a new page with a real OneNote table, one you can edit like any other. If it doesn't know the meals, it asks you, or suggests some.

## Change a page

> "Add 'sun hat' to the end of my Packing list."

Claude reads the page and adds the line at the end. Nothing else on the page changes.

> "On my Packing list, change 'two towels' to 'three towels'."

Claude changes that one line and leaves the rest of the page as it was.

## Tidy up

> "My Recipes section is a mess. Sort the pages by title and put the cake recipes under a page called Cakes."

Claude puts the pages in order by title, adds a page called Cakes, and tucks the cake recipes under it as subpages.

> "Make a section called Ideas and move my Holiday ideas page into it."

Claude makes the new section and moves the page into it.

> "Rename my Misc section to Odds and ends."

Claude renames the section.

> "Copy the pages from Old recipes into Recipes."

Claude copies every page of Old recipes to the end of Recipes. Old recipes stays as it was, so asking twice gives you two copies.

## Undo

> "Bring back my Packing list as it was this morning."

Claude brings back the earlier version of the page as a **new page** beside the current one, so nothing is overwritten: delete whichever copy you don't want. To undo a change Claude has only just made, say "undo that change" in the same chat: Claude puts the old content back on the page itself. See [Undo and recovery](/undo-and-recovery/).

> "Delete my Old notes page." Then: "Bring it back."

The page goes to the notebook's recycle bin, as when you delete it in OneNote. Asked to bring it back, Claude restores it from the recycle bin. Claude never deletes anything for good unless you ask for exactly that, and then it asks you first, unless you've allowed that in this notebook (see [Permissions](/permissions/#deleting-for-good-without-being-asked)).

## Share

> "Save my Trip plans section as a PDF."

Claude saves the PDF in your **Documents\OneNote Exports** folder and tells you its name. Saving a file needs no permission, and it never replaces a file that's already there.

> "Give me a link to my Packing list page."

Claude gives you a link to the page and offers to show the page in OneNote for you.

## OneNote's window

Claude changes what OneNote shows only when you ask it to.

> "Show me my Packing list in OneNote."

OneNote switches to that page. It may or may not come to the front.

> "Write a note saying 'Call the plumber on Friday', and let me pick the section to save it in."

OneNote opens its own section picker. Choose a section and Claude saves the note there as a new page. If you cancel, nothing is saved. The picker waits five minutes for you.

> "Sync my Family notebook now."

Claude asks OneNote to sync the notebook and tells you it asked. OneNote doesn't say when the sync finishes: in OneNote, **File > Info > View Sync Status** shows how it went.

## Good to know

- **Search can lag.** A page written in the last little while may not turn up in a search yet. Claude tells you its results may be incomplete, so a page it didn't find may still be there.
- **The first search after you start Claude can take up to a minute** while it reads your notebooks in the background. After that, searches are quick.
- **Most changes can be undone.** A copy is saved before every change and delete, and kept for 30 days. See [Undo and recovery](/undo-and-recovery/).
- **Exports land in Documents\OneNote Exports** unless you've set up other folders.
- **Some things it can't do**, like deleting a notebook or an image. See [Features and limits](/features-and-limits/).

**Tried in:** the Claude desktop app with OneNote MCP 0.14.0-rc.4, December 2026.

OneNote MCP is free. If it saves you time, [support the project](/support/).
