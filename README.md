<p align="center">
  <img src="Assets/krlzpen_icon.png" alt="KRLZ Pen Logo" width="128" height="128" />
</p>

<h1 align="center">KRLZ Pen</h1>

<p align="center">
  <strong>High-performance Windows 11 Fluent desktop screen-annotation and vector drawing studio.</strong><br/>
  Created by <strong>KRLZ (@Milyka)</strong> · <em>All Rights Reserved</em>
</p>

---

**KRLZ Pen** is a lightweight, native Windows 11 desktop annotation studio built with C# on `.NET 10`, WPF, `SkiaSharp` (`SKElement`), native Windows 11 **Fluent Frosted Glass (WinUI 3 Acrylic)** via DWM (`DWMWA_SYSTEMBACKDROP_TYPE`), and direct Win32 P/Invoke interop (`user32.dll`, `gdi32.dll`, `dwmapi.dll`, `shell32.dll`, `shcore.dll`).

Everything is stored as editable **vector objects** per layer—never flattened raster pixels—with **PerMonitorV2** DPI awareness, **0% idle CPU** event-driven rendering, a compact **48px Fluent floating dock** (`Left-Click = Use`, `Right-Click = Options`), **Motion-style staggered animations**, **Godot-style Move / Rotate / Scale 2D gizmos**, **Hold-to-Snap (`1.5s`)**, **Window-Pinned layers**, **Live Spotlight & Cursor Zoom**, **OBS Stealth Mode**, and live **English / Русский** localization.

---

## Key Features

- **Compact Fluent Dock (`Left-Click = Use`, `Right-Click = Options`):** Never steals focus from the underlying app; strictly clamped inside the active monitor's DPI-aware `WorkArea` with zero drag lag.
- **Separate Pencil & Paint Brush Engines:**
  - **3 Pencils (`Ctrl+Shift+2`):** Standard Pencil (true `1px` hairline + Pixel-Snap), Sketch/Graphite Pencil (2H/HB/2B/4B lead + Paper Grain), and Ribbon Pencil (taper + velocity sensitivity), each with live `~52px` stroke preview strips.
  - **7 Paint Brushes (`Ctrl+Shift+3`):** Calligraphy Brush, Calligraphy Pen, Airbrush, Oil Brush, Crayon, Marker, and Watercolor Brush with independent saved Size/Opacity and dynamic brush-specific parameters (`Nib Angle`, `Flow`, `Softness`, `Texture`, `Stabilizer`).
- **Godot-Style 2D Transform Studio (`Ctrl+Shift+1`):** Floating `[Move] [Rotate] [Scale] | [X]` bar with interactive X/Y axis-lock arrows (`W`), smooth pivot rotation ring with live degree pill (`E`), uniform & X/Y stretch handles (`S`), 8 crossover-capable resize handles (`Shift` aspect lock, `Alt` center scale), and quick Flip (`H`/`V`).
- **68 Vector Shapes & Diagrams (`Ctrl+Shift+5`):** True 4-quadrant drag-to-create with automatic directional mirroring for asymmetric shapes (Block Arrows, Right Triangle, Speech Callouts, Parallelogram, etc.), Open-Chevron default arrowheads, and Outline/Fill styles.
- **3-Tab Marks, Stamps & Redact Studio (`Ctrl+Shift+6`):**
  - **Stamps:** Smart Counters (`1,2,3`, `A,B,C`, `I,II,III`), 6 container shapes, 8 quick review stamps (`OK`, `FIX`, `BUG`, `NEW`, `TODO`, `IMPORTANT`, `WAIT`, `APPROVED`), custom rubber stamps, 4 visual styles, default tilt, and Click-or-Drag scale/angle placement.
  - **Marks:** 24 crisp monochrome vector marks (zero emojis) with 4 badge frames.
  - **Redact:** Pixelate Mosaic, Frosted Gaussian Blur, Solid Bar (`Plain` / `Striped` / `[REDACTED]`), and Freehand Redact Brush with Freeze Snapshot or `WDA_EXCLUDEFROMCAPTURE` Live Update.
- **Text Callout & Style Studio (`Ctrl+Shift+7`):** System fonts, live formatting, alignment, case, outline/shadow, and 12 visual presets.
- **Presentation & Multi-Layer Tools:** 1.5s auto-fading Laser Pointer (`Ctrl+Shift+8`), Live Spotlight (`Ctrl+Shift+S`), 2×–4× Live Cursor Zoom (`Ctrl+Shift+Z`), Whiteboard/Blackboard, Quick Region Screenshot (with silent PNG `tEXt` authorship metadata), Window-Pin per-HWND layers, OBS Stealth Mode, Launch on Windows Startup, and live EN/RU localization.
- **Tamper-Evident Provenance:** Deterministic assembly identity fingerprint (`BuildIntegrityService`) surfaced in Settings → About and via the hidden Author Signature card (`Ctrl+Shift+Alt+K`).

---

## Global Hotkeys

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+Shift+D` | Toggle **Draw Mode** vs. **Click-Through Mode** |
| `Ctrl+Shift+1` | **Select** tool (when selected: `W` Move, `E` Rotate, `S` Scale, `H`/`V` Flip) |
| `Ctrl+Shift+2` | **Pencil** tool (activates last-used Pencil variant) |
| `Ctrl+Shift+3` | **Paint Brush** tool (activates last-used Paint Brush variant) |
| `Ctrl+Shift+4` | **Eraser** tool (activates last-used Object / Area Eraser) |
| `Ctrl+Shift+5` | **Shapes & Arrows** (`Shift` locks 1:1 or 15°) |
| `Ctrl+Shift+6` | **Marks, Stamps & Redact** |
| `Ctrl+Shift+7` | **Text Callout** tool |
| `Ctrl+Shift+8` | **Laser Pointer** (1.5s auto-fade) |
| `Ctrl+Shift+S` | Toggle **Live Spotlight** (mouse wheel resizes radius) |
| `Ctrl+Shift+Z` | Toggle **Live Cursor Zoom** (mouse wheel adjusts 2×–4×) |
| `Ctrl+Shift+C` | Clear active layer (undoable) |
| `Ctrl+Z` / `Ctrl+Y` | Undo / Redo on active layer |
| `Delete` / `Backspace` | Delete selected vector item |
| `Esc` | Close popover/card, cancel text/screenshot, exit Spotlight/Zoom/Board, clear selection, or enter Click-Through |
| `Ctrl+Shift+Alt+K` | Open **Author Signature & Build Verification** card |

---

## Build, Run & Hardened Release

### Run Locally (.NET 10 SDK on Windows 10/11)
```powershell
dotnet run --project .\KRLZPen.csproj
```

### Publish Hardened Single-File Release (`dist/`)
```powershell
.\publish-release.ps1
# Optional: include Obfuscar symbol hardening (requires `dotnet tool install -g Obfuscar.GlobalTool`)
.\publish-release.ps1 -Obfuscate
```
Outputs `dist\KRLZPen.exe`, `dist\KRLZPen-win-x64.zip`, and `dist\SHA256SUMS.txt` (with PDB debug symbols stripped).

---

## Persistence & Diagnostics
- User settings persist to `%LocalAppData%\KRLZPen\settings.json`.
- Unhandled exception stack traces are logged to `%LocalAppData%\KRLZPen\crash.log`.

---

## License

Copyright © 2026 **KRLZ (Milyka)**. All rights reserved.  
See [LICENSE](LICENSE) — proprietary software; unauthorized copying, redistribution, modification, or commercial use is strictly prohibited.
