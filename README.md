<p align="center"><img src="docs/icone.png" width="96" alt="Kadr icon"></p>

<h1 align="center">Kadr</h1>

<p align="center"><b>Screenshots for Windows, Lightshot style, only better.</b><br>
Press Print Screen, draw the area, annotate on the frozen screen, press Enter: it's copied.</p>

<p align="center"><a href="../../releases/latest"><b>Download the installer</b></a> · Windows 10 (2004+) and 11 · works offline</p>

![Annotating right on the frozen screen](docs/annotation.png)

Captures, recognized text and settings stay on the PC. Kadr only connects to the Internet to check GitHub for a newer version (setting in About). The app itself is in French.

## Features

- **Instant capture**: Print Screen (or Win+Shift+S) freezes the screen; a bar offers area, scrolling, video, GIF, full screen and Settings. Click without dragging: the window under the mouse.
- **In-place annotation**: pen, line, arrow, rectangle, ellipse, highlighter, text, numbers, blur, **spotlight** (everything is dimmed except the area that matters) and **bubble loupe** (a detail magnified three times in a bubble linked to where it comes from). Every element can be moved with the mouse, reshaped by its handles (ends of an arrow or a line, corners of a shape, a blur or a spotlight), deleted (Delete) and undone (Ctrl+Z). Once placed, it still takes a new color or thickness: select it, then pick one. A double-click on a text types it again.
- **Free colors**: swatches, color wheel, hex code, eyedropper (I) and recent colors.
- **Automatic masking of sensitive info**: e-mails, phone numbers, passwords, API keys, bank cards, IBANs, social security numbers, IP addresses… pixelated before copying, to the pixel.
- **Scrolling capture**: a whole page or conversation in a single image.
- **MP4 video and GIF** of a screen area, with an **editor** at the end: keep only an excerpt (two handles, or "3 s · 5 s · 10 s"), **copy without saving**, save, or delete. **Visible clicks and shortcuts**: a ring at each click, Ctrl+C or Enter drawn as keys at the bottom of the frame (never letters typed alone).
- **Timer**: 3, 5 or 10 s to open a menu or hover what should show, from the bar before the capture, Kadr's icon menu or a shortcut. A countdown at the bottom of the screen, with "Maintenant" and cancel; it never takes the keyboard, so an open menu stays open.
- **Text from the image** (local OCR), **pins** always on top, **capture history** with search in the text. It also lists the videos and GIFs kept from the editor ("Copier la vidéo" pastes the file into Discord or a folder), and "Annoter" opens a capture again in the capture screen to add to it, the original staying as it was.
- **Recipes**: actions chained after the capture (mask, Mac-style beautify, copy, save, read the text, pin).
- **macOS-style interface**: Mica, frosted glass, light or dark theme, accent color of your choice or the Windows one.
- **Print Screen and Win+Shift+S reserved for Kadr**, editable shortcuts, with a **light** per shortcut and a **test** that shows the combination received. **Settings without taking a capture**: click Kadr's icon (hidden icons), Ctrl+Alt+P, or launch Kadr again from the Start menu. Right click on the icon: area capture.
- **One-click updates**: once, when Kadr starts with the PC, it checks GitHub for a newer version and opens a window with what's new. "Mettre à jour" downloads the installer, verifies its SHA-256 digest and updates Kadr without losing anything.
- **File names your way**: `Photo_19-12-2026_14-32.png`, `Vidéo_…mp4`, `GIF_…gif` by default; free template with `{type}`, `{jour}`, `{mois}`, `{année}`, `{heure}`, `{minute}`, `{seconde}`, `{nom-du-jour}`…, ready-made templates and a preview (Settings > General).
- **Clean capture screen** if you prefer: area without a border (only its handles mark it) and without the long lines following the mouse (Settings > Capture and video).

| Recording editor | Automatic masking |
| --- | --- |
| ![Keep an excerpt, copy without saving, or delete](docs/montage.png) | ![Sensitive info masked in a conversation](docs/masquage-messages.png) |

| Spotlight and bubble loupe | Clicks and shortcuts in a video |
| --- | --- |
| ![The lit total, its amount magnified in a bubble](docs/projecteur-loupe.png) | ![A click and Ctrl+C drawn into the recording](docs/clics-touches.png) |

| Colors and eyedropper | Settings |
| --- | --- |
| ![Color wheel, hex code and eyedropper](docs/couleurs.png) | ![Privacy settings](docs/reglages-confidentialite.png) |

