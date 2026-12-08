using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
using Greenshot.Recipes;
using Greenshot.Recipes.Triggers;
using Greenshot.Shell;
using Greenshot.Views;
using log4net;

namespace Greenshot.Settings.Views
{
    /// <summary>
    /// Plain Frame monochrome frosted-glass 4-tab settings panel for LumeShot.
    /// Instant-apply settings with live Win11 DWM Acrylic translucency, HDR display diagnostics, and Snipaste-style hotkey recording.
    /// </summary>
    public partial class LumeShotSettingsWindow : Window
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(LumeShotSettingsWindow));

        private readonly ICoreConfiguration _conf;
        private readonly Button[] _tabButtons;
        private readonly FrameworkElement[] _tabPages;
        private int _activeTabIndex;
        private bool _isLoading = true;
        private bool _acrylicActive;
        private CompositionGlassBackdrop _compositionBackdrop;

        // Active hotkey recording target ("Region", "Fullscreen", "LastRegion", "Pin") or null
        private string _recordingSlot;
        private bool _checkingUpdate;
        private string _pendingUpdateUrl;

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
            _tabButtons = new[] { TabBtnGeneral, TabBtnCapture, TabBtnHotkeys, TabBtnAbout };
            _tabPages = new FrameworkElement[] { PageGeneral, PageCapture, PageHotkeys, PageAbout };

            Loaded += OnWindowLoaded;
            PreviewKeyDown += OnWindowPreviewKeyDown;
            ThemeManager.Instance.PaletteChanged += OnExternalPaletteChanged;

            LoadAllValues();
            UpdateWindowTintBrush();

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
                "capture" or "hdr" => 1,
                "hotkeys" or "hotkey" or "shortcuts" => 2,
                "about" or "info" => 3,
                _ => 0
            };
            SwitchTab(index, animate: IsLoaded);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            CenterOnActiveMonitor();

            int frost = Math.Max(0, Math.Min(100, _conf?.FrostStrength ?? 50));

            _compositionBackdrop = new CompositionGlassBackdrop();
            _acrylicActive = _compositionBackdrop.Attach(this, isDark: true, frost);
            if (!_acrylicActive)
            {
                _compositionBackdrop.Dispose();
                _compositionBackdrop = null;
            }

            UpdateWindowTintBrush();
            Greenshot.Pin.PinManager.NotifyAppearanceChanged();
        }

        protected override void OnClosed(EventArgs e)
        {
            StopHotkeyRecording();
            ThemeManager.Instance.PaletteChanged -= OnExternalPaletteChanged;
            _compositionBackdrop?.Dispose();
            _compositionBackdrop = null;
            SaveIniQuietly();
            base.OnClosed(e);
            PooledMemory.ReleaseWhenIdle(this);
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            int frost = Math.Max(0, Math.Min(100, _conf?.FrostStrength ?? 50));
            if (_compositionBackdrop != null && _compositionBackdrop.IsCompositionActive)
            {
                _compositionBackdrop.Update(isDark: true, frost);
                _compositionBackdrop.SyncBoundsAndZOrder(forceShow: true);
            }
            UpdateWindowTintBrush();

            UpdateTabIndicator(_activeTabIndex, animate: false);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            InnerRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            WindowScale.ScaleX = 1.0;
            WindowScale.ScaleY = 1.0;
        }

        private void OnExternalPaletteChanged()
        {
            if (!IsLoaded)
            {
                return;
            }

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                int frost = Math.Max(0, Math.Min(100, _conf?.FrostStrength ?? 50));
                if (_compositionBackdrop != null && _compositionBackdrop.IsCompositionActive)
                    _compositionBackdrop.Update(isDark: true, frost);
                else
                    WindowFrameTheme.UpdateFrostedTheme(this, isDark: true, frost);
                UpdateWindowTintBrush();
            }));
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

        private void TabButton_Click(object sender, RoutedEventArgs e)
        {
            StopHotkeyRecording();
            if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int idx))
            {
                SwitchTab(idx, animate: true);
            }
        }

        private void SwitchTab(int index, bool animate)
        {
            if (index < 0 || index >= _tabPages.Length)
            {
                index = 0;
            }

            _activeTabIndex = index;
            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            }

            if (index == 3)
            {
                PopulateDisplaysAndPaths();
            }

            UpdateTabButtonForegrounds();
            if (IsLoaded)
            {
                UpdateTabIndicator(index, animate);
                if (animate)
                {
                    var page = _tabPages[index];
                    page.RenderTransform = new TranslateTransform(0, 5);
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    page.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                    ((TranslateTransform)page.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                }
            }
        }

        private void UpdateTabButtonForegrounds()
        {
            var activeBrush = (Brush)Resources["PfTextPrimary"];
            var mutedBrush = (Brush)Resources["PfTextMuted"];
            for (int i = 0; i < _tabButtons.Length; i++)
            {
                _tabButtons[i].Foreground = i == _activeTabIndex ? activeBrush : mutedBrush;
                _tabButtons[i].FontWeight = i == _activeTabIndex ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }

        private void UpdateTabIndicator(int index, bool animate)
        {
            if (index < 0 || index >= _tabButtons.Length)
            {
                return;
            }

            var btn = _tabButtons[index];
            btn.UpdateLayout();
            var origin = btn.TranslatePoint(new Point(0, 0), TabHeaderPanel);
            double textWidth = Math.Max(22, btn.ActualWidth - btn.Padding.Right);
            double targetX = origin.X;

            if (!animate)
            {
                TabIndicator.BeginAnimation(WidthProperty, null);
                TabIndicatorTransform.BeginAnimation(TranslateTransform.XProperty, null);
                TabIndicator.Width = textWidth;
                TabIndicatorTransform.X = targetX;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(180);
            TabIndicator.BeginAnimation(WidthProperty, new DoubleAnimation(TabIndicator.ActualWidth, textWidth, dur) { EasingFunction = ease });
            TabIndicatorTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(TabIndicatorTransform.X, targetX, dur) { EasingFunction = ease });
        }

        #region Load & Persist Settings

        private void LoadAllValues()
        {
            _isLoading = true;
            try
            {
                // Tab 0: General (Dark-only, OSD always on, silent capture)
                int frost = Math.Max(0, Math.Min(100, _conf.FrostStrength));
                FrostSlider.Value = frost;
                FrostValueText.Text = $"{frost}";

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

                // Tab 1: Capture & HDR
                WgcSwitch.IsChecked = _conf.UseGraphicsCapture;
                HdrSwitch.IsChecked = _conf.CaptureHdr;
                FreezeScreenRadio.IsChecked = _conf.CaptureFreezeScreen;
                LiveScreenRadio.IsChecked = !_conf.CaptureFreezeScreen;

                bool isFull = _conf.ScreenCaptureMode == ScreenCaptureMode.FullScreen;
                ScopeAllMonitorsRadio.IsChecked = isFull;
                ScopeActiveMonitorRadio.IsChecked = !isFull;

                ZoomerSwitch.IsChecked = _conf.ZoomerEnabled;
                MousePointerSwitch.IsChecked = _conf.CaptureMousepointer;

                bool isJpg = string.Equals(_conf.OutputFileFormat, WellKnownFileFormats.Jpg, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(_conf.OutputFileFormat, "jpeg", StringComparison.OrdinalIgnoreCase);
                FormatJpgRadio.IsChecked = isJpg;
                FormatPngRadio.IsChecked = !isJpg;
                CopyPathSwitch.IsChecked = _conf.OutputFileCopyPathToClipboard;

                // Tab 2: Hotkeys
                RefreshHotkeyButtons();

                // Tab 3: About
                PopulateDisplaysAndPaths();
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
            BrowseFolderBtn.ToolTip = full;
        }

        private static string FormatCompactFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "未设置";
            string trimmed = path.TrimEnd('\\', '/');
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

        private void FrostSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            int val = (int)Math.Round(e.NewValue);
            if (FrostValueText != null)
            {
                FrostValueText.Text = $"{val}";
            }

            if (_isLoading || _conf == null) return;

            _conf.FrostStrength = val;
            if (_compositionBackdrop != null && _compositionBackdrop.IsCompositionActive)
                _compositionBackdrop.Update(isDark: true, val);
            else
                WindowFrameTheme.UpdateFrostedTheme(this, isDark: true, val);
            UpdateWindowTintBrush();
            Greenshot.Pin.PinManager.NotifyAppearanceChanged();
        }

        private void FrostSlider_SaveTrigger(object sender, MouseButtonEventArgs e)
        {
            if (!_isLoading)
            {
                SaveIniQuietly();
            }
        }

        private void AutostartSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;

            bool enable = AutostartSwitch.IsChecked == true;
            if (enable)
            {
                StartupHelper.EnableAutostart();
                CinemaOsdWindow.ShowMessage("已开启开机静默自启动");
            }
            else
            {
                StartupHelper.DisableAutostart();
                CinemaOsdWindow.ShowMessage("已关闭开机自启动");
            }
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

        #region Tab 1 Handlers (Capture & HDR)

        private void CaptureSettingSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;

            _conf.UseGraphicsCapture = WgcSwitch.IsChecked == true;
            _conf.CaptureHdr = HdrSwitch.IsChecked == true;
            _conf.ZoomerEnabled = ZoomerSwitch.IsChecked == true;
            _conf.CaptureMousepointer = MousePointerSwitch.IsChecked == true;
            _conf.OutputFileCopyPathToClipboard = CopyPathSwitch.IsChecked == true;
            SaveIniQuietly();
        }

        private void FreezeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            _conf.CaptureFreezeScreen = FreezeScreenRadio.IsChecked == true;
            SaveIniQuietly();
        }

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

        #region Tab 2 Handlers (Hotkeys)

        private void RefreshHotkeyButtons()
        {
            bool anyConflict = false;
            anyConflict |= SetKeycapText(HotkeyRegionBtn, _conf.RegionHotkey, "Region", RecipeManager.RecipeIdRegion);
            anyConflict |= SetKeycapText(HotkeyFullscreenBtn, _conf.FullscreenHotkey, "Fullscreen", RecipeManager.RecipeIdFullScreen);
            anyConflict |= SetKeycapText(HotkeyLastRegionBtn, _conf.LastregionHotkey, "LastRegion", RecipeManager.RecipeIdLastRegion);
            anyConflict |= SetKeycapText(HotkeyPinBtn, _conf.ClipboardHotkey, "Pin", RecipeManager.RecipeIdClipboard);

            if (_recordingSlot == null)
            {
                HotkeyHintText.Text = anyConflict
                    ? "● 橙色按键表示已被其他程序占用，点击重新录入即可 · Esc 取消 · Backspace 清空"
                    : "点击按键框直接录入 · Esc 取消 · Backspace 清空";
                if (anyConflict)
                {
                    var warnFg = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xA8, 0x4C));
                    warnFg.Freeze();
                    HotkeyHintText.Foreground = warnFg;
                }
                else
                {
                    HotkeyHintText.Foreground = (Brush)Resources["PfTextMuted"];
                }
            }
        }

        private bool SetKeycapText(Button btn, string hotkey, string slot, string recipeId)
        {
            bool isRecording = string.Equals(_recordingSlot, slot, StringComparison.Ordinal);
            if (isRecording)
            {
                btn.Content = "按下组合键...";
                btn.Background = (Brush)Resources["PfKeycapRecordingBg"];
                btn.BorderBrush = (Brush)Resources["PfAccentBar"];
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
                    conflict = trigger?.IsRegistrationFailed == true;
                }
                catch
                {
                    // Safe in standalone test hosts
                }
            }

            btn.Content = isEmpty ? "未设置" : (conflict ? $"● {display}" : display);
            if (conflict)
            {
                var bg = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0x9F, 0x0A));
                bg.Freeze();
                var bd = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0x9F, 0x0A));
                bd.Freeze();
                btn.Background = bg;
                btn.BorderBrush = bd;
                btn.ToolTip = $"快捷键 {display} 已被其他程序占用，点击重新录入";
            }
            else
            {
                btn.Background = (Brush)Resources["PfKeycapBg"];
                btn.BorderBrush = (Brush)Resources["PfKeycapBorder"];
                btn.ToolTip = "点击录入快捷键";
            }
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
            HotkeyHintText.Text = "正在录入快捷键：请按下目标键或组合键 · Esc 取消 · Backspace 清空";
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
            HotkeyHintText.Text = "点击右侧按键框后直接按下新组合键生效 · Esc 取消录入 · Backspace 清空";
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
                    Close();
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
                HotkeyHintText.Text = "普通字母/数字键需搭配 Ctrl / Alt / Win 修饰键（F1–F12 / PrintScreen 可单独使用）";
                return;
            }

            ApplyRecordedHotkey(_recordingSlot, sequence.ToString());
        }

        private void ApplyRecordedHotkey(string slot, string hotkeyValue)
        {
            switch (slot)
            {
                case "Region": _conf.RegionHotkey = hotkeyValue; break;
                case "Fullscreen": _conf.FullscreenHotkey = hotkeyValue; break;
                case "LastRegion": _conf.LastregionHotkey = hotkeyValue; break;
                case "Pin": _conf.ClipboardHotkey = hotkeyValue; break;
            }

            StopHotkeyRecording();
            SaveIniQuietly();
            SyncHotkeysLive();
            CinemaOsdWindow.ShowMessage(string.IsNullOrEmpty(hotkeyValue) ? "快捷键已清除" : $"快捷键已更新 · {hotkeyValue}");
        }

        private void ResetHotkeys_Click(object sender, RoutedEventArgs e)
        {
            StopHotkeyRecording();
            _conf.RegionHotkey = "F1";
            _conf.WindowHotkey = string.Empty;
            _conf.FullscreenHotkey = "Alt + F1";
            _conf.LastregionHotkey = "Shift + F1";
            _conf.ClipboardHotkey = "F3";
            SaveIniQuietly();
            SyncHotkeysLive();
            RefreshHotkeyButtons();
            CinemaOsdWindow.ShowMessage("已恢复 Snipaste 默认快捷键");
        }

        private static void SyncHotkeysLive()
        {
            try
            {
                TriggerManager.Instance.SyncRecipeTriggers(RecipeManager.Instance.GetAllRecipes());
                SimpleServiceProvider.Current.GetInstance<IGreenshotShell>(isOptional: true)?.UpdateUi();
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to sync recipe hotkeys", ex);
            }
        }

        private static bool IsModifierWpfKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

        #endregion

        #region Tab 3 Handlers (About & On-Demand Update Check)

        private void PopulateDisplaysAndPaths()
        {
            string ver = LumeShotUpdateChecker.GetCurrentVersionText();
            VersionSubtitleText.Text = $"v{ver} · Windows 11 轻量截屏与贴图";

            string cfgDir = IniConfigRegistry.Get()?.OverrideDirectory ?? AppContext.BaseDirectory;
            OpenConfigFolderBtn.ToolTip = Path.Combine(cfgDir, "lumeshot.ini");
        }

        private void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_checkingUpdate) return;

            if (!string.IsNullOrEmpty(_pendingUpdateUrl))
            {
                OpenUrl(_pendingUpdateUrl);
                return;
            }

            CheckUpdateAsync().FireAndLog("Check LumeShot updates", Log);
        }

        private async Task CheckUpdateAsync()
        {
            _checkingUpdate = true;
            CheckUpdateBtn.IsEnabled = false;
            CheckUpdateBtn.Content = "检查中…";
            UpdateStatusText.Text = "正在连接 GitHub 获取最新版本…";
            UpdateStatusText.Foreground = (Brush)Resources["PfTextMuted"];

            try
            {
                var result = await LumeShotUpdateChecker.CheckLatestAsync();
                if (!IsLoaded) return;

                switch (result.Status)
                {
                    case UpdateCheckStatus.UpdateAvailable:
                        _pendingUpdateUrl = result.DownloadUrl;
                        UpdateStatusText.Text = $"发现新版本 v{result.LatestVersion}（当前 v{result.CurrentVersion}）";
                        UpdateStatusText.Foreground = (Brush)Resources["PfTextPrimary"];
                        CheckUpdateBtn.Content = "前往下载";
                        break;

                    case UpdateCheckStatus.UpToDate:
                        UpdateStatusText.Text = $"已是最新版本 (v{result.CurrentVersion})";
                        UpdateStatusText.Foreground = (Brush)Resources["PfTextSecondary"];
                        CheckUpdateBtn.Content = "检查更新";
                        break;

                    case UpdateCheckStatus.NoReleaseYet:
                        UpdateStatusText.Text = $"当前为最新本地版本 (v{result.CurrentVersion})";
                        UpdateStatusText.Foreground = (Brush)Resources["PfTextSecondary"];
                        CheckUpdateBtn.Content = "检查更新";
                        break;

                    default:
                        UpdateStatusText.Text = "暂时无法连接 GitHub，请稍后重试";
                        UpdateStatusText.Foreground = (Brush)Resources["PfTextMuted"];
                        CheckUpdateBtn.Content = "重试";
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Update check failed", ex);
                if (IsLoaded)
                {
                    UpdateStatusText.Text = "暂时无法连接 GitHub，请稍后重试";
                    CheckUpdateBtn.Content = "重试";
                }
            }
            finally
            {
                _checkingUpdate = false;
                if (IsLoaded)
                {
                    CheckUpdateBtn.IsEnabled = true;
                }
            }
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
            string dir = IniConfigRegistry.Get()?.OverrideDirectory ?? AppContext.BaseDirectory;
            OpenInExplorer(dir);
        }

        private void OpenIniFile_Click(object sender, RoutedEventArgs e)
        {
            SaveIniQuietly();
            string dir = IniConfigRegistry.Get()?.OverrideDirectory ?? AppContext.BaseDirectory;
            string iniPath = Path.Combine(dir, "lumeshot.ini");
            if (File.Exists(iniPath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(iniPath) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    Log.Warn("Couldn't open lumeshot.ini", ex);
                }
            }
            else
            {
                OpenInExplorer(dir);
            }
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

        #region Plain Frame Obsidian Dark Glass Resources

        private void UpdateWindowTintBrush()
        {
            if (!_acrylicActive)
            {
                SetBrush("PfWindowBg", Color.FromRgb(0x16, 0x16, 0x1A));
                return;
            }

            // CompositionGlassBackdrop renders GPU GaussianBlur + smoked obsidian tint directly behind this transparent WPF layer;
            // WPF adds only an ultra-delicate top specular sheen + 1/255 alpha hit-test surface.
            var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 0.0));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x03, 0xFF, 0xFF, 0xFF), 0.18));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x01, 0x00, 0x00, 0x00), 1.0));
            sheen.Freeze();
            Resources["PfWindowBg"] = sheen;
        }

        private void SetBrush(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Resources[key] = brush;
        }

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

                int pw = Math.Min(work.Width, (int)Math.Round(Width * monScale));
                int ph = Math.Min(work.Height, (int)Math.Round(Height * monScale));
                int px = work.Left + (work.Width - pw) / 2;
                int py = work.Top + (work.Height - ph) / 2;

                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    const uint swpFlags = 0x0004 | 0x0010; // SWP_NOZORDER | SWP_NOACTIVATE
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, swpFlags);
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
