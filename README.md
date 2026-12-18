<p align="center">
  <img src="Assets/krlzpen_icon.png" alt="KRLZ Pen Logo" width="128" height="128" />
</p>

<h1 align="center">KRLZ Pen</h1>

<p align="center">
  <strong>High-performance Windows 11 Fluent desktop screen-annotation and vector drawing studio.</strong><br/>
  Created by <strong>KRLZ (@Milyka)</strong> · <em>All Rights Reserved</em>
</p>

---

**KRLZ Pen** (`v1.2.2`) is a lightweight, native Windows 10/11 desktop annotation and live collaborative drawing studio built with C# on `.NET 10`, WPF, `SkiaSharp` (`SKElement`), native Windows 11 **Fluent Frosted Glass (WinUI 3 Acrylic)** via DWM (`DWMWA_SYSTEMBACKDROP_TYPE`), WebRTC (`WebView2`), and direct Win32 P/Invoke interop (`user32.dll`, `gdi32.dll`, `dwmapi.dll`, `shell32.dll`, `shcore.dll`).

Everything is stored as editable **vector objects** per layer—never flattened raster pixels—with **PerMonitorV2** physical-pixel mixed-DPI positioning, **0% idle CPU** event-driven rendering, a single-instance **48px Fluent floating dock** (`Left-Click = Use`, `Right-Click = Options`), **Motion-style staggered open/close animations**, **Godot-style Move / Rotate / Scale 2D gizmos**, **Hold-to-Snap (`1.5s`)**, **Online Screen-Share Lobbies & Guest Drawing Window**, **Gaming Safe Mode (Focus & Mouse Lock)**, **Custom Pixel-Art & Image Stamps Studio**, **OBS Stealth Mode**, and live **English / Русский** localization.

---

## Key Features

- **Compact Fluent Dock (`Left-Click = Use`, `Right-Click = Options`):** Never steals focus from the underlying app; strictly clamped inside the active monitor's physical `WorkArea` across mixed-DPI multi-monitor setups, with automatic Compact Dock sizing for laptops.
- **Online Account & Live Collaborative Screen Lobbies:**
  - Sign in via browser (`127.0.0.1` loopback callback) or email/password (DPAPI-encrypted local session) to add friends, send live lobby invites, and host private or code-based screen lobbies.
  - **Host Moderation:** Private invite-only lock, global draw lock, target-monitor selection, and per-guest Mute / Clear / Kick / Re-invite controls.
  - **Dedicated Guest Lobby Studio (`GuestLobbyWindow`):** Joining a friend's lobby opens a dedicated 3-pane collaborative studio with live WebRTC screen stream (plus instant fallback drawing stage & browser stream launcher), left Size/Opacity sliders, right vector drawing tools, and real-time cursor/stroke sync.
- **Gaming Safe Mode & Full Hotkey Remapper (`F8`):**
  - Blocks WASD/crouch/sprint-colliding shortcuts while in Click-Through Mode, automatically drops into 100% click-through focus protection when activated, and includes a 1-click **Gaming Key Preset** (`F8` / `F9` / `Alt+1..8`).
  - **Settings & Studio Hub:** Interactive shortcut remapper with OS conflict detection, IME key unwrapping, and a plain human-written Shortcuts Guide live-synced with your custom bindings.
- **Separate Pencil & Paint Brush Engines:**
  - **3 Pencils (`Ctrl+Shift+2`):** Standard Pencil (true `1px` hairline + Pixel-Snap), Sketch/Graphite Pencil (2H/HB/2B/4B lead + cached Paper Grain shaders), and Ribbon Pencil (centripetal Catmull-Rom smoothing + taper + velocity sensitivity), each with live stroke preview strips.
  - **7 Paint Brushes (`Ctrl+Shift+3`):** Calligraphy Brush, Calligraphy Pen, Airbrush, Oil Brush, Crayon, Marker, and Watercolor Brush with independent saved Size/Opacity and dynamic brush-specific parameters (`Nib Angle`, `Flow`, `Softness`, `Texture`, `Stabilizer`).
- **Godot-Style 2D Transform Studio (`Ctrl+Shift+1`):** Floating `[Move] [Rotate] [Scale] | [X]` bar with interactive X/Y axis-lock arrows (`W`), smooth pivot rotation ring with live degree pill (`E`), uniform & X/Y stretch handles (`S`), 8 crossover-capable resize handles (`Shift` aspect lock, `Alt` center scale), and quick Flip (`H`/`V`).
- **68 Vector Shapes + Custom Pixel-Art & Image Stamps Studio (`Ctrl+Shift+5`):**
  - True 4-quadrant drag-to-create across 68 categorized technical/flowchart/callout shapes with closed fill silhouettes, Open-Chevron default arrowheads, and Outline/Fill styles.
  - **Built-in Custom Shapes Studio:** Paint `16×16`, `24×24`, or `32×32` pixel-art sprites with X/Y symmetry, flood fill, and 25-step undo, or import high-res PNG/JPG/WebP/ICO stickers and brush-tinted shape masks.