The version history is in [CHANGELOG.md](CHANGELOG.md).

## Install Kadr

Download `Kadr-Setup-0.5.0.exe` (2 MB) from the [Releases](../../releases/latest) and run it. Windows 10 (version 2004 or later) or Windows 11 is required.

Kadr relies on the **.NET 10 Desktop Runtime**, Microsoft's component for modern Windows apps. When it is missing, the installer downloads it from Microsoft (about 60 MB, once), checks that the file carries Microsoft's signature, then installs it (Windows asks for administrator rights). Kadr itself only connects to the Internet to check for updates.

- **First installation**: Introduction, Destination, Settings (Print Screen, startup, Desktop, appearance and accent), Other apps if needed, Installation.
- **Kadr already installed**: the wizard finds it (Settings > Apps entry, folder recorded by the last installation, usual folders, or a running installed Kadr) and **updates it in place**: no folder choice, never a second installation. It shows the installed and the new version, keeps the settings, and removes files that are no longer needed. "Personnaliser…" lets you review the settings.
- **Other capture apps** (ShareX, Lightshot, Greenshot, Snagit, PicPick…): the wizard lists them and offers to uninstall them one by one, toggles off by default. Their own uninstall program opens, then the wizard checks that they are gone.
- **Print Screen and Win+Shift+S always open Kadr**: the Windows Snipping Tool loses both keys, and Kadr goes before other apps thanks to a keyboard hook, even if they reserved them. Only windows running as administrator keep these keys.

Uninstalling (Settings > Apps) removes only the files put there by the installation, restores the Windows Print Screen setting as it was, and leaves captures and videos.

For a deployment without any window:

```powershell
.\Kadr-Setup-0.5.0.exe --quiet --launch
```

Options: `--dir "D:\Tools\Kadr"`, `--no-default`, `--no-startup`, `--desktop`, `--no-runtime` (do not install .NET 10). A silent update keeps the appearance chosen in Kadr. The installation log is in `%TEMP%\Kadr-Setup.log`.

## Run Kadr from the code

