---
title: 'Findings: do font colours shift lighter on the first write?'
type: 'spike-findings'
findings_for: '53'
date: '2026-12-03'
status: 'final'
machine: 'Dev server built from the backlog 52 branch (the code merged as PR 202); OneNote desktop build: see Notes.'
---

# Findings: do font colours shift lighter on the first write?

## Answer

**It's OneNote's dark page background.** While OneNote shows pages on a dark background, a write that sends a coloured line can store another colour: `color:#538135` was stored as `#7BB955`, and so was a restore, which writes the same way. Some colours get lighter, some darker, and some are kept. With a light background the same writes kept `#538135`. The change is stored on the page: switching back to light doesn't undo it, and later writes keep the changed colour. All measured.

- **What decides it (measured):** OneNote's page-background switch, not the page's own colour. The background is dark when Office's `UI Theme` is 4 (Black), or 6 (Use system setting) with Windows apps dark, and `DarkModeCanvasLightsOn` isn't 1. OneNote reads that value at each write.
- **The fix (Phill's decision):** the server sets `DarkModeCanvasLightsOn` to 1 for the write call only and puts it back, with a crash marker and a setting to turn it off (ticket 59). When the written page is on screen, OneNote leaves the rewritten box drawn white; the server then shows another page and comes back (ticket 62).
- **The read-back of `update_page_content` flags a changed colour** as `readBackDiffers` on the `style` attribute, worded "OneNote didn't apply the attribute style", which is wrong for this case. This holds only for a colour on the OE's `style`: colours inside the text (span HTML) aren't compared, so a span colour that changes gives no warning.
- **A restore changes it silently.** `restore_from_journal` re-reads only to check binaries (`RestoreFromJournalUseCase`, `RestoredPage.Lost`). It doesn't compare styles, so a dark-background restore gives no warning (ticket 61).

**Side finding:** OneNote stores `#FF0000` as `red` and `#000000` as `black` in both modes, and `#FFFFFF` as `white` (dark only measured). The read-back compares the `style` text exactly (`PageWriteCheck.CompareAttributes`), so it warns `readBackDiffers` for these, though the colour is the same (ticket 60).

All measured 2026-12-03 on `MCP Test Throwaway Content`. The first runs were one per mode, dark first; the follow-up below added the colour map, the page-background switch and the switch around writes. Phill switched OneNote's settings by hand (which ones: see Notes and Follow-up).

## Measurements

Each line was styled on the OE: `style="font-family:Aptos;font-size:11.0pt;color:#…"`.

| Mode | Run | What was sent | Sent | Read back | Warning |
|---|---|---|---|---|---|
| dark | 1 | Run › Text and Styles, the coloured box resent as read | `#538135` | `#7BB955` | `readBackDiffers` (style) |
| dark | 1 | the same box resent again | `#7BB955` | `#7BB955` | none |
| dark | 2 | new page "Backlog 53 check (dark)", line 1 | `#538135` | `#7BB955` | `readBackDiffers` |
| dark | 2 | same page, line 2 | `#FF0000` | `red` | `readBackDiffers` |
| dark | 2 | same page, line 3 | `#000000` | `black` | `readBackDiffers` |
| dark | 2 | same page, line 4 | `#7BB955` | `#7BB955` | none |
| dark | 3 | restore of run 1's first journal entry (holds `#538135`) | `#538135` | `#7BB955` | none (restore doesn't compare styles) |
| light | 2 | new page "Backlog 53 check (light)", line 1 | `#538135` | `#538135` | none |
| light | 2 | same page, line 2 | `#FF0000` | `red` | `readBackDiffers` |
| light | 2 | same page, line 3 | `#000000` | `black` | `readBackDiffers` |
| light | 2 | same page, line 4 | `#7BB955` | `#7BB955` | none |
| light | 3 | restore of the same entry | `#538135` | `#538135` | none |
| light | extra | the box from run 1 (already `#7BB955`) resent | `#7BB955` | `#7BB955` | none |

