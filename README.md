# LumeShot

A minimal monochrome frosted-glass screenshot & pin-to-screen utility for Windows 11.

[Download Latest Release (Windows 11 x64)](https://github.com/kamacheng/lumeshot/releases/latest)

![LumeShot Settings](docs/screenshots/settings.png)

## Highlights

- **DirectX / WGC & HDR Capture** — Powered by Greenshot 1.4 Light's Windows Graphics Capture engine with automatic HDR tone mapping, high-refresh window capture, and instant frozen or live screen selection.
- **Precision Selection & Color Picker** — Classic pixel magnifier, live coordinate rulers, `WASD` / Arrow `1px` cursor control (`Ctrl` for `10px` jumps, with Win32 IMM32/TSF IME lockout), and one-key `HEX` / `RGB` color copy (`C` / `Shift`).
- **In-Place Vector Annotation** — Annotate directly over the capture selection before copying, saving, or pinning: Rectangle, Ellipse, Arrow, Line, Freehand, Brush/Region Mosaic & Blur, and movable Text with full Undo/Redo.
- **Pin-to-Screen (`F3`)** — Pin screenshots or clipboard text as floating always-on-top windows (frosted-glass note cards for text; zoom, opacity, mouse click-through, secondary vector annotation, and restore stack for image pins).
- **Obsidian Dark Open-Glass UI** — Minimal monochrome dark glass interface inspired by [Plain Frame](https://github.com/kamacheng/plain-frame-player), high-contrast smoked-obsidian OSD pill notifications, zero shutter sound, and on-demand GitHub Releases update checking.
- **Clean Distribution** — Portable layout (`LumeShot.exe` + `app/`) plus a native Windows 11 Acrylic single-page installer & uninstaller (`LumeShot-1.0.0-setup.exe`).

## Default Shortcuts

| Action | Shortcut |
| :--- | :--- |
| Region / Window Capture | `F1` |
| Silent Active-Monitor Fullscreen | `Alt + F1` |
| Re-capture Last Region | `Shift + F1` |
| Pin Image / Text to Screen | `F3` |
| Hide / Show All Pins | `Shift + F3` |
| Restore Last Closed Pin | `Ctrl + Shift + F3` |
| Toggle Pin Mouse Click-Through | `Ctrl + Shift + T` |
| Cursor / Selection `1px` Nudge (`10px` with `Ctrl`) | `W A S D` / `Arrow Keys` |
| Copy Pixel Color / Toggle `HEX` & `RGB` | `C` / `Shift` |
| Switch Frozen / Live Screen Mode | `L` |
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
