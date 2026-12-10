using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Dapplo.Windows.Clipboard;
using Dapplo.Windows.Common.Structs;
using Greenshot.Annotation;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Threading;
using Greenshot.Shell;
using log4net;

namespace Greenshot.Pin
{
    internal interface IPinWindow
    {
        bool IsClickThrough { get; }
        void SetClickThrough(bool enabled);
        void SetPinHidden(bool hidden);
        void RefreshAppearance();
        void CloseWithoutArchive();
    }

    internal sealed class ClosedPinRecord : IDisposable
    {
        public bool IsText { get; set; }
        public string Text { get; set; }
        public double FontSize { get; set; } = 14.0;
        public Bitmap CleanBaseBitmap { get; set; }
        public List<AnnotationItem> Annotations { get; set; }
        public double Zoom { get; set; } = 1.0;
        public double Opacity { get; set; } = 1.0;
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Topmost { get; set; } = true;

        public void Dispose()
        {
            CleanBaseBitmap?.Dispose();
            CleanBaseBitmap = null;
        }
    }

    /// <summary>
    /// Coordinates all LumeShot pinned windows (ImagePinWindow + frosted-glass TextPinWindow):
    /// smart F3 clipboard/capture dispatch, in-memory restore stack (Ctrl+Shift+F3),
    /// global hide/show (Shift+F3), and dynamic click-through toggle (Alt+F3, active only while pins exist).
    /// </summary>
    public static class PinManager
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(PinManager));
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
        };

        private const int MaxRestoreEntries = 15;
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private static readonly List<IPinWindow> ActivePins = new List<IPinWindow>();
        private static readonly List<ClosedPinRecord> RestoreStack = new List<ClosedPinRecord>();

        private static bool _allHidden;
        private static bool _initialized;
        private static int _hideHotkeyId = -1;
        private static int _restoreHotkeyId = -1;
        private static int _clickThroughHotkeyId = -1;

        public static int ActiveCount => ActivePins.Count;
        public static int RestorableCount => RestoreStack.Count;
        public static bool AreAllHidden => _allHidden;
        public static bool AnyClickThrough => ActivePins.Any(p => p.IsClickThrough);

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            var ui = UiDispatcher.Current;
            _hideHotkeyId = RegisterGlobalHotkey("Shift + F3", "Hide/Show Pins", () => ui.InvokeAsync(ToggleHideShowAll).FireAndLog("Toggle hide/show pins", Log));
            _restoreHotkeyId = RegisterGlobalHotkey("Ctrl + Shift + F3", "Restore Closed Pin", () => ui.InvokeAsync(RestoreLastClosed).FireAndLog("Restore closed pin", Log));
            // Alt+F3 click-through hotkey is registered dynamically only while at least one pin is active (zero global conflict when idle)
            SyncClickThroughHotkey();
        }

        private static void SyncClickThroughHotkey()
        {
            if (!_initialized) return;

            if (ActivePins.Count > 0 && _clickThroughHotkeyId < 0)
            {
                var ui = UiDispatcher.Current;
                _clickThroughHotkeyId = RegisterGlobalHotkey("Alt + F3", "Toggle Click-Through Pins", () => ui.InvokeAsync(ToggleClickThroughAll).FireAndLog("Toggle click-through pins", Log));
            }
            else if (ActivePins.Count == 0 && _clickThroughHotkeyId >= 0)
            {
                HotkeyManager.UnregisterHotKey(_clickThroughHotkeyId);
                _clickThroughHotkeyId = -1;
            }
        }

        private static int RegisterGlobalHotkey(string sequenceText, string label, Action callback)
        {
            try
            {
                var seq = HotkeySequence.Parse(sequenceText);
                if (seq.IsEmpty) return -1;
                int id = HotkeyManager.RegisterHotKey(seq, callback);
                if (id >= 0)
                {
                    Log.Info($"Registered pin hotkey '{sequenceText}' ({label})");
                }
                else
                {
                    Log.Warn($"Could not register pin hotkey '{sequenceText}' ({label})");
                }
                return id;
            }
            catch (Exception ex)
            {
                Log.Warn($"Error registering pin hotkey '{sequenceText}'", ex);
                return -1;
            }
        }

        internal static void Register(IPinWindow pin)
        {
            if (pin == null) return;
            if (!ActivePins.Contains(pin))
            {
                ActivePins.Add(pin);
            }
            SyncClickThroughHotkey();
            // Creating a new pin while pins were hidden restores visibility cleanly
            if (_allHidden)
            {
                _allHidden = false;
                foreach (var p in ActivePins.ToList())
                {
                    p.SetPinHidden(false);
                }
            }
        }

        internal static void Unregister(IPinWindow pin)
        {
            ActivePins.Remove(pin);
            if (ActivePins.Count == 0)
            {
                _allHidden = false;
            }
            SyncClickThroughHotkey();
        }

        internal static void ArchiveClosed(ClosedPinRecord record)
        {
            if (record == null) return;
            RestoreStack.Add(record);
            while (RestoreStack.Count > MaxRestoreEntries)
            {
                RestoreStack[0].Dispose();
                RestoreStack.RemoveAt(0);
            }
        }

        /// <summary>
        /// Pins a capture handed from ViewerDestination (preserving un-flattened base + live editable vector annotations from M3!).
        /// </summary>
        public static bool PinFromCapture(ISurface surface, ICaptureDetails captureDetails)
        {
            if (surface == null) return false;

            PinAnnotationHandoffPayload handoff = null;
            if (captureDetails?.MetaData != null
                && captureDetails.MetaData.TryGetValue(AnnotationHandoffStore.MetaDataKey, out string token)
                && !string.IsNullOrEmpty(token))
            {
                handoff = AnnotationHandoffStore.Take(token);
            }

            if (handoff != null && handoff.CleanBaseBitmap != null)
            {
                var baseBmp = handoff.CleanBaseBitmap;
                var items = handoff.Annotations;
                var rect = handoff.ScreenRect;
                // Transfer CleanBaseBitmap ownership to ImagePinWindow
                handoff.CleanBaseBitmap = null;
                handoff.Dispose();
                surface.Dispose();

                var pin = new ImagePinWindow(baseBmp, items, rect);
                pin.Show();
                return true;
            }

            handoff?.Dispose();

            // Regular surface export (e.g., file open / capture without M3 handoff)
            Bitmap bmp;
            try
            {
                using var rendered = surface.GetImageForExport();
                bmp = CloneAs32BppArgb(rendered);
            }
            finally
            {
                surface.Dispose();
            }

            if (bmp == null) return false;
            var fallbackPin = new ImagePinWindow(bmp, null, NativeRect.Empty);
            fallbackPin.Show();
            return true;
        }

        /// <summary>
        /// Smart F3 clipboard pin: pins clipboard image, image file drop, or plain text (into smoked-obsidian frosted-glass note card).
        /// Uses a single atomic native Win32 clipboard snapshot (zero WPF/OLE CLIPBRD_E_CANT_OPEN stalls).
        /// Must be called on the WPF UI thread.
        /// </summary>
        public static bool PinFromClipboard()
        {
            try
            {
                var readFormats = ClipboardHelper.SelectImageReadFormats()
                    .Concat(ClipboardHelper.TextReadFormats)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var snapshot = ClipboardHelper.ReadSnapshot(readFormats);
                if (snapshot == null)
                {
                    CinemaOsdWindow.ShowMessage("读取剪贴板失败，请重试", isError: true);
                    return false;
                }

                // 1. Direct clipboard image (PNG / DIBV5 / DIB / Bitmap / virtual file / image file drop)
                using (var clipImg = ClipboardHelper.GetFirstImage(snapshot))
                {
                    if (clipImg != null)
                    {
                        var owned = CloneAs32BppArgb(clipImg);
                        if (owned != null)
                        {
                            string fileHint = TryGetDroppedImageFileName(snapshot);
                            var pin = new ImagePinWindow(owned, null, NativeRect.Empty);
                            pin.Show();
                            CinemaOsdWindow.ShowMessage(string.IsNullOrEmpty(fileHint)
                                ? $"已贴图置顶 · {owned.Width} × {owned.Height}"
                                : $"已贴图置顶 · {fileHint}");
                            return true;
                        }
                    }
                }

                // 2. Copied image file(s) from File Explorer (fallback for extensions not handled by GDI+/ImageSharp directly)
                string dropFormat = StandardClipboardFormats.Drop.AsString();
                if (snapshot.HasFormat(dropFormat))
                {
                    foreach (string path in snapshot.GetFileNames())
                    {
                        if (!string.IsNullOrEmpty(path) && File.Exists(path) && ImageExtensions.Contains(Path.GetExtension(path)))
                        {
                            var fileBmp = LoadBitmapUnlocked(path);
                            if (fileBmp != null)
                            {
                                var pin = new ImagePinWindow(fileBmp, null, NativeRect.Empty);
                                pin.Show();
                                CinemaOsdWindow.ShowMessage($"已贴图置顶 · {Path.GetFileName(path)}");
                                return true;
                            }
                        }
                    }
                }

                // 3. Clipboard plain text -> Smoked-obsidian frosted-glass note card
                if (ClipboardHelper.ContainsText(snapshot))
                {
                    string text = ClipboardHelper.GetText(snapshot);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var notePin = new TextPinWindow(text);
                        notePin.Show();
                        CinemaOsdWindow.ShowMessage("已贴出毛玻璃文本便签");
                        return true;
                    }
                }

                CinemaOsdWindow.ShowMessage("剪贴板暂无可贴图的图片或文本");
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to pin from clipboard", ex);
                CinemaOsdWindow.ShowMessage("读取剪贴板失败，请重试", isError: true);
                return false;
            }
        }

        public static void RestoreLastClosed()
        {
            if (Greenshot.Capturing.Views.CaptureWindow.IsAnyOpen)
            {
                return;
            }
            if (RestoreStack.Count == 0)
            {
                CinemaOsdWindow.ShowMessage("无可还原的已关闭贴图");
                return;
            }

            var record = RestoreStack[RestoreStack.Count - 1];
            RestoreStack.RemoveAt(RestoreStack.Count - 1);

            try
            {
                if (record.IsText)
                {
                    var notePin = new TextPinWindow(record.Text, record.FontSize, record.Left, record.Top, record.Width, record.Height, record.Topmost);
                    notePin.Show();
                    CinemaOsdWindow.ShowMessage("已还原文本贴图");
                }
                else if (record.CleanBaseBitmap != null)
                {
                    var owned = record.CleanBaseBitmap;
                    record.CleanBaseBitmap = null;
                    var imgPin = new ImagePinWindow(owned, record.Annotations, record.Zoom, record.Opacity, record.Left, record.Top, record.Topmost);
                    imgPin.Show();
                    CinemaOsdWindow.ShowMessage("已还原图片贴图");
                }
            }
            finally
            {
                record.Dispose();
            }
        }

        public static void ToggleHideShowAll()
        {
            if (Greenshot.Capturing.Views.CaptureWindow.IsAnyOpen)
            {
                return;
            }
            if (ActivePins.Count == 0)
            {
                CinemaOsdWindow.ShowMessage("当前没有活动贴图");
                return;
            }

            _allHidden = !_allHidden;
            foreach (var pin in ActivePins.ToList())
            {
                pin.SetPinHidden(_allHidden);
            }

            CinemaOsdWindow.ShowMessage(_allHidden
                ? $"已隐藏全部贴图 ({ActivePins.Count})"
                : $"已显示全部贴图 ({ActivePins.Count})");
        }

        public static void ToggleClickThroughAll()
        {
            if (Greenshot.Capturing.Views.CaptureWindow.IsAnyOpen)
            {
                return;
            }
            if (ActivePins.Count == 0)
            {
                CinemaOsdWindow.ShowMessage("当前没有活动贴图");
                return;
            }

            bool disableAll = ActivePins.Any(p => p.IsClickThrough);
            foreach (var pin in ActivePins.ToList())
            {
                pin.SetClickThrough(!disableAll);
            }

            CinemaOsdWindow.ShowMessage(disableAll
                ? "已解除全部贴图鼠标穿透"
                : "已开启全部贴图鼠标穿透 · Alt+F3 恢复");
        }

        public static void NotifyAppearanceChanged()
        {
            foreach (var pin in ActivePins.ToList())
            {
                try { pin.RefreshAppearance(); } catch { }
            }
        }

        public static void CloseAll(bool archive = true)
        {
            foreach (var pin in ActivePins.ToList())
            {
                if (archive && pin is Window w)
                {
                    w.Close();
                }
                else
                {
                    pin.CloseWithoutArchive();
                }
            }
        }

        public static void Shutdown()
        {
            if (_hideHotkeyId >= 0) { HotkeyManager.UnregisterHotKey(_hideHotkeyId); _hideHotkeyId = -1; }
            if (_restoreHotkeyId >= 0) { HotkeyManager.UnregisterHotKey(_restoreHotkeyId); _restoreHotkeyId = -1; }
            if (_clickThroughHotkeyId >= 0) { HotkeyManager.UnregisterHotKey(_clickThroughHotkeyId); _clickThroughHotkeyId = -1; }

            CloseAll(archive: false);
            foreach (var rec in RestoreStack)
            {
                rec.Dispose();
            }
            RestoreStack.Clear();
            _initialized = false;
        }

        internal static void ApplyWindowClickThrough(Window window, bool enabled)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            if (enabled)
            {
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent);
            }
            else
            {
                SetWindowLong(hwnd, GwlExStyle, exStyle & ~WsExTransparent);
            }
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }

        internal static Bitmap CloneAs32BppArgb(Image source)
        {
            if (source == null) return null;
            var bmp = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            bmp.SetResolution(source.HorizontalResolution > 0 ? source.HorizontalResolution : 96f,
                              source.VerticalResolution > 0 ? source.VerticalResolution : 96f);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.DrawImage(source, 0, 0, source.Width, source.Height);
            }
            return bmp;
        }

        private static string TryGetDroppedImageFileName(ClipboardSnapshot snapshot)
        {
            if (snapshot == null) return null;
            string dropFormat = StandardClipboardFormats.Drop.AsString();
            if (!snapshot.HasFormat(dropFormat)) return null;
            // Only label by filename when the image came from a file drop (not a direct bitmap copy alongside a file)
            if (snapshot.HasFormat("PNG") || snapshot.HasFormat(StandardClipboardFormats.DeviceIndependentBitmap.AsString()) || snapshot.HasFormat(StandardClipboardFormats.Bitmap.AsString()))
            {
                return null;
            }
            foreach (string path in snapshot.GetFileNames())
            {
                if (!string.IsNullOrEmpty(path) && ImageExtensions.Contains(Path.GetExtension(path)))
                {
                    return Path.GetFileName(path);
                }
            }
            return null;
        }

        private static Bitmap LoadBitmapUnlocked(string filePath)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(filePath);
                using var ms = new MemoryStream(bytes);
                using var img = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: false);
                return CloneAs32BppArgb(img);
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't load image file '{filePath}' for pin", ex);
                return null;
            }
        }
    }
}
