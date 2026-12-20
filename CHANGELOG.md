# Version history

## 0.5.0 — December 20, 2026

- **Change an element already placed**: select it, then pick a color or a thickness, and it takes it (Ctrl+Z puts it back; dragging the color wheel makes a single undo step). Arrows, lines, rectangles, ellipses, blurs and spotlights get handles: drag one to reshape the element. A double-click on a text types it again, in place.
- **Timer**: "3 s", "5 s" and "10 s" in the bar before the capture, Kadr's icon menu and a new "Capture avec retardateur" shortcut (none by default). A countdown at the bottom of the screen, absent from captures and never taking the keyboard, with "Maintenant" and cancel; then the capture screen opens on what was opened meanwhile. The delay is in Settings > Capture and video.
- **Videos and GIFs in the history**: those kept from the editor show next to the captures, with their first frame, length and size. "Tout · Captures · Vidéos et GIF" filter; "Copier la vidéo" copies the file (it pastes into Discord, a conversation or a folder).
- **Annotate a capture again**: "Annoter" in the history opens it in the capture screen, at its real size, centered on the monitor under the mouse. Everything works as after a capture; the area can be cropped but not enlarged, and the result joins the history next to the original.

## 0.4.2 — December 19, 2026

- Same app as 0.4.1, which it replaces. A Kadr 0.4.1 that checks for updates offers it at its next startup.

## 0.4.1 — December 19, 2026

- **The keyboard works as soon as the capture screen opens**: opened by a shortcut, Kadr did not always get the Windows foreground, and Ctrl+A (full screen), Esc, Enter… went to the previous window until a click. Kadr now takes the keyboard right away; so do the Settings and the history.
- **Updates**: once, when Kadr starts with the PC, it checks GitHub for a newer version. A window offers it with what's new: "Mettre à jour" downloads the installer, verifies its digest (SHA-256 provided by GitHub), updates Kadr without losing anything, then restarts it. "Plus tard" (offered again at the next startup) or "Ignorer cette version". Setting in About, with "Vérifier maintenant". This is Kadr's only connection to the Internet.
- **Every shortcut works**: they now go through Kadr's keyboard hook, reinstalled every 5 seconds, before the apps listening to the keyboard (Discord, mouse or gaming software…). Ctrl+Alt+S was swallowed this way before reaching Kadr.
- **Shift+Print Screen** (full screen) recognized even with keyboards that send a fake Shift release right before Print Screen.
- **Shortcut lights and test** (Settings > Shortcuts): green, Kadr owns the shortcut; orange, another app also reserved it and Kadr goes first; red, it does not work. "Tester les raccourcis" shows the combination received without running anything.
- **Notification area icon**: a click opens the menu (Settings, history, captures…), a right click starts an area capture.
- **File names**: `Photo_19-12-2026_14-32.png`, `Vidéo_19-12-2026_14-32.mp4`, `GIF_19-12-2026_14-32.gif` by default, then "(2)", "(3)" within the same minute. The template is editable (Settings > General): `{type}`, `{jour}`, `{mois}`, `{année}`, `{heure}`, `{minute}`, `{seconde}`, `{an}`, `{nom-du-jour}`, `{nom-du-mois}`, with ready-made templates (including "year first", which sorts well by name), editable Photo, Vidéo and GIF words, and a preview.
- Each received shortcut is written to Kadr's log, along with the capture mode opened.
- Builds carry no machine-specific path any more, and no separate debug file is shipped.
- License: all rights reserved.

## 0.4.0 — December 9, 2026

- **Spotlight** (S key): everything is dimmed except the drawn area; several spotlights light their areas together. Drawing inside stays free, its edge is grabbed to move it.
- **Bubble loupe** (G key): a detail magnified three times in a bubble linked to where it comes from by a line. Drag from the detail to where the bubble should go, or a single click places it next to it. Dragging the bubble moves it alone, dragging the small circle changes the magnified detail. Its size follows the chosen thickness. Blurs and masks placed on the detail also show in the bubble: nothing masked reappears enlarged.
- **Clicks and shortcuts in videos and GIFs**: a yellow ring at each click (red for a right click), a dot while the button stays down, and shortcuts (Ctrl+C, Alt+Tab, Enter…) drawn as keys at the bottom of the frame. Letters typed alone are never shown (passwords). Two toggles in Settings > Capture and video.
- Blurs stay below the drawings: an arrow placed on a blurred area stays visible.

