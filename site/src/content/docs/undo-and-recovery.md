---
title: Undo and recovery
description: How to undo a change Claude made in OneNote, bring back an earlier version or a deleted page, and what can't come back.
---

Before Claude changes or deletes anything in your notebooks, OneNote MCP saves a copy of what is about to change on your PC, in what it calls the **recovery journal**. If that copy can't be saved, the change doesn't happen. So most changes can be undone, and you have 30 days to do it.

## Undo a change Claude just made

Ask Claude to undo it, for example "undo that change to my Packing list page". Claude writes the old content back as a normal edit, so the page stays where it is and nothing is duplicated.

## Bring back an earlier version of a page

For anything else (an older change, a page you've deleted, or when you'd like the old version as a copy to compare), ask Claude to bring back the page as it was, for example "bring back my Packing list page as it was this morning".

- It comes back as a **new page**. Nothing is overwritten or merged: the current page stays as it is, and you delete whichever copy you don't want.
- It goes into the page's own section. If that section is gone, it goes into a section with the same name in the same place, or else into a new section called **Recovered** in that notebook. Claude tells you which.
- The notebook must be open in OneNote, in the same place it was, and Claude needs your permission to write to it (see [Permissions](/permissions/)).
- A page from a password-protected section goes back only into that same section, while it still has its password.

If Claude has lost track of the change (in a new chat, say), it can look up the saved copies by page and by time. It sees when and where each change was made, never what was on the page.

## The recycle bin

A normal delete moves a page or section to the notebook's recycle bin, as deleting in OneNote does. Ask Claude to restore it, or do it in OneNote. A page comes back as a top-level page, not a subpage. A deleted section group comes back section by section.

If several deleted items match what you asked for, Claude lists them (where each was, and when it was deleted) and asks you which.

## After a delete for good

Deleting **for good** skips the recycle bin. A copy is still kept first:

- **a page**: its copy in the recovery journal, which comes back as a new page as above;
- **a section**: a copy of each of its pages in the journal, each brought back as a new page, plus a **backup** of the whole section as a OneNote section file. If the backup can't be made, nothing is deleted. A section with no pages can't be backed up, so it can't be deleted for good: delete it to the recycle bin instead.

To get at a section backup, ask Claude to copy it out of the journal folder to a folder of your choice on this PC, then open the copy in OneNote (File > Open). Whether that brings the section back exactly as it was hasn't been tested. Never open the backup where it is: it is deleted when its 30 days are up, with any changes you made in it.

## What can't be brought back this way

Bringing back a saved copy works for pages only. These changes are undone by doing the opposite instead:

- a **rename**, **reorder**, **move** or a change of **subpage level**: ask Claude to rename, reorder, move or change the level back;
- a **merge** of two sections: the first section is left as it was, so delete the copies the merge made;
- a deleted **section** or **section group**: restore it from the recycle bin.

And some content doesn't come back with a page:

- **Images that weren't on this PC** when the copy was saved, such as images in a notebook stored online that OneNote hadn't downloaded yet.
- **Attachments and recordings** (files on a page, voice recordings) come back if the copy kept them: a delete keeps them, up to 50 MB per file, 200 MB per saved change and 500 MB in all, and only while at least 1 GB stays free on the drive. An edit doesn't keep them. Those come back only while OneNote's own temporary copy of the file is still on your PC, which isn't certain.
- **Ink** (handwriting and drawing) isn't checked when a page comes back.

Claude tells you how many images, attachments or recordings didn't come back.

## How long copies are kept

Saved copies, section backups included, are kept for **30 days**, and the journal is kept under **2 GB** by removing the oldest copies first (but never the newest). Both limits can be changed in OneNote MCP's settings file, `settings.json`, in a folder named `.onenote-mcp` in your Windows user folder (`C:\Users\<your name>\.onenote-mcp`, written `%USERPROFILE%\.onenote-mcp`). For example, to keep copies 14 days and under 1 GB:

```json
{
  "schemaVersion": 1,
  "journal": { "retentionDays": 14, "maxSizeMB": 1024 }
}
```

Only change it yourself; Claude is told never to edit it. A mistake in that file turns writing off until it's fixed (see [Troubleshooting](/troubleshooting/#the-settings-file-is-broken)).

## The journal holds copies of your notes

The journal is a folder on your PC (`journal` inside the `.onenote-mcp` folder above, unless you moved it), and it holds **copies of what was on your pages**: text, images, attachments and recordings, and section backups. Copies from password-protected sections are encrypted for your Windows account, so another account on the PC, or someone with a copy of the disk, can't read them. Programs running as you can, though, and a section backup isn't encrypted at all, which is one reason a password-protected section can't be deleted for good.

To remove the journal along with everything else OneNote MCP keeps, see [Your notes and privacy](/privacy/).

## Where this was tried

Bringing back a page from the journal (into its own section, into a "Recovered" section, and with its attachments) was tried in Claude Code in November 2026, and deleting for good in December 2026. Nothing about these was recorded as tried separately in the Claude desktop app.
