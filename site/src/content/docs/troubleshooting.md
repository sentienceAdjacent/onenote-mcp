---
title: Troubleshooting
description: What to do when OneNote MCP reports a problem, from OneNote not running to a permission form that never appeared.
---

Each problem below says what you see, why it happens, and what to do. Claude usually tells you the same in its own words. The short names in `code` are what Claude or its tool messages may call the problem.

## OneNote isn't running

**You see:** Claude says OneNote is not running (`OneNoteNotRunning`).

**Why:** OneNote MCP works through the OneNote desktop app, and only while it is open in a window. It never starts OneNote by itself.

**What to do:** start OneNote and leave its window open (minimised is fine), then ask Claude to try again. If you've just closed OneNote and OneNote says it "is cleaning up" when you start it, wait a few seconds and try again. If you have only the "OneNote for Windows 10" app from the Microsoft Store, it won't work: you need the OneNote that comes with Microsoft 365.

## A dialog is open in OneNote

**You see:** Claude says a dialog is open in OneNote (`ModalDialogOpen`).

**Why:** while OneNote shows a box waiting for you (an options window, a sign-in, a message), it doesn't let other programs in.

**What to do:** go to OneNote, close the box, and ask Claude to try again.

Sometimes a box is open in OneNote while a change Claude is making doesn't finish, for example "The following section hasn't finished downloading" while moving a section. The box may be what held the change up. Then the change may have been made, partly made, or not made. Answer the box in OneNote, then ask Claude to check what happened before it tries again. When this box showed during a section move and Continue was pressed, OneNote left a copy of the section in the new place and the original where it was.

## "Run as administrator" mismatch

**You see:** everything hangs for about 30 seconds and then fails, or Claude says the server and OneNote run at different levels (`IntegrityMismatch`).

**Why:** Windows keeps programs started with "Run as administrator" apart from ordinary ones. If OneNote runs as administrator and Claude doesn't (or the other way round), they can't talk.

**What to do:** run both the normal way. Close OneNote and Claude, start them again without "Run as administrator", then try again. Retrying without restarting won't help.

## The section is locked

**You see:** Claude says a section is locked (`SectionLocked`).

**Why:** the section has a password and is locked in OneNote.

