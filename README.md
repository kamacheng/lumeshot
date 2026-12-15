# LumeShot

A Windows 11 screenshot and pinning utility with offline text recognition. LumeShot 1.3.2 uses a vermilion viewfinder on the desktop, in the system tray and in the installer.

[Download Latest Release (Windows 11 x64)](https://github.com/kamacheng/lumeshot/releases/latest)

![LumeShot selection and annotation tools](docs/screenshots/capture.png)

## Highlights

- **Capture.** Select a window, a region or an entire screen. Windows Graphics Capture handles HDR tone mapping. Use the pixel magnifier, color picker, live view and previous regions for precise selection.
- **Annotation.** Eight drawing tools and the output actions share one row. Select a tool, then click it again or right-click to reveal its settings. The toolbar stays in place when the options open.
- **Offline OCR.** Press `T` on a capture or image pin. Select lines, drag over words, correct the result with `E`, then copy or pin the text. Manual corrections survive selection changes until you explicitly replace them. Press `Ctrl+T` on a selected region for direct OCR copy.
- **Image pins.** Resize from any edge or corner, zoom around the image center with the wheel, adjust opacity with `Ctrl` + wheel and rotate with `R`. Vectors remain editable. Restore up to 15 closed pins during a session.
- **Text pins.** Double-click to edit, change the font size with the wheel and copy the note from its header.
- **Settings.** Click the large heading or press `Ctrl+Tab` to switch between general settings, shortcuts and the About page. Conflicting shortcuts are flagged before they can replace an active binding.

![LumeShot settings](docs/screenshots/settings.png)

## In-app updates

From version 1.3.0, open **设置 → 关于 → 检查更新**. Choose **下载更新** to fetch a newer release and **重启更新** when you are ready. Finish any active capture and save and close your pins first. Downloads are checked against the release's SHA-256 digest. The update keeps the local `app/lumeshot.ini`. The separate GitHub link still opens the project page.

Use the entire portable folder on a writable local drive. To switch from 1.2.x, quit the old tray instance and launch the new folder's top-level `LumeShot.exe`. The new download flow is available after the first switch.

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
| Copy pixel color / cycle HEX, RGB and HSL | `C` / `Shift` |
| Offline OCR Text Extract (Live Highlight / Selected Region / Image Pin) | `T` |
| Switch Frozen / Live Screen Mode | `L` |
| Annotation Tools (Rect / Ellipse / Arrow / Line / Pen / Mosaic / Text / Step ①②③) | `1` – `8` |
| Toggle a tool’s options | Repeat its number, click again or right-click the tool |
| Show / hide annotation tools | `Tab` |
| Review text / copy corrections / pin text | `E` / `Ctrl + Enter` / `F3` |
| Resize Image Pin Proportionally | Drag an edge or corner, or scroll the wheel |
| Image Pin Rotate 90° CW / Secondary Annotation | `R` / `Space` |
| Text Pin Inline Edit (`Ctrl+Enter` or `Esc` to save) | `Double-Click` |
| Confirm Copy / Cancel | `Double-Click` or `Enter` / `Right-Click` or `Esc` |

## Build from Source

Use Windows 11 x64, a .NET SDK and the .NET Framework 4.8 targeting pack.

```powershell
.\scripts\build-release.ps1 -PortableOnly
.\scripts\test-porcelain.ps1 -PinWindows -WindowsOcr
.\scripts\test-update-handoff.ps1
```

The build prints the exact output path under `dist/`. Existing folders and running instances are left alone. The portable folder contains a launcher and `app/`. Omit `-PortableOnly` to also compile a setup executable. If you edit [the vector icon templates](assets/VermilionIcon.xaml), run `.\scripts\build-icon.ps1` before building.

For a release, run `.\scripts\test-update.ps1 -Archive <path-to-zip>`. Attach the exact ZIP and its matching `LumeShot-update.json` to the same stable GitHub release tagged `vX.Y.Z`. The JSON is used if the GitHub API is rate-limited.

[Implementation review, performance measurements and verification limits (中文)](docs/Porcelain-review.md)

## Credits & License

LumeShot is built on top of [Greenshot 1.4 Light](https://github.com/greenshot/greenshot) and licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for details.
