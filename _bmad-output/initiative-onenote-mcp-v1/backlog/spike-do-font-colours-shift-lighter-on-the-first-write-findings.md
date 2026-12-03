---
title: 'Findings: do font colours shift lighter on the first write?'
ticket: '53'
date: '2026-12-03'
status: 'draft'
machine: 'Dev server built from the backlog 52 branch (the code merged as PR 202); OneNote desktop build: see Notes.'
---

# Findings: do font colours shift lighter on the first write?

## Answer

**It's dark mode.** With Office's theme dark, a write that sends a coloured line can store another colour: `color:#538135` was stored as `#7BB955`, and so was a restore, which writes the same way. The follow-up (below) shows some colours get lighter, some darker, and some are kept. With the theme light, the same writes kept `#538135`. Dark was measured twice (theme "Use system setting", then "Black"), light once. The change is stored on the page: switching back to light mode doesn't undo it, and later writes keep the lighter colour.

- **The read-back of `update_page_content` flags it** as `readBackDiffers` on the `style` attribute, worded "OneNote didn't apply the attribute style", which is wrong for this case.
- **A restore changes it silently.** `restore_from_journal` re-reads only to check binaries (`RestoreFromJournalUseCase`, `RestoredPage.Lost`). It doesn't compare styles, so a dark-mode restore gives no warning.

**Side finding:** in both modes OneNote stores `#FF0000` as `red` and `#000000` as `black`. The read-back compares the `style` text exactly (`PageWriteCheck.CompareAttributes`), so it warns `readBackDiffers` for these two, though the colour is the same.

All measured 2026-12-03 on `MCP Test Throwaway Content`, local, one run per mode, dark first. Phill switched OneNote between the modes (which setting: see Notes).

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
- **Measured:** a lasting change to the page, made by a write or restore that sends the coloured line while Office's theme is dark. Because a sent box must list all its lines (`OeOmitted` otherwise), any edit to a box holding a coloured line sends that line. It hits an unchanged resend too: in run 1 nothing was changed, and the colour still changed.
- **Not measured:** colours in `one:QuickStyleDef fontColor`, highlight colours and table shading; writes that send other boxes of the same page; cloud notebooks; light mode first; OneNote's own page-background switch (View tab).
- **Leftovers on the test notebook:** Run › Text and Styles' coloured box is now `#7BB955` for good, unlike Originals; re-running spike 46's matrix should re-copy it first. New pages to delete in Run: "Backlog 53 check (dark)", "Backlog 53 check (light)", "Backlog 53 follow-up", and the two restored copies of Text and Styles.

## Recommendation (for Phill)

