[Русский](README.ru.md)

# FokusShot

**FokusShot** is a free, lightweight Windows 10/11 tray utility for region screenshots with annotations, pinning captures above windows, live screen drawing with a laser pointer, and screen OCR translation (including a fully offline mode).

## Screenshots

**Region Capture & Annotation Editor**

<p><img src="docs/images/capture-editor.png" alt="" /></p>

**Shapes & Stamps**

<p><img src="docs/images/stamps.png" alt="" /></p>

**Screen OCR & Translation (Over Image)**

<p><img src="docs/images/translation.png" alt="" /></p>

**Settings & Hotkeys**

<p><img src="docs/images/settings.png" alt="" /></p>

## Features

- **Region Screenshots & Annotation Editor**:
  - capture any screen region or window;
  - pencil, highlighter, arrow, line, rectangle, ellipse, text, and text callouts;
  - numbered badges (`1-2-3`) and built-in or custom JSON stamps (rotatable, optional backdrop);
  - pixelate or soft blur with adjustable strength;
  - built-in color eyedropper (HEX / RGB) and recent custom colors;
  - pin captures on top of all windows with zoom and opacity controls;
  - save to PNG, copy to clipboard, and undo/redo history (`Ctrl+Z` / `Ctrl+Y`).
- **Live Screen Drawing**:
  - draw over any running application for presentations, calls, and screen recordings;
  - fading laser pointer with customizable color;
  - click-through toggle (`F2`) to interact with windows underneath;
  - snapshot capture with your live drawings included.
- **Screen OCR & Translation**:
  - built-in offline text recognition powered by RapidOCR (PP-OCRv5: Cyrillic, Latin, Chinese/Japanese, Korean, with automatic script detection);
  - display translations overlaid directly on the image (Lens mode) or in a separate text card;
  - providers: Google Translate (online), MyMemory (online), and local offline **Bergamot** models (downloadable in 1 click).
- **System Integration**:
  - Russian and English UI (system auto-detect or manual selection);
  - system tray app, customizable hotkeys, optional Windows autostart;
  - built-in update checker & installer via GitHub Releases (with SHA-256 verification);
  - optional helper to disable Windows 11 Snipping Tool interception of `PrtSc`.

## Default Hotkeys

| Action | Shortcut |
|---|---|
| Region screenshot | `PrtSc` |
| Translate selected region | `Alt + PrtSc` |
| Live screen drawing / laser pointer | `Ctrl + PrtSc` |
| Toggle click-through in live draw mode | `F2` |
| Rotate stamps / objects (hold `Shift` to reverse) | `Space` |

These hotkeys can be customized in Settings.

## Installation

Download the latest release from [GitHub Releases](https://github.com/IuriiMironov/FokusShot/releases):

- **`FokusShot-v*-win-x64-Setup.exe`** *(recommended)* — self-contained Windows installer (no .NET runtime or administrator privileges required; installs per-user with Start Menu shortcut and uninstaller).
- **`FokusShot-v*-win-x64-portable.zip`** — self-contained portable build (no installation or .NET runtime required; extract to any folder and run `FokusShot.exe`).

Once launched, the FokusShot icon appears in the Windows system tray. The app automatically checks GitHub Releases for updates by default (can be disabled in Settings) and supports in-app updates for both installed and portable copies.

> [!NOTE]
> **About Windows SmartScreen:** the binaries are not signed with an expensive EV code-signing certificate, so Windows may show a SmartScreen prompt on first launch. The source code is open, and each release includes `SHA256SUMS.txt` so you can verify archive integrity or build directly from source.

<details>
  <summary><strong>Build from Source</strong></summary>

Requirements: Windows 10/11 and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
# Build Release
dotnet build FokusShot.sln -c Release

# Run unit tests
dotnet test FokusShot.sln -c Release

# Package release artifacts (Setup.exe + portable.zip in artifacts\release\; Inno Setup 6 required for Setup.exe)
.\scripts\publish.ps1
# Or portable zip only without Inno Setup:
.\scripts\publish.ps1 -Variant Portable
```

</details>

## User Data Location

Settings and downloaded models are stored in `%APPDATA%\FokusShot\`:

- `settings.json` — settings and hotkeys;
- `app.log` — application log;
- `models\` — downloaded Bergamot offline translation models;
- `ocr\` — extracted RapidOCR PP-OCRv5 models and dictionaries;
- `stamps\` — custom user JSON stamps.

<details>
  <summary>How to add custom JSON stamps</summary>

Create one or more `*.json` files in `%APPDATA%\FokusShot\stamps\` containing either a single JSON object or an array of objects, then restart FokusShot. Custom stamps appear in the **Custom** category.

```json
[
  {
    "Id": "my_cross",
    "Name": "Cross marker",
    "ShortName": "Cross",
    "PathData": "M 0,10 L 20,10 M 10,0 L 10,20",
    "DefaultWidth": 64,
    "DefaultHeight": 64,
    "DefaultLabel": ""
  }
]
```

- `Id` *(required)* — unique stamp identifier.
- `PathData` *(required)* — vector outline in WPF/SVG path syntax (auto-scaled to the stamp bounds).
- `Name`, `ShortName` *(optional)* — display name and short label in the picker (defaults to `Id`).
- `DefaultWidth`, `DefaultHeight` *(optional)* — initial size in pixels (`24`–`240`, default `72`).
- `DefaultLabel` *(optional)* — if non-empty, enables an editable text label on the stamp.

</details>

## Support the Author

FokusShot is completely free with no paywalls. If you find it useful, you can support development here:

<p>
  <a href="https://boosty.to/iuriimironov/donate"><img src="https://img.shields.io/badge/Boosty-Donate-F15F2C?style=for-the-badge&logo=boosty&logoColor=white" alt="" /></a>
</p>

## Contacts

<p>
  <a href="mailto:IuriiMironov@proton.me"><img src="https://img.shields.io/badge/Email-IuriiMironov%40proton.me-6D4AFF?style=for-the-badge&logo=protonmail&logoColor=white" alt="" /></a>
</p>

## License

[![License](https://img.shields.io/badge/License-MIT-green)](LICENSE)
