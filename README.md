# LumeShot

A minimal monochrome frosted-glass screenshot & pin-to-screen utility for Windows 11.

[Download Latest Release (Windows 11 x64)](https://github.com/kamacheng/lumeshot/releases/latest)

![LumeShot Settings](docs/screenshots/settings.png)

## Highlights

- **DirectX / WGC & HDR Capture** — Powered by Greenshot 1.4 Light's Windows Graphics Capture engine with automatic HDR tone mapping, high-refresh window capture, Steam-style `F12` instant full-screen auto-save (zero focus steal, clipboard-safe, rapid-fire auto-numbering, OSD excluded from capture), and instant frozen or live screen selection.
- **Precision Selection & Color Picker** — Classic pixel magnifier (`Z` toggle, persisted automatically), live coordinate rulers, `Space` to switch between region and window selection, `WASD` / Arrow `1px` cursor control (`Shift` for `10px` jumps, with Win32 IMM32/TSF IME lockout), `R` to cycle the last 10 capture regions, `K` for in-capture key hints, and zero-stall one-key `HEX` / `RGB` color copy (`C` / `Shift`).
- **Interactive Offline Windows 11 OCR (`T` / Toolbar)** — Press `T` during capture or on any image pin for unified 3-state interactive text selection: single-click boxes for effortless skip-line multi-select (no `Ctrl` needed), double-click for instant single-line copy, marquee-drag for whole-line batch select (`Shift` for multi-line word level), horizontal drag inside a line for word/character sweeping, and an expandable smoked-obsidian inline editor (`E`) for exact sub-word extraction & typo correction — copy (`Enter`) or pin straight into a frosted note card (`F3`) with smart CJK spacing. Or click the edit toolbar's OCR button (`T` in edit mode) for 1-click box extraction.
- **In-Place Vector Annotation** — Annotate directly over the capture selection before copying, saving, or pinning: Rectangle, Ellipse, Arrow, Line, Freehand, Brush/Region Mosaic & Blur, Text (with mouse-wheel font scaling), and auto-incrementing **Step Badges (`① ② ③`)**, with persistent brush preferences, `Shift` proportional corner resize, and full Undo/Redo.
- **Pin-to-Screen (`F3`)** — Pin screenshots or clipboard text as floating always-on-top windows:
  - **Image Pins**: Native Win32 atomic `UpdateLayeredWindow` mipmap bilinear zoom engine (silky 60/120/144Hz wheel zoom & 8-handle edge/corner drag with zero-flash handoff), live corner zoom/opacity/rotation micro-HUD, `R` 90° clockwise rotation (preserving live vector annotations), optional window shadow toggle, dashed silver mouse click-through rim, secondary vector annotation, and 15-item restore stack.
  - **Text Pins**: Frosted-glass note cards with double-click frameless inline editing (`Ctrl+Enter` / `Esc` to save), smooth font zoom, and dashed click-through rim.
- **Obsidian Sharp `0px` Open-Glass UI** — Minimal 3-tab monochrome smoked-obsidian dark glass interface with razor-sharp `0px` architectural geometry, pixel-locked 96-DPI toolbar icons, high-contrast OSD notifications, global hotkey conflict indicators, zero shutter sound, and on-demand GitHub Releases update checking.
- **Clean Distribution** — Portable layout (`LumeShot.exe` + `app/`) plus a native Windows 11 Acrylic single-page installer & uninstaller (`LumeShot-<version>-setup.exe`).

## Default Shortcuts

| Action | Shortcut |
| :--- | :--- |
| Region / Window Capture | `F1` |
| Silent Active-Monitor Fullscreen (Copy) | `Alt + F1` |
| Instant Full-Screen Quick Save (Steam-style, Auto-Numbered) | `F12` |
| Pin Image / Text to Screen | `F3` |
| Hide / Show All Pins | `Shift + F3` |
| Restore Last Closed Pin | `Ctrl + Shift + F3` |
| Toggle Pin Mouse Click-Through (active only when pins exist) | `Alt + F3` |
| Cursor `1px` Nudge (`10px` with `Shift`) | `W A S D` / `Arrow Keys` |
| Restore Recent Capture Region (cycles last 10) | `R` |
| Show / Hide Capture Key Hints | `K` |
| Copy Pixel Color / Toggle `HEX` & `RGB` | `C` / `Shift` |
| Offline OCR Text Extract (Live Highlight / Selected Region / Image Pin) | `T` |
| Switch Frozen / Live Screen Mode | `L` |
| Annotation Tools (Rect / Ellipse / Arrow / Line / Pen / Mosaic / Text / Step ①②③) | `1` – `8` |
| Resize Image Pin Proportionally | Drag any edge or corner, or scroll the wheel (smooth spring-damper zoom, snaps to 100%) |
| Image Pin Rotate 90° CW / Secondary Annotation | `R` / `Space` |
| Text Pin Inline Edit (`Ctrl+Enter` or `Esc` to save) | `Double-Click` |
| Confirm Copy / Cancel | `Double-Click` or `Enter` / `Right-Click` or `Esc` |

## Build from Source

Windows 11 (x64) · .NET SDK + .NET Framework 4.8 Targeting Pack

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1
```

Outputs are placed in `dist/`:
- `dist/LumeShot/` — Clean portable folder (`LumeShot.exe` + `app/`)
- `dist/LumeShot-<version>-portable-win-x64.zip` — Portable ZIP archive
- `dist/LumeShot-<version>-setup.exe` — Native Windows 11 Acrylic installer & uninstaller

## Credits & License

LumeShot is built on top of [Greenshot 1.4 Light](https://github.com/greenshot/greenshot) and licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for details.