The .NET 10 SDK is required.

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows\Kadr.exe
```

To rebuild the installer (output in `dist\`):

```powershell
powershell -ExecutionPolicy Bypass -File build-installer.ps1
```

Builds carry no machine-specific path: sources are mapped to neutral roots and the debug symbols are embedded in `Kadr.dll`.

## Shortcuts

Every global shortcut can be changed in Settings > Shortcuts. Each one has a light: green, Kadr owns it; orange, another app also reserved it and Kadr goes first; red, it does not work. "Tester les raccourcis" shows the combination received without running anything.

| Shortcut (default) | Effect |
| --- | --- |
| Print Screen, Win+Shift+S (or Ctrl+Alt+K) | Area capture |
| Ctrl+Print Screen | Capture the last area again |
| Shift+Print Screen | Full screen (the one under the mouse) |
| Ctrl+Alt+S | Scrolling capture |
| Ctrl+Alt+R / Ctrl+Alt+G | Record a video / a GIF (again to stop) |
| Ctrl+Alt+P | Settings (or launch Kadr again from the Start menu) |
| None (to choose) | Capture with the timer (again to cancel) |

In the capture screen:

| Key | Effect |
| --- | --- |
| Click without dragging | Captures the window under the mouse (if automatic selection is on) |
| W | Turns automatic window selection on or off |
| Shift / Alt while drawing | Square or ratio / draw from the center |
| Ctrl+A | Full screen (the one under the mouse) |
| Arrows (Shift: ×10) | Moves the area to the pixel |
| V P L A R E H T N S G B | Move, pen, line, arrow, rectangle, ellipse, highlighter, text, number, spotlight, bubble loupe, blur |
| Drag an element | Moves it (arrow, line, shape, text, number, blur, spotlight by its edge); for a loupe: the bubble alone, the small circle to change the detail, the line to move everything |
| Drag a handle of an element | Reshapes it (ends of an arrow or a line, corners of a rectangle, an ellipse, a blur or a spotlight) |
| Color or thickness, an element selected | Applies to that element (Ctrl+Z puts it back) |
| Double-click a text | Types it again |
| Delete | Deletes the selected element |
| I | Eyedropper: picks a color from the image |
| M | Mask sensitive info |
| 1 to 9 | Run a recipe |
| Enter or Ctrl+C | Copy (or the recipe chosen for Enter) |
| Ctrl+S / Ctrl+T / Ctrl+P | Save as… / copy the text / pin |
| Ctrl+D / Ctrl+R / Ctrl+G | Scrolling / video / GIF of the area |
| Ctrl+, | Settings |
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Esc | Close |

In the editor, after a recording:

| Key | Effect |
| --- | --- |
| Space | Play or pause the excerpt (looping) |
| Drag the handles | Set the start and end of the excerpt |
| I / O | Start / end of the excerpt at the playhead |
| ← / → | Previous / next frame |
| Enter or Ctrl+S | Save the excerpt to Videos\Kadr |
| Ctrl+C | Copy the excerpt without saving it |
| Delete | Delete the recording |
| Esc | Close (the recording is kept) |

## How it works

- **Shortcuts first**: a low-level keyboard hook, on its own thread, sees keys before other apps' shortcuts and before Windows; it swallows Print Screen (in every form), Win+Shift+S and every Kadr shortcut so nobody else receives them (a neutral key keeps the Start menu from opening when Win is released). The last hook installed runs first: Kadr reinstalls its own every 5 seconds, in front of those of apps started after it (Discord, mouse or gaming software…). Kadr tracks Shift itself: the fake Shift releases some keyboards send around Print Screen are ignored. RegisterHotKey also reserves each shortcut, as a fallback.
- **Keyboard focus**: Windows often refuses the foreground to an app opened by a hooked shortcut (keys would stay with the previous window). Kadr attaches to the foreground thread, then, as a last resort, sends a neutral key, so the capture screen gets the keyboard right away.
- **Masking**: the Windows OCR reads the image, then rules spot e-mails (and the "@" of a split address), keys (sk-…, ghp_…, AKIA…, prefix_live_…), phone numbers (06…, +33 (0)6…, +XX…), cards (Luhn check), IBANs (mod 97), social security numbers (mod 97), IP addresses, and the value following a label ("Mot de passe :", "Tél. :", "Identifiant :"…), even in the next column of a table. Windows refuses to return a line holding a real card number: Kadr finds these skipped text lines and reads them again in pieces, fixing O/0 and I/1 confusions. Each area is then snapped to the pixels of the text: it covers letters sticking out and digits the OCR skipped, and stops before the next word.
- **Scrolling**: the mouse is placed at the center of the area, Kadr sends wheel events, waits for smooth scrolling to end, then aligns each frame with the previous one (fixed header and footer detected, scroll bar ignored). Moving the mouse or pressing Esc stops it.
- **Video**: Media Foundation, the Windows H.264 encoder (hardware when available). **GIF**: in-house encoder, exact palette for user interfaces, only the parts that change are written again. The frame and the control bar do not appear in the recording. The recording goes to a temporary folder first; nothing reaches Videos\Kadr without "Enregistrer".
- **Clicks and keys**: during a recording, mouse and keyboard hooks (which block nothing) note clicks and shortcuts; Kadr draws them into the recorded frames, never on screen. A key is only shown as part of a shortcut (Ctrl, Alt, Win) or if it types no text (Enter, Esc, Tab, arrows, F1…): letters, digits, Shift + letter and AltGr + key are never shown.
- **Bubble loupe**: the bubble redraws three times larger the image and the elements placed on the detail, blurs and masks included. Loupes are always on top, the spotlight veil below the drawings.
- **Editor**: during the recording, Kadr keeps a downscaled copy of each frame (bounded memory) for the preview and the filmstrip. Trimming an MP4 decodes it then re-encodes it with Windows; trimming a GIF recomposes each frame and writes it again, to the pixel.
- **Updates**: a single request to the GitHub API when Kadr starts with the PC. The installer is downloaded only from this repository's releases, checked against the SHA-256 digest published by GitHub, then run as a silent update.
- **Size**: Kadr uses Microsoft's .NET 10 already on the PC. The only modern Windows APIs used (OCR) are projected straight into Kadr.dll; video goes through Media Foundation. Result: 4 files, about 4 MB installed.

## Measurements on the development PC

Two monitors (2560×1440 + 1920×1080, so 4480×1440 px).

| Measurement | Result |
| --- | --- |
| Shortcut → capture screen shown (glass bars included) | 79 to 144 ms (target: under 150 ms) |
| Masking a 1100×640 area (OCR and re-reading included) | 90 to 130 ms |
| Real scrolling of a test window | 37 frames stitched in 6.9 s, exact height |
| Real 3 s video (640×400) | MP4 of 92 frames, GIF of 46 frames, read back |
| MP4 video 640×360, 45 frames | encoded in 0.5 s |
| Trimming 1 s of a real 3 s video / of a GIF | 0.23 s / 0.05 s |
| Installer | 2 MB (72 MB in 0.2.1) |

## Tests

```powershell
.\bin\Release\net10.0-windows\Kadr.exe --selftest C:\path\to\folder
```

The self-test times a real capture, then drops it. Everything else runs on a demo desktop: bar before the capture, annotation, moving elements, color wheel and eyedropper, export, OCR, masking (rules, a real invoice and a real conversation, coverage checked to the pixel), recipes, scroll stitching to the pixel, GIF read back, MP4 read back (size, duration, frame orientation), editor (GIF and MP4 trimmed and checked frame by frame, save, copy, delete, preview memory), spotlight and bubble loupe, clicks and keys, capture screen keys, file names, updates (GitHub answer, verified download), themes, shortcuts, settings from a v0.1, and the screens as PNG. It touches neither the clipboard, nor your images, nor your settings.

Tests on the real screen: `--latency-test file.txt` (opening of the capture screen), `--scroll-test folder` (a test window scrolls for a few seconds, the mouse is moved then put back), `--window-test folder` (photographs the Settings and a notification), `--record-test folder` (records 3 s as MP4 then GIF, reads the files back and keeps one second), `--focus-test folder` (another window in the foreground, then a capture started as if by a shortcut: Ctrl+A and Esc must work without a click), `--hotkey-test folder` (presses each global shortcut with simulated keys, fake Shift included, and checks the action received; close the installed Kadr first).

`Kadr-Setup.exe --selftest folder` installs, updates (from a 0.1.0, and without a Settings > Apps entry), uninstalls and tests competing apps in a sandbox, checks that the installed Kadr passes its own self-test, checks the .NET 10 detection and Microsoft's signature verification, then saves the wizard screens (including the one for a PC without .NET 10).

## Code layout

| File | Role |
| --- | --- |
| `App.xaml.cs` | Startup, single instance, shortcuts, installer choices, settings, updates |
| `Settings.cs`, `Theme.cs` | Saved settings, themes and accent, window frame (Mica) |
| `HotkeyManager.cs` | Global shortcuts, keyboard hook that runs first, shortcut test |
| `FileNames.cs` | File names from the editable template |
| `Updater.cs`, `UpdateWindow.cs` | New version on GitHub, verified download, update |
| `UiKit.cs`, `Glass.cs` | Mac-style window, settings controls, frosted glass |
| `OverlayWindow.cs`, `OverlayView.cs`, `ChromeLayer.cs`, `Annotations.cs` | Capture screen and annotation |
| `Redactor.cs`, `Ocr.cs` | Masking of sensitive info, local OCR |
| `Recipes.cs` | Recipes, copy, Mac style |
| `ScrollCapture.cs` | Scrolling and stitching |
| `Recorder.cs`, `GifWriter.cs`, `MediaFoundation.cs`, `InputOverlay.cs` | Recording, GIF, MP4 reading and writing, clicks and keys in the frames |
| `Clip.cs`, `ClipWindow.cs` | Editor: excerpt, copy, save, delete |
| `SettingsWindow.cs`, `HistoryWindow.xaml`, `ResultWindow.cs`, `TrayIcon.cs`, `Toast.cs`, `PinWindow.cs` | Windows, menu, notifications |
| `Countdown.cs` | Timer before a capture |
| `Native.cs` | Win32 calls: GDI capture, windows, foreground |
| `SelfTest.cs`, `LiveTests.cs` | Self-tests |
| `Setup\` | Installer (.NET Framework 4.8): `Engine.cs` (install, update, competing apps), `Runtime.cs` (Microsoft .NET 10), `MainWindow.xaml` (Mac-style wizard), `SetupTheme.cs`, `SelfTest.cs` |

## Not in Kadr yet

Sound in videos, horizontal scrolling, a signed installer (on first launch, Windows SmartScreen shows "Windows protected your PC": More info > Run anyway).

## License

**All rights reserved.** The code is visible, but copying, modifying or redistributing it without the author's permission is not allowed. The installers published in the [Releases](../../releases/latest) are free to use. Details in [LICENSE](LICENSE).