1. **Document it** in the guide and `update_page_content`'s description: with Office's theme dark, OneNote changes some colours a write sends, a restore included. Until there's a fix, don't write to a box that holds a coloured line while the theme is dark (inferred from these runs).
2. **File a bug for the side finding:** the read-back should compare colours by value, so `red` = `#FF0000` doesn't warn. `red`, `black` and `white` were seen; which other names OneNote writes is unknown. The warning's "didn't apply the attribute" wording is wrong for both cases.
3. **A restore should compare styles too**, so a colour change isn't silent (a bug, or part of the fix below). It's more than reusing the read-back: a restored page shares no IDs with what was sent (`RestoredPage.Lost`), so lines must be paired by position.
4. **Fix: a guard, most likely** (see Follow-up; Phill asked for a fix, which goes beyond the ticket's three choices). The Office theme can be read; whether it decides the change in every case is unmeasured. Compensating looks unworkable, and span colours don't escape. Not considered yet: sending colours through `QuickStyleDef fontColor`. Phill picks how the guard behaves, after a check of the page-background switch.


## Follow-up (Phill asked whether there's a fix; Inbox, 2026-12-03)

All measured 2026-12-03, same notebook and server. Phill switched the Office Theme (File › Options › General), not the page background.

**Where the mode lives (registry snapshots before and after Phill's switch, compared):** one value changed, `HKCU\Software\Microsoft\Office\16.0\Common\UI Theme`, plus its roaming copy (`Common\Roaming\Identities\…\Settings\1186`). It was **6** during the dark runs, which Phill set as "Use system setting", with Windows apps dark (`HKCU\…\Themes\Personalize\AppsUseLightTheme` = 0). It was **7** in light mode ("Colorful"), and **4** after Phill chose dark explicitly ("Black"). Not measured: Dark Gray, White, a missing value, a policy key, high contrast, and OneNote's own page-background switch (View tab).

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
- **So compensating looks unworkable (inferred):** measured, `#538135` isn't kept when sent in dark mode. If every stored colour is kept on resend, as the 13 samples show, no input can come back as `#538135`. It concerns only colours that change; kept colours need nothing.

**Colours inside the text (span HTML):** also changed. A span covering the whole line was moved onto the OE's `style` and converted (`#538135` → `#7BB955`); a span covering part of a line stayed a span, converted the same way. So sending colours another way doesn't escape it.

**The page background decides it (measured).** With Office's theme still Black, Phill switched the page background to light (View › Switch Background). After that, `#538135`, `#00B050` and `#C00000` were all kept as sent. On a page whose own background colour was set to white (`PageSettings color="#FFFFFF"`), with the background still dark, they changed. So the page's own colour doesn't help; OneNote's dark-background switch does.

**Where the switch lives (registry snapshots before and after Phill's click):** one value changed, `HKCU\Software\Microsoft\Office\16.0\OneNote\General\DarkModeCanvasLightsOn`, from 0 to 1 (1 = page light).

**OneNote reads it live (measured, with Phill's OK).** The server's session set the value to 0, wrote `#538135`, and it was stored as `#7BB955`. It set the value back to 1, read it back as 1, and the next write kept `#538135`.

**OneNote's COM interface has nothing for this (checked).** The type library in ONENOTE.EXE (16.0.20625.20174) was read on this machine. Every member of `IApplication`, `Window`, `Windows` and the filing dialog was listed, and none is about a theme, a background or dark mode. The library also lists a newer page schema, `xs2026`, which is unrelated here.

**OneMore (read on GitHub `main`, 2026-12-03, by a research agent; not run):**
- `Helpers/Office/Office.cs` `IsBlackThemeEnabled` has the same detection: `UI Theme` (falling back to `Theme`); 4 (Black) is dark unless `DarkModeCanvasLightsOn` is set; 6 (System) is dark when `AppsUseLightTheme` is 0. Its comments list Colorful 0, Dark Gray 3, Black 4, White 5, System 6, so Dark Gray isn't treated as dark.
- `Commands/Edit/HighlightRotator.cs` compensates before a write in dark mode ("store what OneNote will invert into them", `ColorPalette.ToLight`). That fits our measurement that OneNote converts colours written while the page is dark, though OneMore's TechNote "Colors" says OneNote never rewrites the XML. Our measurement stands; the TechNote seems to describe only switching modes.
- No setting or API flag that turns the conversion off was found.

**Switching around writes, watched by Phill (2026-12-03, Office Theme Black, page background dark):**
- The session set `DarkModeCanvasLightsOn` to 1, wrote one `#538135` line, and set it back to 0. It did three cycles per test, each about 2 to 2.5 s with the light state (the whole tool call plus PowerShell), and the value was read back as 0 at the end. Every line was stored as `#538135`.
- **Visible leftover:** on the page on screen, the box OneNote rewrote while the page was light stays drawn white after the switch back; the rest of the page stays dark. Moving to another page and back clears it (Phill's screenshots, not committed: they show private notebook names).
- **Tried, didn't clear it:** `RedrawWindow` on OneNote's window (RDW_INVALIDATE | ERASE | ALLCHILDREN | UPDATENOW), and `NavigateTo` the same page.
- **Redraw tries, watched by Phill (03:41–03:42 UTC):** after each light write, about 2.5 s later, the session sent OneNote's window one message: `WM_THEMECHANGED` (A), `WM_SETTINGCHANGE` "ImmersiveColorSet" (B), `WM_SYSCOLORCHANGE` (C), each by `SendMessageTimeout` to that window only. None cleared the leftover. Showing another page and coming back (D, two `NavigateTo` calls about 0.8 s apart) cleared it.
- **Not tried:** a page not on screen (no leftover expected, inferred); other OneNote windows; how far D moves the scroll position.
- Phill's priority (Inbox, 2026-12-03): exact colours come first.

**Earlier conclusion, now superseded by the above: a guard.** Before a page write or a restore that carries colours, the server reads Office's theme (and, for "Use system setting", Windows' app setting), and in dark mode it stops, asks or warns. Its cost: Phill runs dark mode daily, and any edit to a box holding a coloured line would trigger it, even where the colour is kept. "Carries colours" still needs defining (OE `style`, spans, `QuickStyleDef fontColor`, highlights, shading). Unmeasured for the guard: Dark Gray, White, the page-background switch, and whether OneNote picks up a theme change without a restart (Phill's switches took effect without one, as far as the runs show; not checked directly).

## Decisions (Phill, Inbox, 2026-12-03)

- **Exact colours come first.** The fix: before each page write or restore, when OneNote would change colours (Office `UI Theme` 4, or 6 with Windows `AppsUseLightTheme` 0, and `DarkModeCanvasLightsOn` not 1), the server sets `DarkModeCanvasLightsOn` to 1 for the write call only, then puts it back, under the write lock. It's on by default, with a setting to turn it off, and a crash-safe way to put the value back (a marker the next start reads).
- **The white leftover:** when the written page is on screen in a OneNote window (`Window.CurrentPageId`), the server shows another page in that window and comes straight back. That's an exception to AD-11's "NavigateTo only when the user asks", which the spine must record. Scroll position: not measured.
- **To file:** (1) the dark-mode fix above, with its docs; (2) the read-back compares colours by value (`red`, `black`, `white`) and fixes "didn't apply the attribute"; (3) restore compares styles, lower priority since (1) covers restore's colours.

## Notes

- OneNote desktop 16.0.20625.20174 (read from the running process, 2026-12-03).
- Dates are UTC; Phill's local date for these runs was 2026-12-02 (evening).

- Phill switched the Office Theme only (File › Options › General); "Use system setting" (dark, through Windows) for the first dark runs, "Colorful" for light, "Black" for the follow-up.
- The ticket's Notes say "Not recorded: whether the write warned `readBackDiffers`", but spike 46's findings record it (the Text and Styles rows).