## 0.3.1 — December 9, 2026

- **Lines following the mouse can be turned off**: the two long lines, horizontal and vertical, shown while drawing the area can be removed (Settings > Capture and video). The magnifier stays.

## 0.3.0 — December 9, 2026

- **Video and GIF editor**: at the end of a recording, a window shows the preview and a filmstrip. Two handles (or "3 s · 5 s · 10 s") keep only an excerpt.
- **Copy without saving, or delete**: "Copier" puts the excerpt on the clipboard without storing anything in Videos\Kadr; "Supprimer" discards the recording. "Après un enregistrement" setting: open the editor, save directly or copy only.
- **1.9 MB installer instead of 72 MB**: Kadr uses Microsoft's .NET 10; when it is missing, the installer downloads it from Microsoft, verifies its signature and installs it.
- **Settings without taking a capture**: launching Kadr again from the Start menu (or the Desktop) opens its Settings. At Windows startup, Kadr stays quiet.
- **Area without a border** (option): only the handles mark the chosen area.
- Video encoded and read back by Media Foundation; exact GIF durations (no more rounding drift).

## 0.2.1 — December 7, 2026

- **Bar before the capture**: at the bottom of the screen, before the area is even drawn: area, scrolling, video, GIF, automatic window selection, full screen and Settings.
- **Print Screen and Win+Shift+S reserved for Kadr**: both keys open Kadr and no longer reach the Windows Snipping Tool, ShareX or Lightshot (each can be turned off in Settings > General).
- **Settings everywhere**: Ctrl+Alt+P from anywhere, Ctrl+, in the capture screen, and a real gear as icon.
- **Movable elements**: arrows, lines, rectangles, ellipses, texts, numbers and blurs can be moved with the mouse (Delete to remove, Ctrl+Z to undo).
- **Free colors**: color wheel with a brightness slider, hex code, eyedropper (I key) and recent colors.
- **Automatic window selection** can be turned on or off (W key or Settings > Capture).
- **Finer masking**: spots markers (@, +33, +XX, "Tél. :", "Mot de passe :", "N° de sécu :"…), social security numbers (check key verified), IP addresses and login ids; addresses split into pieces and digits skipped by the Windows OCR are masked entirely, to the pixel, without spilling onto neighboring words.
- **Recording**: a clearly visible "Terminer" button and a real pause icon.

## 0.2.0 — December 7, 2026

- **Mac-style interface**: windows with traffic lights on a Mica background (Windows 11), frosted glass bars in the capture screen, rounded menu and notifications, macOS-like Settings.
- **Themes**: light, dark or like Windows, and an accent color of your choice (8 colors, the Windows one, or a hex code).
- **Settings**: from the icon menu, the capture screen (gear button or Ctrl+,) or the installer.
- **Editable shortcuts**, and Print Screen going before ShareX, Lightshot or the Snipping Tool even when they use it.
- **Automatic masking**: e-mails, API keys, passwords, bank cards and IBANs pixelated before copying (M key in the capture screen).
- **Scrolling capture**: Kadr scrolls a page or a conversation and stitches a single image.
- **MP4 video and GIF** of a screen area.
- **Recipes**: actions chained after the capture (mask, Mac-style beautify, copy, save, read the text, pin).
- **Installer**: updates Kadr in place when it is already installed, and offers to uninstall other capture apps.

## 0.1.0 — December 6, 2026

- First version: area capture on a frozen screen, direct annotation, copy and save, local OCR, pins and capture history with search in the text.
- Self-contained installer (nothing else to install on Windows 10 and 11).