The ticket asked for light mode on the same page's first write. By the light run that box already held `#7BB955`, so the light-mode evidence for `#538135` is the new page (run 2) and the restore (run 3). The restore sends the same stored XML in both modes, so the comparison holds.

## What this means

- **Mechanism: unknown.** In the first runs one of four colours changed; in the follow-up 9 of 13 did, some lighter and some darker, and the rest were kept, OneMore's dark twin `#6CAA46` among them. For `#538135` → `#7BB955` hue and saturation stay and lightness rises (0.36 to 0.53, by our arithmetic, inferred); `#00B050` → `#7AFFB6` and `#FFC000` → `#FFE799` don't keep saturation. That fits neither OneMore's fixed palette table, which pairs `#538135` with `#6CAA46` (research note row 35), nor its inversion rule for other colours, which would give about 0.64 and turn black white. The ticket's Notes record OneMore's TechNote "Colors": stored colours are light-mode, and a colour entered in dark mode is stored converted.
- **Measured:** a lasting change to the page, made by a write or restore that sends the coloured line while the page background is dark. Because a sent box must list all its lines (`OeOmitted` otherwise), any edit to a box holding a coloured line sends that line. It hits an unchanged resend too: in run 1 nothing was changed, and the colour still changed.
- **Not measured:** colours in `one:QuickStyleDef fontColor`, highlight colours and table shading; writes that send other boxes of the same page; cloud notebooks; light mode first. (OneNote's own page-background switch was measured later: see Follow-up.)
- **Leftovers on the test notebook:** Run › Text and Styles' coloured box is now `#7BB955` for good, unlike Originals; re-running spike 46's matrix should re-copy it first. New pages to delete in Run: "Backlog 53 check (dark)", "Backlog 53 check (light)", "Backlog 53 follow-up", and the two restored copies of Text and Styles.

## Recommendation (for Phill)

Final state, after the follow-up and Phill's decisions (below):

1. **Fix it by switching the page background around the write** (ticket 59): set `DarkModeCanvasLightsOn` to 1 inside the STA call to `UpdatePageContent`, restore it in a `finally`, with a crash marker and a setting (on by default). Document it in the guide and in the `update_page_content` and `restore_from_journal` descriptions, including what happens with the setting off.
2. **Clear the white box on screen** (ticket 62): when the written page is on screen, show another page and come back. Needs an AD-11 exception.
3. **Compare colours by value in the read-back** (ticket 60): `red` = `#FF0000` doesn't warn, and the "didn't apply the attribute" wording names what changed. `red`, `black` and `white` were seen; which other names OneNote writes is unknown.
4. **A restore should compare styles too** (ticket 61), against the XML it sent, pairing lines by position (a restored page shares no IDs with what was sent).

Not covered by any ticket: colours inside the text (span HTML) aren't compared by the read-back or by restore (spine AD-7 compares attributes, not text).


## Follow-up (Phill asked whether there's a fix; Inbox, 2026-12-03)

All measured 2026-12-03, same notebook and server. For the first part Phill switched the Office Theme (File › Options › General), not the page background.

*Superseded:* the first idea was a guard (stop, ask or warn before a write in dark mode). It was dropped once the page-background switch was found: it would fire on most of Phill's daily edits, and the switch keeps the colours instead.

**Where the mode lives (registry snapshots before and after Phill's switch, compared):** one value changed, `HKCU\Software\Microsoft\Office\16.0\Common\UI Theme`, plus its roaming copy (`Common\Roaming\Identities\…\Settings\1186`). It was **6** during the dark runs, which Phill set as "Use system setting", with Windows apps dark (`HKCU\…\Themes\Personalize\AppsUseLightTheme` = 0). It was **7** in light mode ("Colorful"), and **4** after Phill chose dark explicitly ("Black"). Not measured: Dark Gray, White, a missing value, a policy key, high contrast. (OneNote's own page-background switch: measured below.)

**Colour map, dark mode (Black, 4), OE `style` colours sent on a new page "Backlog 53 follow-up":**

| Sent | Stored | | Sent | Stored |
|---|---|---|---|---|
| `#538135` | `#7BB955` | | `#404040` | `#565656` |
| `#1F4E79` | `#1F4E79` | | `#808080` | `#8F8F8F` |
| `#2E74B5` | `#2E74B5` | | `#00B050` | `#7AFFB6` |
| `#0070C0` | `#0071C2` | | `#FFC000` | `#FFE799` |
| `#C00000` | `#9C0000` | | `#6CAA46` | `#6CAA46` |
| `#7030A0` | `#642B91` | | `#FFFFFF` | `white` |
| `#833C0B` | `#602C06` | | | |

- Some colours get lighter, some darker (`#C00000`, `#7030A0` and `#833C0B` darker), and some are kept; `#FFFFFF` came back as `white`.
- Resending the stored colours changed nothing: each stored colour is kept as it is. With `#538135` → `#7BB955` and `#7BB955` → `#7BB955`, two inputs give one output.
- **So compensating looks unworkable (inferred, from 13 samples):** measured, `#538135` isn't kept when sent in dark mode. If every stored colour is kept on resend, as the 13 samples show, no input can come back as `#538135`. It concerns only colours that change; kept colours need nothing.

**Colours inside the text (span HTML):** also changed. A span covering the whole line was moved onto the OE's `style` and converted (`#538135` → `#7BB955`); a span covering part of a line stayed a span, converted the same way. So sending colours another way doesn't escape it.

**The page background decides it (measured).** With Office's theme still Black, Phill switched the page background to light (View › Switch Background). After that, `#538135`, `#00B050` and `#C00000` were all kept as sent. On a page whose own background colour was set to white (`PageSettings color="#FFFFFF"`), with the background still dark, they changed. So the page's own colour doesn't help; OneNote's dark-background switch does.

**Where the switch lives (registry snapshots before and after Phill's click):** one value changed, `HKCU\Software\Microsoft\Office\16.0\OneNote\General\DarkModeCanvasLightsOn`, from 0 to 1 (1 = page light).

**OneNote reads it live (measured, with Phill's OK).** The server's session set the value to 0, wrote `#538135`, and it was stored as `#7BB955`. It set the value back to 1, read it back as 1, and the next write kept `#538135`.

**OneNote's COM interface has nothing for this (checked).** The type library in ONENOTE.EXE (16.0.20625.20174) was read on this machine. Every member of `IApplication`, `Window`, `Windows` and the filing dialog was listed, and none is about a theme, a background or dark mode. The library also lists a newer page schema, `xs2026`, which is unrelated here.

**OneMore (read on GitHub `main`, 2026-12-03, by a research agent; not run):**
- `Helpers/Office/Office.cs` `IsBlackThemeEnabled` has the same detection: `UI Theme` (falling back to `Theme`); 4 (Black) is dark unless `DarkModeCanvasLightsOn` is set; 6 (System) is dark when `AppsUseLightTheme` is 0 and, as for 4, `DarkModeCanvasLightsOn` isn't set. Its comments list Colorful 0, Dark Gray 3, Black 4, White 5, System 6, so Dark Gray isn't treated as dark. We measured Colorful as 7 on this machine, not 0.
- `Commands/Edit/HighlightRotator.cs` compensates before a write in dark mode ("store what OneNote will invert into them", `ColorPalette.ToLight`). That fits our measurement that OneNote converts colours written while the page is dark, though OneMore's TechNote "Colors" says OneNote never rewrites the XML. Our measurement stands; the TechNote seems to describe only switching modes. OneMore compensates highlight colours; we concluded compensating looks unworkable for font colours. Highlights may behave differently: unmeasured.
- No setting or API flag that turns the conversion off was found.

**Switching around writes, watched by Phill (2026-12-03, Office Theme Black, page background dark):**
- The session set `DarkModeCanvasLightsOn` to 1, wrote one `#538135` line, and set it back to 0. It ran three tests (flicker, repaint, navigate), three cycles each, each cycle about 2 to 2.5 s with the light state (the whole tool call plus PowerShell); the value was read back as 0 at the end. The four redraw tries below each did one more cycle. Every line was stored as `#538135`. Only `#538135` was written under the server's switch.
- **Visible leftover:** on the page on screen, the box OneNote rewrote while the page was light stays drawn white after the switch back; the rest of the page stays dark. Moving to another page and back clears it (Phill's screenshots, not committed: they show private notebook names).
- **Tried, didn't clear it:** `RedrawWindow` on OneNote's window (RDW_INVALIDATE | ERASE | ALLCHILDREN | UPDATENOW), and `NavigateTo` the same page.
- **Redraw tries, watched by Phill (03:41–03:42 UTC):** after each light write, about 2.5 s later, the session sent OneNote's window one message: `WM_THEMECHANGED` (A), `WM_SETTINGCHANGE` "ImmersiveColorSet" (B), `WM_SYSCOLORCHANGE` (C), each by `SendMessageTimeout` to that window only. None cleared the leftover. Showing another page and coming back (D, two `NavigateTo` calls about 0.8 s apart) cleared it.
- **Not tried:** a page not on screen (no leftover expected, inferred); other OneNote windows; how far D moves the scroll position.
- Phill's priority (Inbox, 2026-12-03): exact colours come first.


## Decisions (Phill, Inbox, 2026-12-03)

- **Exact colours come first.** The fix: before each page write or restore, when OneNote's page background is dark, the server sets `DarkModeCanvasLightsOn` to 1 for the write call only, then puts it back, under the write lock. "Dark" means: Office `UI Theme` is 4, or 6 with Windows `AppsUseLightTheme` 0; and `DarkModeCanvasLightsOn` isn't 1. It's on by default, with a setting to turn it off, and a crash-safe way to put the value back (a marker the next start reads). Ticket 59.
- **The server now writes one of OneNote's registry settings.** That reverses this spike's own Boundary ("the spike doesn't change OneNote's settings"); the spike's registry writes were made with Phill's OK.
- **The white leftover:** when the written page is on screen in a OneNote window (`Window.CurrentPageId`), the server shows another page in that window and comes straight back. That's an exception to AD-11's "NavigateTo only when the user asks" and to CLAUDE.md's "Calls the user sees". Ticket 62.
- **Spine changes**, reviewed by Phill before the build: AD-7 (step 7 of a page write and of restore), AD-10 (a new settings key; the marker is a new shared file), AD-19 (`uninstall --purge` removes the marker), AD-11 (the bounce). Ticket 60 adds a read-back normalisation to AD-7.
- **Accepted unknowns**, carried into the tickets: theme 6 with the switch (only 4 was measured with it), how short a switch OneNote still picks up (measured windows were 2 to 2.5 s; the fix switches for the call only), the scroll position after a bounce, Dark Gray, White and a missing theme value.
- **Filed:** 59 (the switch, marker and setting, with docs), 60 (the read-back compares colours by value and fixes "didn't apply the attribute"), 61 (restore compares styles; lower priority since 59 covers restore's colours), 62 (the on-screen bounce).

## Notes

- OneNote desktop 16.0.20625.20174 (read from the running process, 2026-12-03).
- Dates are UTC; Phill's local date for these runs was 2026-12-02 (evening).

- Phill switched the Office Theme only (File › Options › General); "Use system setting" (dark, through Windows) for the first dark runs, "Colorful" for light, "Black" for the follow-up.
- The ticket's Notes say "Not recorded: whether the write warned `readBackDiffers`", but spike 46's findings record it (the Text and Styles rows).

## Compensation probe (2026-12-03, measured)

Phill asked whether sending a different colour could make OneNote store the wanted one. OneNote in dark mode (theme Black, `DarkModeCanvasLightsOn` 0, read before the run), registry not touched, three `update_page_content` writes to a new page "Backlog 53 compensation probe" in Run, each read back with `get_page_content`. One run each.

- **Only exact values on a fixed list are converted.** Off-by-one neighbours are stored as sent: `#538136`, `#548135`, `#538134`, `#C00001`, `#BF0000`, `#C10000`, `#375624`, `#00B051`, `#0070C1`, `#404041` were all kept. Darker or lighter neighbours too (`#4A7230`, `#44692B`, `#3E6024`, `#33521E`, `#2F4A1E`, `#27441D`, `#1E3311`, `#405E26`, `#CC0000` … `#FA0000`, `#E31A1A`, `#D42020` kept).
- **The list is OneNote's 70-swatch colour palette, plus a few others.** Of OneMore's TechNote table (70 light-palette and 70 dark-palette values, 136 distinct), 65 changed: every changed one is a light-palette swatch, except `#EDEBE9` (→ `black`). No dark-palette value changed. Outside the table, `#808080` → `#8F8F8F`, `#404040` → `#565656` (follow-up) and `#FF3F3F` → `#FF6363` changed.
- **The conversion isn't OneMore's drawing table.** `#538135` → `#7BB955` (table: `#6CAA46`), `#C00000` → `#9C0000` (table: `#FF6363`), `#FFC001` → `#F9AA76` (table: `#893A06`).
- **No input came back as `#538135` or `#C00000`.** Not one of the 136 table values, the 22 first-round or the 15 second-round colours.
- **Conclusion:** compensating can't reach a palette colour (measured for the two targets; inferred for the rest, since every converted output seen is a value outside the converted list). The colours the conversion hits are exactly the ones a user picks from OneNote's palette. A neighbour one step off is kept, but it isn't the exact colour, so it doesn't meet "exact colours come first". Backlog 59's switch stays the fix.

Round 1 (sent→stored): 538135→, 4A7230→4A7230, 44692B→44692B, 3E6024→3E6024, 375623→3B5E26, 33521E→33521E, 2F4A1E→2F4A1E, 27441D→27441D, 1E3311→1E3311, 405E26→405E26, 6CAA46→6CAA46, 7BB955→7BB955, C00000→9C0000, CC0000→CC0000, D00000→D00000, E00000→E00000, F00000→F00000, FA0000→FA0000, E31A1A→E31A1A, D42020→D42020, FF3F3F→FF6363, FF6363→FF6363.

Round 3 changes (sent→stored): FFFFFF→WHITE, 000000→BLACK, E7E6E6→E3E3E3, 44546A→2C3844, 5B9BD5→3C87CD, ED7D31→EF853E, E84C22→C63B15, FFC000→FFE799, 8064A2→4F3D66, 70AD47→9DCB80, 7F7F7F→707070, D0CECE→B1A9A9, D6DCE4→A2ACC3, DEEBF6→9AC6E5, FBE5D5→F3BB96, FADBD2→EF9A80, FFF2CC→FFEDB2, E5E0EC→AF9DC3, E2EFD9→C5E2BB, D8D8D8→B2B2B2, 595959→524F4C, AEABAB→9A9393, ADB9CA→7C7FAB, BDD7EE→8DC0E2, F7CBAC→F6B484, F5B7A6→EC8265, FEE599→FEEAA9, CCC1D9→9482B0, C5E0B3→C2E1AD, BFBFBF→DARKGRAY, 3F3F3F→171717, 757070→8A8585, 8496B0→617798, 9CC3E5→6FA7D8, F4B183→F1A56F, F1937A→ED6A45, FFD965→FFE8A3, B2A1C7→8667A2, A8D08D→BBD9A1, 3A3838→0D0D0D, 323F4F→101519, 2E75B5→276296, C55A11→D86213, B43512→7E250C, BF9000→FFD966, 5F497A→31253C, 538135→7BB955, 171616→201F1E, 222A35→040608, 1E4E79→14324D, 833C0B→602C06, 78230C→260803, 7F6000→FFC824, 3F3151→0B070D, 375623→3B5E26, C00000→9C0000, FFC001→F9AA76, FFFF00→FFDC75, 92D050→BBE292, 00B050→7AFFB6, 00B0F0→78FDFE, 0070C0→0071C2, 002060→00518A, 7030A0→642B91, EDEBE9→BLACK.

The page is left in Run for Phill to delete.