**What to do:** unlock it in OneNote, then ask Claude to try again. If it's already unlocked, OneNote's own setting may be keeping protected sections from add-ins: File > Options > Advanced > Passwords, "Enable add-in programs to access password protected sections when they are unlocked". Turn it on only if you want add-ins like this one to reach unlocked sections; Claude still needs [your permission](/permissions/#reading-a-password-protected-section) for each section.

## OneNote is busy

**You see:** Claude says OneNote is busy (`ComBusy`), or that a change from another chat may still be running.

**Why:** OneNote is busy (syncing, say), or another Claude chat is making a change. Only one change runs at a time on your PC, so a change waits, and is refused if it waits too long. Nothing was written.

**What to do:** wait a moment and ask again. If the message says another chat's change may still be running, it says how many minutes to wait at most; check that the page looks right before redoing anything.

## "Outcome unknown"

**You see:** Claude says it can't tell whether a change happened.

**Why:** OneNote stopped responding, disconnected or crashed in the middle of a change. The change may or may not have been made.

**What to do:** nothing special: Claude looks at the page first and tells you what it finds, and it never repeats a change by itself. If OneNote is stuck, close and restart it. If the change was made twice or half-made, you can [bring back the earlier version](/undo-and-recovery/).

## The page changed since Claude read it

**You see:** Claude says the page changed since it read it (`StaleWrite`).

**Why:** you or another program edited the page after Claude read it. To avoid overwriting that edit, nothing was written.

**What to do:** nothing: Claude reads the page again and redoes its change on the new version. If its change touches what was edited, it asks you first. To avoid this, don't edit a page while Claude is changing it.

## The permission question never appeared

**In the Claude desktop app:**

- The form puts its line in the chat's **message box**, under a "Use caution" note, and waits for you to **press Enter**. Until you send it, Claude doesn't know you answered.
- If the form doesn't appear within 30 seconds, ask Claude to try again: its next message also gives a command you can type in a terminal instead. The question stays open for 10 minutes, so a form that turns up late still works.
- Some desktop chats don't show the form at all ([#285](https://github.com/sentienceAdjacent/onenote-mcp/issues/285)). Use the app's **Code** tab instead, or the typed command below.
- If you added OneNote MCP as a **plugin** (under Settings > Plugins) rather than as an **extension**, the form doesn't show in a normal chat. Install the extension (see [Install in the Claude desktop app](/install/desktop-app/)).

**In Claude Code:**

- The question appears in the terminal where Claude Code runs, not in a separate window.
- A run with nobody watching (started from a script, say) can't show questions, so nothing is allowed. A Claude Code setting that answers questions automatically could answer it for you.

**In either app:** you can always give the permission with a typed command instead (see [Permissions](/permissions/#deleting-for-good-without-being-asked)).

## The settings file is broken

**You see:** writes stop working, and Claude says OneNote MCP's settings file is invalid (`SettingsInvalid`).

**Why:** `settings.json`, in a folder named `.onenote-mcp` in your Windows user folder (`C:\Users\<your name>\.onenote-mcp`, written `%USERPROFILE%\.onenote-mcp`), has a mistake in it, or was written by a newer version of OneNote MCP. While it's broken, writing is off, and permissions saved in it don't count.

**What to do:** if you edited the file, open it in Notepad and undo your change; Claude's message may say which part is wrong. If it was written by a newer version, update OneNote MCP. Claude is told never to edit this file for you. If two permissions in it clash, the remove command in [Permissions](/permissions/#seeing-and-removing-permissions) still runs and removes both.

## The journal can't be saved

**You see:** Claude says the change couldn't be saved to the recovery journal (`JournalFailed`), and nothing was changed.

**Why:** every change saves a copy first, and that failed: the journal's folder is missing, can't be written to, or its drive is full.

**What to do:** free up space on the drive, or check the folder (`journal` inside the `.onenote-mcp` folder in your Windows user folder, `C:\Users\<your name>\.onenote-mcp\journal`, unless you moved it), then try again.

## Images are missing

**You see:** Claude says an image isn't available.

**Why:** in a notebook stored online, OneNote often doesn't download images until you look at the page.

**What to do:** in OneNote, turn on File > Options > Sync > "Download all files and images", or ask Claude to show the page in OneNote, which downloads its images, then ask it to read the page again. The rest of the page is read fine either way.

## Search doesn't find a new page

**You see:** a page you know is there isn't in Claude's search results.

**Why:** search relies on Windows' index, which can take a while to catch up with new pages, and a notebook that's still syncing can be incomplete.

**What to do:** ask Claude to look through the section instead of searching, or try again later or with other words. A search that finds nothing doesn't mean the page doesn't exist.

## The page background stayed light

**You see:** OneNote shows pages on a light background after Claude changed a page, though you use a dark one; or a page looks white until you move away and back.

**Why:** when OneNote shows pages on a dark background, it changes colours that a change sends. So for each page change, OneNote MCP briefly switches OneNote to a light page background, then back. Sometimes it can't switch back, or OneNote doesn't redraw the page.

**What to do:** in OneNote, choose View › Switch Background. For a page that looks white, go to another page or section and back. To stop the switching (colours may then change on a dark background): in Claude Code, run `/plugin configure onenote-com-mcp` and turn off "Keep colours on a dark page background"; in the Claude desktop app, turn off that switch on the extension's Configure page (Settings > Desktop app > Extensions).

## No OneNote tools after installing

**In the Claude desktop app:**

- **Quit the app fully and start it again** after installing. Closing the window isn't enough.
- Check that it's installed as an **extension**, in **Settings > Desktop app > Extensions**, and switched on. A plugin added under Settings > Plugins doesn't give a normal chat the OneNote tools.
- Double-clicking the downloaded file doesn't install it: drag it onto the Extensions page.

**In Claude Code:**

- **Restart Claude Code** after installing.
- If you had the older plugin named `onenote`, remove it first (see [Install in Claude Code](/install/claude-code/)), so the two don't run side by side.

## A newer version is out

**You see:** Claude mentions, once, that a newer version of OneNote MCP is available.

**Why:** once a day, each copy of OneNote MCP asks GitHub whether a newer release is out. It sends no notes and nothing about you beyond what any web request shows. Nothing is downloaded or installed.

**What to do:** update when it suits you. In Claude Code, run `/plugin marketplace update sentienceadjacent`. In the Claude desktop app, download the new extension from the [releases page](https://github.com/sentienceAdjacent/onenote-mcp/releases) and install it as before. To turn the notice off: in Claude Code, `/plugin configure onenote-com-mcp` and turn off "Check for updates"; in the Claude desktop app, turn off that switch on the extension's Configure page.

## Still stuck?

[Report a bug](/send-a-report/). Say what you asked Claude, what it said, and which app you use, but don't paste anything from your notes: reports are public. See the [open bugs](/bugs/) first: yours may already be there.
