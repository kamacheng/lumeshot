using System;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Windows.Data;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Dapplo.Ini;
using Dapplo.Windows.Input.Enums;
using Dapplo.Windows.User32;
using Greenshot.Base.Controls;
using Greenshot.Base.Core;
using Greenshot.Base.Core.Enums;
using Greenshot.Base.Core.FileFormat;
using Greenshot.Base.Expressions;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Native;
using Greenshot.Base.Threading;
using Greenshot.Base.Wpf;
using Greenshot.Helpers;
using Greenshot.Pin;
using Greenshot.Recipes;
using Greenshot.Recipes.Triggers;
using Greenshot.Shell;
using Greenshot.Views;
using Greenshot.Styles;
using log4net;

namespace Greenshot.Settings.Views
{
    // Use the actual client area, including when DPI or the work area changes.
    public sealed class BelowSize : IValueConverter
    {
        public double Limit { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is double length && length > 0 && length < Limit;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>
    /// Swiss viewfinder settings. Settings take effect when edited.
    /// </summary>
    public partial class LumeShotSettingsWindow : Window
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(LumeShotSettingsWindow));

        private const int CompactWidth = 462;
        private const int CompactHeight = 288;

        // The short header is the first adaptation. Scale only if even that layout cannot fit.
        private void FitClientArea(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
            double fit = Math.Min(e.NewSize.Width / CompactWidth, e.NewSize.Height / CompactHeight);
            ClientScale.ScaleX = ClientScale.ScaleY = Math.Min(1, fit);
        }

        private readonly ICoreConfiguration _conf;
        private readonly Button[] _tabButtons;
        private readonly FrameworkElement[] _tabPages;
        private int _activeTabIndex;
        private bool _isLoading = true;

        // Active hotkey recording target ("Region", "Fullscreen", "QuickSaveFullscreen", "Pin") or null
        private string _recordingSlot;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePt
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePt pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public LumeShotSettingsWindow(string initialTabName = null)
        {
            InitializeComponent();
            TrySetWindowIcon();
            _conf = IniConfigRegistry.GetSection<ICoreConfiguration>();
            _tabButtons = new[] { TabBtnGeneral, TabBtnHotkeys, TabBtnAbout };
            _tabPages = new FrameworkElement[] { PageGeneral, PageHotkeys, PageAbout };

            Loaded += OnWindowLoaded;
            Deactivated += (_, _) =>
            {
                HideMenu(false);
                StopHotkeyRecording();
            };
            PreviewKeyDown += OnWindowPreviewKeyDown;

            LoadAllValues();
            if (_readyUpdate != null) ShowReadyUpdate();

            if (!string.IsNullOrWhiteSpace(initialTabName))
            {
                SelectTab(initialTabName);
            }
            else
            {
                SwitchTab(0, animate: false);
            }
        }

        public void SelectTab(string tabName)
        {
            if (string.IsNullOrWhiteSpace(tabName))
            {
                return;
            }

            string key = tabName.Trim().ToLowerInvariant();
            int index = key switch
            {
                "hotkeys" or "hotkey" or "shortcuts" => 1,
                "about" or "info" => 2,
                _ => 0
            };
            SwitchTab(index, animate: IsLoaded);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            WindowFrameTheme.SetSquareCorners(this);
            CenterOnActiveMonitor();
        }

        protected override void OnClosed(EventArgs e)
        {
            _updateOperation?.Cancel();
            StopHotkeyRecording();
            SaveIniQuietly();
            base.OnClosed(e);
            PooledMemory.ReleaseWhenIdle(this);
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            PorcelainMotion.Reveal(InnerRoot);
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            {
                StopHotkeyRecording();
                try { DragMove(); } catch { }
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        private void TitleButton_Click(object sender, RoutedEventArgs e)
        {
            StopHotkeyRecording();
            if (PageMenu.Visibility == Visibility.Visible)
            {
                HideMenu();
                return;
            }

            PageMenu.Visibility = Visibility.Visible;
            MenuChevron.RenderTransform = new ScaleTransform(1, -1);
            _tabButtons[_activeTabIndex].Focus();
            PorcelainMotion.Reveal(PageMenu, 85);
        }

        private void DismissPageMenu(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            HideMenu();
        }

        private void HideMenu(bool focusTitle = true)
        {
            if (PageMenu.Visibility != Visibility.Visible) return;
            PageMenu.Visibility = Visibility.Collapsed;
            MenuChevron.RenderTransform = Transform.Identity;
            if (focusTitle) TitleButton.Focus();
        }

        private void TabButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button) SwitchTab(Array.IndexOf(_tabButtons, button), true);
        }

