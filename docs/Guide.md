# [LumeShot](../README.md) / Guide

## Install

Download the [latest release](https://github.com/kamacheng/lumeshot/releases/latest) for Windows 11 x64.

- **Installer** — Choose a local folder. Click the path or press `F2` to edit it. To update an installed copy, quit LumeShot from the tray and select its existing folder.
- **Portable ZIP** — Extract the entire folder to a writable drive. Keep `LumeShot.exe` and `app/` together and run the top-level executable.

![Install and uninstall windows](screenshots/setup.png)

Uninstall keeps settings and logs by default. Deleting them is optional. Saved screenshots stay on disk either way.

## Capture and pin

Press `F1` and select a window or drag a region. Choose a drawing tool, then click it again or right-click it to change its settings. Press `Enter` to copy or `F3` to pin.

Press `T` on a capture or image pin to select text offline. Press `E` to correct it before copying. Use `Ctrl+T` to copy all text from a selected region directly.

Use the wheel to zoom an image pin or change a text pin’s font size. On an image pin, hold `Ctrl` while scrolling to adjust opacity. Up to 15 closed pins can be restored in the same session.

## Shortcuts

Click the large heading in Settings or press `Ctrl+Tab` to switch pages.

![Default capture and pin shortcuts](screenshots/settings.png)

| Action | Shortcut |
| :--- | :--- |
| Select a region or a window | `F1` |
| Copy the active monitor to the clipboard | `Alt + F1` |
| Save a full-screen capture to the screenshot folder | `F12` |
| Pin an image or text to the desktop | `F3` |
| Show or hide all pins | `Shift + F3` |
| Restore the last closed pin | `Ctrl + Shift + F3` |
| Toggle click-through for pins | `Alt + F3` |
| Move the cursor by 1 px, or 10 px with `Shift` | `W A S D` / `Arrow Keys` |
| Cycle through the last 10 capture regions | `R` |
| Toggle shortcut hints during capture | `K` |
| Copy pixel color / cycle HEX, RGB and HSL | `C` / `Shift` |
| Select text in a capture or an image pin | `T` |
| Switch between frozen and live capture | `L` |
| Rectangle, ellipse, arrow, line, pen, mosaic, text, numbered step | `1` – `8` |
| Toggle a tool’s options | Repeat its number, click again or right-click the tool |
| Show / hide annotation tools | `Tab` |
| Review text / copy corrections / pin text | `E` / `Ctrl + Enter` / `F3` |
| Resize an image pin | Drag an edge or corner, or scroll the wheel |
| Rotate an image pin clockwise / annotate it | `R` / `Space` |
| Edit a text pin and save with `Ctrl+Enter` or `Esc` | `Double-click` |
| Copy a selection / cancel | `Double-click` or `Enter` / `Right-click` or `Esc` |

## Updates

From 1.3.0 onward, open **设置 → 关于 → 检查更新** and choose **下载更新**. Finish any capture, save and close your pins, then choose **重启更新**. The app checks the download against the release’s SHA-256 digest and keeps `app/lumeshot.ini`.

In-app updates replace the app files. To refresh an older `Uninstall.exe`, run the new installer once in the same folder. For 1.2.x, first quit the old copy and install or launch a current release.

## Build

Use Windows 11 x64, a .NET SDK and the .NET Framework 4.8 targeting pack. Run these commands from the repository root.

```powershell
.\scripts\build-release.ps1
.\scripts\test-porcelain.ps1 -PinWindows -WindowsOcr
.\scripts\test-setup.ps1 -Native
.\scripts\test-update-handoff.ps1
```

Each build creates a new folder under `dist/`. Add `-PortableOnly` to skip the installer. After editing [the vector icon](../assets/VermilionIcon.xaml), run `.\scripts\build-icon.ps1` before building.

Before publishing, test both files using the paths printed by the build. For example, a clean 1.3.3 build uses the following paths.

```powershell
.\scripts\test-setup.ps1 -Native -SetupPath .\dist\LumeShot-1.3.3\LumeShot-1.3.3-setup.exe
.\scripts\test-update.ps1 -Archive .\dist\LumeShot-1.3.3\LumeShot-1.3.3-portable-win-x64.zip
```

Attach the installer, ZIP and matching `LumeShot-update.json` from the same build to the stable `vX.Y.Z` release. The updater uses the JSON if the GitHub API is rate-limited.

[Implementation notes and verification limits (中文)](Porcelain-review.md)