- **3-Tab Marks, Stamps & Stream-Safe Redact Studio (`Ctrl+Shift+6`):**
  - **Stamps:** Smart Counters (`1,2,3`, `A,B,C`, `I,II,III`) with atomic Undo/Redo step tracking, 6 container shapes, 8 quick review stamps, custom rubber stamps, 4 visual styles, and Click-or-Drag scale/angle placement.
  - **Marks:** 24 crisp monochrome vector marks (zero emojis) with 4 badge frames and automatic contrast protection.
  - **Stream-Safe Redact:** Pixelate Mosaic, Frosted Gaussian Blur, Solid Bar (`Plain` / `Striped` / `[REDACTED]`), and Freehand Redact Brush — kept permanently visible in OBS, Zoom, Discord, and Teams (`WDA_NONE`) so redacted credentials are never exposed to stream viewers.
- **Text Callout & Style Studio (`Ctrl+Shift+7`):** Searchable system font library, live formatting, alignment, case, outline/shadow, and 12 visual presets.
- **Presentation & Multi-Layer Tools:** 1.5s auto-fading Laser Pointer (`Ctrl+Shift+8`), Click-Through Live Spotlight (`Ctrl+Shift+S`), Stream-Safe Callout Magnifier Loupe (`Ctrl+Shift+Z`, `1.5×–6×`), Whiteboard/Blackboard, Quick Region Screenshot (`Shift` also saves PNG to `Pictures\KRLZPen`), Window-Pin per-HWND layers, OBS Stealth Mode for floating UI panels, quiet `--startup` Click-Through Windows auto-start, and live EN/RU localization.
- **Tamper-Evident Provenance:** Deterministic assembly identity fingerprint (`BuildIntegrityService`) surfaced in Settings → About and via the hidden Author Signature card (`Ctrl+Shift+Alt+K`).

---

## Default Global Hotkeys (Fully Remappable)

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+Shift+D` | Toggle **Draw Mode** vs. **Click-Through Mode** |
| `Ctrl+Shift+H` | **Hide / Show Drawings** without deleting |
| `F8` | Toggle **Gaming Safe Mode** (Focus & Mouse Lock) |
| `Ctrl+Shift+1` | **Select** tool (when selected: `W` Move, `E` Rotate, `S` Scale, `H`/`V` Flip) |
| `Ctrl+Shift+2` | **Pencil** tool (activates last-used Pencil variant) |
| `Ctrl+Shift+3` | **Paint Brush** tool (activates last-used Paint Brush variant) |
| `Ctrl+Shift+4` | **Eraser** tool (activates last-used Object / Area Eraser) |
| `Ctrl+Shift+5` | **Shapes, Arrows & Custom Stamps** (`Shift` locks 1:1 or 15°) |
| `Ctrl+Shift+6` | **Marks, Stamps & Redact** |
| `Ctrl+Shift+7` | **Text Callout** tool |
| `Ctrl+Shift+8` | **Laser Pointer** (1.5s auto-fade) |
| `Ctrl+Shift+S` | Toggle **Live Spotlight** (clicks pass through when Draw Mode is off) |
| `Ctrl+Shift+Z` | Toggle **Callout Magnifier Loupe** (`1.5×–6×`, clicks pass through when Draw Mode is off) |
| `Ctrl+Shift+C` | Clear active layer (undoable) |
| `Ctrl+Z` / `Ctrl+Y` | Undo / Redo on active layer |
| `Delete` / `Backspace` | Delete selected vector item |
| `Esc` | Cancel active drag/text/screenshot, close popover/card, exit Spotlight/Zoom/Board, clear selection, or enter Click-Through |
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
- User settings persist atomically to `%LocalAppData%\KRLZPen\settings.json`.
- Custom pixel-art & imported shapes persist to `%LocalAppData%\KRLZPen\custom-stamps\`.
- Online session tokens are DPAPI-encrypted per-Windows-user in `%LocalAppData%\KRLZPen\account.dat`.
- Unhandled exception stack traces are logged to `%LocalAppData%\KRLZPen\crash.log`.

---

## License

Copyright © 2026 **KRLZ (Milyka)**. All rights reserved.  
See [LICENSE](LICENSE) — proprietary software; unauthorized copying, redistribution, modification, or commercial use is strictly prohibited.