        private void SwitchTab(int index, bool animate)
        {
            HideMenu();
            if (index < 0 || index >= _tabPages.Length) index = 0;
            if (animate && _activeTabIndex == index) return;
            StopHotkeyRecording();
            _activeTabIndex = index;
            PageTitle.Text = (string)_tabButtons[index].Content;
            HotkeyHintText.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < _tabPages.Length; i++)
            {
                bool current = i == index;
                _tabPages[i].Visibility = current ? Visibility.Visible : Visibility.Collapsed;
                _tabButtons[i].Tag = current ? "Current" : null;
            }
            if (index == 2) PopulateDisplaysAndPaths();
            if (!IsLoaded || !animate) return;
            PorcelainMotion.Reveal(_tabPages[index], 90, 0.7);
            if (!SystemParameters.ClientAreaAnimation) return;
            SunPosition.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-7, 0, TimeSpan.FromMilliseconds(145))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }

        #region Load & Persist Settings

        private void LoadAllValues()
        {
            _isLoading = true;
            try
            {
                TogglePinsKey.Text = PinManager.ToggleVisibilityShortcut;
                RestorePinKey.Text = PinManager.RestoreShortcut;
                PassThroughKey.Text = PinManager.ClickThroughShortcut;

                AutostartSwitch.IsChecked = StartupHelper.IsAutostartEnabled();

                string trayRecipe = _conf.TrayClickRecipe ?? string.Empty;
                if (string.Equals(trayRecipe, RecipeManager.RecipeIdRegion, StringComparison.OrdinalIgnoreCase))
                {
                    TrayClickCaptureRadio.IsChecked = true;
                }
                else if (string.Equals(trayRecipe, RecipeManager.RecipeIdTrayMenu, StringComparison.OrdinalIgnoreCase))
                {
                    TrayClickMenuRadio.IsChecked = true;
                }
                else
                {
                    TrayClickSettingsRadio.IsChecked = true;
                }

                RefreshSaveFolderText();

                bool isFull = _conf.ScreenCaptureMode == ScreenCaptureMode.FullScreen;
                ScopeAllMonitorsRadio.IsChecked = isFull;
                ScopeActiveMonitorRadio.IsChecked = !isFull;

                bool isJpg = string.Equals(_conf.OutputFileFormat, WellKnownFileFormats.Jpg, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(_conf.OutputFileFormat, "jpeg", StringComparison.OrdinalIgnoreCase);
                FormatJpgRadio.IsChecked = isJpg;
                FormatPngRadio.IsChecked = !isJpg;

                RefreshHotkeyButtons();
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void RefreshSaveFolderText()
        {
            string rendered = OutputTemplates.RenderFolder(_conf.OutputDirectory, VariableScope.Empty, out _);
            string full = string.IsNullOrWhiteSpace(rendered) ? (_conf.OutputDirectory ?? string.Empty) : rendered;
            SaveFolderText.Text = FormatCompactFolderPath(full);
            BrowseFolderBtn.ToolTip = $"更改保存位置\n{full}";
        }

        private static string FormatCompactFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "未设置";
            string trimmed = path.TrimEnd('\\', '/');
            if (string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase)) return path;
            string leaf = Path.GetFileName(trimmed);
            string parentDir = Path.GetDirectoryName(trimmed);
            string parent = string.IsNullOrEmpty(parentDir) ? string.Empty : Path.GetFileName(parentDir.TrimEnd('\\', '/'));
            if (string.Equals(parent, "Pictures", StringComparison.OrdinalIgnoreCase)) parent = "图片";
            else if (string.Equals(parent, "Desktop", StringComparison.OrdinalIgnoreCase)) parent = "桌面";
            else if (string.Equals(parent, "Documents", StringComparison.OrdinalIgnoreCase)) parent = "文档";
            return !string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(leaf)
                ? $"{parent} / {leaf}"
                : (string.IsNullOrEmpty(leaf) ? trimmed : leaf);
        }

        private void SaveIniQuietly()
        {
            try
            {
                var config = IniConfigRegistry.Get();
                if (config != null && config.HasPendingChanges())
                {
                    config.Save();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Couldn't save lumeshot.ini", ex);
            }
        }

        #endregion

        #region Tab 0 Handlers (General)

        private void AutostartSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;

            bool enable = AutostartSwitch.IsChecked == true;
            if (enable) StartupHelper.EnableAutostart();
            else StartupHelper.DisableAutostart();

            AutostartSwitch.IsChecked = StartupHelper.IsAutostartEnabled();
            if (AutostartSwitch.IsChecked != enable)
                CinemaOsdWindow.ShowMessage("未能更改开机启动设置");
        }

        private void TrayClickRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;

            _conf.TrayClickRecipe = TrayClickCaptureRadio.IsChecked == true
                ? RecipeManager.RecipeIdRegion
                : TrayClickMenuRadio.IsChecked == true
                    ? RecipeManager.RecipeIdTrayMenu
                    : RecipeManager.RecipeIdOpenSettings;
            _conf.TrayDoubleClickRecipe = string.Empty;
            SaveIniQuietly();
        }

        private void BrowseSaveFolder_Click(object sender, RoutedEventArgs e)
        {
            string current = OutputTemplates.RenderFolder(_conf.OutputDirectory, VariableScope.Empty, out _);
            string selected = FileDialogs.PickFolder(this, "选择截图默认保存目录", current);
            if (!string.IsNullOrWhiteSpace(selected))
            {
                _conf.OutputDirectory = OutputTemplates.FolderTemplateOf(selected);
                RefreshSaveFolderText();
                SaveIniQuietly();
                CinemaOsdWindow.ShowMessage("默认保存目录已更新");
            }
        }

        private void OpenSaveFolder_Click(object sender, RoutedEventArgs e)
        {
            string folder = _conf.GetOutputDirectory(VariableScope.Empty, out _);
            OpenInExplorer(folder);
        }

        #endregion

        #region Capture Output Handlers (Merged into Tab 0)

        private void ScopeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            _conf.ScreenCaptureMode = ScopeAllMonitorsRadio.IsChecked == true
                ? ScreenCaptureMode.FullScreen
                : ScreenCaptureMode.Auto;
            SaveIniQuietly();
        }

        private void FormatRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            _conf.OutputFileFormat = FormatJpgRadio.IsChecked == true
                ? WellKnownFileFormats.Jpg
                : WellKnownFileFormats.Png;
            SaveIniQuietly();
        }

        #endregion

        #region Tab 1 Handlers (Hotkeys)

        private void RefreshHotkeyButtons()
        {
            bool anyConflict = false;
            anyConflict |= SetKeycapText(HotkeyRegionBtn, _conf.RegionHotkey, "Region", RecipeManager.RecipeIdRegion);
            anyConflict |= SetKeycapText(HotkeyFullscreenBtn, _conf.FullscreenHotkey, "Fullscreen", RecipeManager.RecipeIdFullScreen);
            anyConflict |= SetKeycapText(HotkeyQuickSaveFullscreenBtn, _conf.QuickSaveFullscreenHotkey, "QuickSaveFullscreen", RecipeManager.RecipeIdQuickSaveFullScreen);
            anyConflict |= SetKeycapText(HotkeyPinBtn, _conf.ClipboardHotkey, "Pin", RecipeManager.RecipeIdClipboard);

            if (_recordingSlot == null)
            {
                HotkeyHintText.Text = anyConflict
                    ? "标红的快捷键冲突，点击更改"
                    : string.Empty;
                HotkeyHintText.Foreground = (Brush)Resources[anyConflict ? "Warn" : "MutedInk"];
            }
        }

        private string FindConflict(string slot, string hotkey)
        {
            var chord = HotkeySequence.Parse(hotkey);
            if (chord.IsEmpty) return null;
            bool Matches(string other) => chord.Equals(HotkeySequence.Parse(other));
            if (slot != "Region" && Matches(_conf.RegionHotkey)) return "区域截图";
            if (slot != "Fullscreen" && Matches(_conf.FullscreenHotkey)) return "全屏截图";
            if (slot != "QuickSaveFullscreen" && Matches(_conf.QuickSaveFullscreenHotkey)) return "全屏快存";
            if (slot != "Pin" && Matches(_conf.ClipboardHotkey)) return "贴到桌面";
            if (Matches(PinManager.ToggleVisibilityShortcut)) return "显隐贴图";
            if (Matches(PinManager.RestoreShortcut)) return "恢复贴图";
            if (Matches(PinManager.ClickThroughShortcut)) return "贴图穿透";
            return null;
        }

        private bool SetKeycapText(Button btn, string hotkey, string slot, string recipeId)
        {
            bool isRecording = string.Equals(_recordingSlot, slot, StringComparison.Ordinal);
            if (isRecording)
            {
                btn.Content = "请按键…";
                btn.Background = (Brush)Resources["Wash"];
                btn.Foreground = (Brush)Resources["Accent"];
                btn.ToolTip = "按下新快捷键，Esc 取消";
                return false;
            }

            string display = HotkeyManager.GetLocalizedHotkeyStringFromString(hotkey);
            bool isEmpty = string.IsNullOrWhiteSpace(display) || string.Equals(display, "None", StringComparison.OrdinalIgnoreCase);

            bool conflict = false;
            if (!isEmpty)
            {
                try
                {
                    var trigger = TriggerManager.Instance.FindHotkeyTriggerForRecipe(recipeId);
                    conflict = trigger?.IsRegistrationFailed == true || FindConflict(slot, hotkey) != null;
                }
                catch
                {
                    // Safe in standalone test hosts
                }
            }

            // Keep the full chord in the accessible description even when the row uses tight spacing.
            string compact = display?.Length > 13 ? display.Replace(" + ", "+") : display;
            System.Windows.Automation.AutomationProperties.SetHelpText(btn, isEmpty ? "未设置" : display);
            btn.Content = isEmpty ? "未设置" : compact;
            btn.Background = conflict ? (Brush)Resources["Wash"] : Brushes.Transparent;
            btn.Foreground = (Brush)Resources[conflict ? "Warn" : "Ink"];
            btn.ToolTip = conflict ? $"{display} 存在冲突，点击更改"
                : isEmpty ? "点击录入快捷键" : $"{display} · 点击更改";
            return conflict;
        }

        private void HotkeyButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string slot)
            {
                return;
            }

            if (string.Equals(_recordingSlot, slot, StringComparison.Ordinal))
            {
                StopHotkeyRecording();
                return;
            }

            _recordingSlot = slot;
            HotkeyManager.IsPaused = true;
            HotkeyHintText.Foreground = (Brush)Resources["Accent"];
            HotkeyHintText.Text = "按新组合键　Esc 取消　Del 清空";
            RefreshHotkeyButtons();
        }

        private void StopHotkeyRecording()
        {
            if (_recordingSlot == null)
            {
                return;
            }

            _recordingSlot = null;
            HotkeyManager.IsPaused = false;
            RefreshHotkeyButtons();
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (_recordingSlot == null)
            {
                if (key == Key.Escape)
                {
                    e.Handled = true;
                    if (PageMenu.Visibility == Visibility.Visible) HideMenu();
                    else Close();
                }
                else if (key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                {
                    e.Handled = true;
                    int direction = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
                    SwitchTab((_activeTabIndex + _tabPages.Length + direction) % _tabPages.Length, true);
                }
                else if (PageMenu.Visibility == Visibility.Visible && (key == Key.Up || key == Key.Down))
                {
                    e.Handled = true;
                    int current = Array.FindIndex(_tabButtons, button => button.IsKeyboardFocused);
                    if (current < 0) current = _activeTabIndex;
                    _tabButtons[(current + (key == Key.Up ? -1 : 1) + _tabButtons.Length) % _tabButtons.Length].Focus();
                }
                return;
            }

            e.Handled = true;

            if (key == Key.Escape)
            {
                StopHotkeyRecording();
                return;
            }

            if (key == Key.Back || key == Key.Delete)
            {
                ApplyRecordedHotkey(_recordingSlot, string.Empty);
                return;
            }

            if (IsModifierWpfKey(key))
            {
                return;
            }

            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0)
            {
                return;
            }

            var mods = Keyboard.Modifiers;
            var chord = new KeyChord((VirtualKeyCode)vk)
            {
                Ctrl = (mods & ModifierKeys.Control) != 0,
                Alt = (mods & ModifierKeys.Alt) != 0,
                Shift = (mods & ModifierKeys.Shift) != 0,
                Win = (mods & ModifierKeys.Windows) != 0
            };

            var sequence = HotkeySequence.FromChord(chord);
            if (!sequence.Validate(out _))
            {
                HotkeyHintText.Text = "请同时按住 Ctrl、Alt 或 Win";
                return;
            }

            ApplyRecordedHotkey(_recordingSlot, sequence.ToString());
        }

        private void ApplyRecordedHotkey(string slot, string hotkeyValue)
        {
            string conflict = FindConflict(slot, hotkeyValue);
            if (conflict != null)
            {
                HotkeyHintText.Foreground = (Brush)Resources["Warn"];
                HotkeyHintText.Text = $"与{conflict}冲突，请换一个组合键";
                var button = slot switch
                {
                    "Region" => HotkeyRegionBtn,
                    "Fullscreen" => HotkeyFullscreenBtn,
                    "QuickSaveFullscreen" => HotkeyQuickSaveFullscreenBtn,
                    _ => HotkeyPinBtn
                };
                button.Content = HotkeyManager.GetLocalizedHotkeyStringFromString(hotkeyValue);
                button.ToolTip = HotkeyHintText.Text;
                return;
            }

            var (previous, recipe, assign) = GetHotkeyBinding(slot);
            assign(hotkeyValue);
            bool synced = SyncHotkeysLive();
            if (!synced || TriggerManager.Instance.FindHotkeyTriggerForRecipe(recipe)?.IsRegistrationFailed == true)
            {
                assign(previous);
                SyncHotkeysLive();
                HotkeyHintText.Foreground = (Brush)Resources["Warn"];
                HotkeyHintText.Text = "未能生效，原按键已保留";
                return;
            }

            StopHotkeyRecording();
            SaveIniQuietly();
        }

        private (string Previous, string Recipe, Action<string> Assign) GetHotkeyBinding(string slot)
        {
            switch (slot)
            {
                case "Region": return (_conf.RegionHotkey, RecipeManager.RecipeIdRegion, value => _conf.RegionHotkey = value);
                case "Fullscreen": return (_conf.FullscreenHotkey, RecipeManager.RecipeIdFullScreen, value => _conf.FullscreenHotkey = value);
                case "QuickSaveFullscreen": return (_conf.QuickSaveFullscreenHotkey, RecipeManager.RecipeIdQuickSaveFullScreen, value => _conf.QuickSaveFullscreenHotkey = value);
                case "Pin": return (_conf.ClipboardHotkey, RecipeManager.RecipeIdClipboard, value => _conf.ClipboardHotkey = value);
                default: throw new ArgumentOutOfRangeException(nameof(slot));
            }
        }

        private void ResetHotkeys_Click(object sender, RoutedEventArgs e)
        {
            StopHotkeyRecording();
            _conf.RegionHotkey = "F1";
            _conf.FullscreenHotkey = "Alt + F1";
            _conf.QuickSaveFullscreenHotkey = "F12";
            _conf.ClipboardHotkey = "F3";
            SaveIniQuietly();
            SyncHotkeysLive();
            RefreshHotkeyButtons();
        }

        private static bool SyncHotkeysLive()
        {
            try
            {
                TriggerManager.Instance.SyncRecipeTriggers(RecipeManager.Instance.GetAllRecipes());
                SimpleServiceProvider.Current.GetInstance<IGreenshotShell>(isOptional: true)?.UpdateUi();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to sync recipe hotkeys", ex);
                return false;
            }
        }

        private static bool IsModifierWpfKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

        #endregion

        #region Tab 2 Handlers (About & On-Demand Update Check)

        private void PopulateDisplaysAndPaths()
        {
            string ver = LumeShotUpdateChecker.GetCurrentVersionText();
            VersionSubtitleText.Text = $"v{ver}";

            string cfgDir = IniConfigRegistry.Get()?.OverrideDirectory ?? AppContext.BaseDirectory;
            OpenConfigFolderBtn.ToolTip = Path.Combine(cfgDir, "lumeshot.ini");
        }

        private void OpenGitHub_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(LumeShotUpdateChecker.RepoUrl);
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't open url '{url}'", ex);
            }
        }

        private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
        {
            SaveIniQuietly();
            string dir = IniConfigRegistry.Get()?.OverrideDirectory ?? AppContext.BaseDirectory;
            OpenInExplorer(dir);
        }

        private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumeShot");
            if (!Directory.Exists(logDir))
            {
                Directory.CreateDirectory(logDir);
            }
            OpenInExplorer(logDir);
        }

        private static void OpenInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't open folder '{path}'", ex);
            }
        }

        #endregion

        #region Window appearance and placement

        private void TrySetWindowIcon()
        {
            try
            {
                var uri = new Uri("pack://application:,,,/icons/applicationIcon/icon.ico", UriKind.Absolute);
                var frame = BitmapFrame.Create(uri);
                frame.Freeze();
                Icon = frame;
                return;
            }
            catch
            {
                // Fall back to embedded icon resource when hosted outside a WPF Application (e.g. automated tests)
            }

            try
            {
                using var ico = GreenshotResources.GetGreenshotIcon();
                if (ico != null)
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    Icon = src;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Couldn't set window icon", ex);
            }
        }

        private void CenterOnActiveMonitor()
        {
            try
            {
                var cursor = System.Windows.Forms.Cursor.Position;
                var screen = System.Windows.Forms.Screen.FromPoint(cursor);
                var work = screen.WorkingArea;

                double monScale = 1.0;
                var hMon = MonitorFromPoint(new NativePt { X = cursor.X, Y = cursor.Y }, 2);
                if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                {
                    monScale = dpiX / 96.0;
                }

                int inset = (int)Math.Round(12 * monScale);
                // Keep the compact layout fully visible before reserving space around the window.
                int Fit(double desired, int available, int minimum) => Math.Min(available,
                    Math.Min((int)Math.Round(desired * monScale), Math.Max((int)Math.Ceiling(minimum * monScale), available - 2 * inset)));
                int pw = Fit(Width, work.Width, CompactWidth);
                int ph = Fit(Height, work.Height, CompactHeight);
                double clientFit = Math.Min(pw / (CompactWidth * monScale), ph / (CompactHeight * monScale));
                if (clientFit < 1)
                {
                    pw = Math.Min(pw, (int)Math.Round(Width * monScale * clientFit));
                    ph = Math.Min(ph, (int)Math.Round(Height * monScale * clientFit));
                }
                int px = work.Left + (work.Width - pw) / 2;
                int py = work.Top + (work.Height - ph) / 2;

                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    const uint swpFlags = 0x0004 | 0x0010; // SWP_NOZORDER | SWP_NOACTIVATE
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, swpFlags);
                }
                else
                {
                    Width = pw / monScale;
                    Height = ph / monScale;
                    Left = px / monScale;
                    Top = py / monScale;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Couldn't center settings window on active monitor", ex);
            }
        }

        #endregion
    }
}
