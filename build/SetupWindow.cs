// This window and its embedded XAML also run inside the standalone uninstall stub.
// Keep compatible with the .NET Framework C# compiler used by build-release.ps1.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;

namespace LumeShotSetup
{
    internal sealed class SetupWindow : Window
    {
        private enum Page { Options, Working, Finished, Damaged }

        private readonly bool _uninstall;
        private readonly bool _zh;
        private readonly string _version = SetupEngine.GetAppVersion();
        private readonly Action<SetupRequest, Action<double, string>> _execute;
        private readonly Grid _view;
        private readonly TextBox _editor;
        private readonly CheckBox _desktop, _autostart, _removePrefs;
        private readonly Button _primary, _secondary, _folderLink, _pathButton, _close;
        private string _directory, _previousVersion, _displayPath;
        private Page _page;
        private bool _editing;
        private int _operation;
        internal bool Updating { get { return !_uninstall && _previousVersion != null; } }
        private bool Purge { get { return _uninstall && _removePrefs.IsChecked == true; } }
        private string Label(string zh, string en) { return _zh ? zh : en; }

        private T Element<T>(string name) where T : class
        {
            return (T)_view.FindName(name);
        }

        internal SetupWindow(bool uninstall, string directory, bool chinese, Action<SetupRequest, Action<double, string>> execute)
        {
            _uninstall = uninstall;
            _zh = chinese;
            _execute = execute;
            Title = _uninstall ? Label("卸载 LumeShot", "Uninstall LumeShot") : Label("安装 LumeShot", "Install LumeShot");
            Width = 476;
            Height = 324;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            using (var stream = typeof(SetupWindow).Assembly.GetManifestResourceStream("LumeShot.SetupWindow.xaml"))
                _view = (Grid)XamlReader.Load(stream);
            Content = _view;
            Background = _view.Background;
            if (!_zh)
            {
                _view.Tag = "English";
                TextElement.SetFontFamily(_view, new FontFamily("Segoe UI, Microsoft YaHei UI"));
            }

            _editor = Element<TextBox>("PathEditor");
            _desktop = Element<CheckBox>("Desktop");
            _autostart = Element<CheckBox>("Autostart");
            _removePrefs = Element<CheckBox>("RemovePrefs");
            _primary = Element<Button>("Primary");
            _secondary = Element<Button>("Secondary");
            _close = Element<Button>("CloseButton");
            _pathButton = Element<Button>("PathButton");
            _folderLink = Element<Button>("FolderLink");
            _desktop.Content = Label("创建桌面快捷方式", "Create desktop shortcut");
            _autostart.Content = Label("开机静默启动", "Start with Windows");
            _removePrefs.Content = Label("同时删除设置和日志", "Delete settings and logs");
            _removePrefs.Checked += OnPurgeChanged;
            _removePrefs.Unchecked += OnPurgeChanged;
            _close.ToolTip = Label("关闭 (Esc)", "Close (Esc)");
            AutomationProperties.SetName(_close, Label("关闭", "Close"));
            AutomationProperties.SetName(_editor, Label("安装目录", "Installation folder"));
            AutomationProperties.SetName(Element<ProgressBar>("Track"), Label("安装进度", "Installation progress"));
            _close.Click += delegate { Close(); };
            _secondary.Click += delegate { Close(); };
            _primary.Click += OnPrimaryClick;
            _pathButton.Click += delegate { EditPath(); };
            _editor.LostKeyboardFocus += delegate { EndEdit(true); };
            _folderLink.Click += delegate { if (_page == Page.Finished) OpenTarget(false); else Browse(); };
            Element<Grid>("Header").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.LeftButton == MouseButtonState.Pressed && !_close.IsMouseOver)
                    try { DragMove(); } catch (InvalidOperationException) { }
            };
            PreviewKeyDown += OnKey;
            SizeChanged += delegate { Fit(ActualWidth, ActualHeight); };
            Loaded += delegate { Reveal(_view); };
            SetDirectory(directory);
        }

        internal void SetOptions(bool desktop, bool autostart)
        {
            _desktop.IsChecked = desktop;
            _autostart.IsChecked = autostart;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref uint value, int size);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            uint square = 1; // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(handle, 33, ref square, sizeof(uint));
            var work = Forms.Screen.FromHandle(handle).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            Width = Math.Min(Width, work.Width / dpi.DpiScaleX);
            Height = Math.Min(Height, work.Height / dpi.DpiScaleY);
        }

        // Shrink only the masthead for a short work area. Below 476 x 288, scale the whole design.
        internal void Fit(double width, double height)
        {
            if (width <= 0 || height <= 0) return;
            var scale = Element<ScaleTransform>("ClientScale");
            double factor = Math.Min(1, Math.Min(width / 476, height / 288));
            scale.ScaleX = scale.ScaleY = factor;
            Element<Grid>("Header").Tag = height / factor < 313 ? "Compact" : null;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_page == Page.Working) e.Cancel = true;
        }

        private static void Reveal(FrameworkElement element)
        {
            if (!SystemParameters.ClientAreaAnimation || !element.IsLoaded) return;
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(.7, 1, TimeSpan.FromMilliseconds(90))
            {
                FillBehavior = FillBehavior.Stop
            });
        }

        private void ChangePage(Page page)
        {
            bool changed = page != _page;
            _page = page;
            bool busy = page == Page.Working;
            _close.IsEnabled = !busy;
            Show("Footer", !busy);
            Show("Progress", busy);
            Show("Hotkeys", page == Page.Finished && !_uninstall && !Updating);
            Show("Desktop", page == Page.Options && !_uninstall);
            Show("Autostart", page == Page.Options && !_uninstall);
            Show("RemovePrefs", page == Page.Options && _uninstall);
            Show("Indeterminate", busy && _uninstall);
            Show("Track", busy && !_uninstall);
            Show("PathButton", false);
            Show("FolderLink", false);
            _primary.IsDefault = !_uninstall || page == Page.Finished;
            _primary.Background = (Brush)_view.Resources[_uninstall && page == Page.Options ? "Danger" : "Ink"];
            foreach (string name in new[] { "Percentage", "LineA", "LineB", "DetailA", "DetailB", "Error" })
                Text(name, null);
            var bar = Element<TranslateTransform>("SlidingBar");
            bar.BeginAnimation(TranslateTransform.XProperty, null);
            if (busy && _uninstall && SystemParameters.ClientAreaAnimation)
                bar.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-256, 256, TimeSpan.FromMilliseconds(960))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            if (!changed || !IsLoaded || !SystemParameters.ClientAreaAnimation) return;
            Reveal(Element<Grid>("Body"));
            Element<TranslateTransform>("SunPosition").BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-7, 0, TimeSpan.FromMilliseconds(145))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }

        private void Show(string element, bool show)
        {
            Element<UIElement>(element).Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Text(string name, string value, string tip = null)
        {
            var label = Element<TextBlock>(name);
            label.Text = value ?? "";
            label.ToolTip = tip;
            label.Visibility = String.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Headings(string title, string first, string second)
        {
            Text("Heading", title);
            Text("HeadA", first);
            Text("HeadB", second);
        }

        private string VersionLabel()
        {
            if (Updating && _page != Page.Finished && _previousVersion != _version)
                return "v" + _previousVersion + "   →   v" + _version;
            return "v" + (_uninstall ? _previousVersion ?? _version : _version) + "   ·   Windows x64";
        }

        private void Actions(string primary, string secondary = null)
        {
            _primary.Content = primary;
            _secondary.Content = secondary;
            Show("Secondary", secondary != null);
            Text("Version", VersionLabel());
        }

        private void Error(string message, Exception cause = null)
        {
            Show("Version", false);
            Text("Error", message, cause == null ? null : cause.Message);
        }

        private void SetDirectory(string directory)
        {
            _directory = (directory ?? "").Trim().Trim('"');
            _previousVersion = SetupEngine.InstalledVersion(_directory);
            _displayPath = CompactPath(_directory);
            ShowOptions();
        }

        // Keep the drive and the end of a long path. Editing and file operations always use the full value.
        private static string CompactPath(string path)
        {
            var font = new Typeface("Segoe UI, Microsoft YaHei UI");
            Func<string, bool> fits = s => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                font, 14, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace <= 190;
            if (path.Length < 100 && fits(path)) return path;
            string prefix = (path.Length >= 3 && path[1] == ':' ? path.Substring(0, 3) : "") + "…";
            string tail = "";
            for (int i = path.Length - 1; i > 2; i--)
            {
                if (path[i] != '\\' && path[i] != '/') continue;
                if (path.Length - i > 100 || !fits(prefix + path.Substring(i))) break;
                tail = path.Substring(i);
            }
            if (tail.Length > 0) return prefix + tail;
            for (int i = path.Length - 1; i >= 0 && path.Length - i <= 100; i--)
            {
                if (Char.IsLowSurrogate(path[i])) continue;
                if (!fits(prefix + path.Substring(i))) break;
                tail = path.Substring(i);
            }
            return prefix + tail;
        }

        private void ShowOptions()
        {
            ChangePage(Page.Options);
            string cancel = Label("取消", "Cancel");
            if (_uninstall)
            {
                Headings(Label("卸载", "Uninstall"), Label("卸载内容", "To remove"), Label("个人数据", "Personal data"));
                Text("LineA", Label("程序、快捷方式和启动项", "App, shortcuts and startup"));
                Text("DetailA", _displayPath, _directory);
                Actions(Label("确认卸载", "Uninstall"), cancel);
                UpdatePurgeWarning();
                return;
            }
            Headings(Updating ? Label("更新", "Update") : Label("安装", "Install"),
                Label("安装位置", "Location"), Label("安装选项", "Options"));
            _pathButton.Content = _directory.Length == 0 ? Label("未选择目录", "No folder selected") : _displayPath;
            _pathButton.ToolTip = _directory.Length == 0 ? Label("编辑目录", "Edit folder") : _directory;
            AutomationProperties.SetName(_pathButton, Label("编辑安装目录 ", "Edit installation folder ") + _directory);
            Show("PathButton", true);
            _folderLink.Content = Label("更改目录 ↗", "Change folder ↗");
            Show("FolderLink", _directory.Length > 0);
            Actions(Updating ? Label("立即更新", "Update") : Label("立即安装", "Install"), cancel);
            if (_directory.Length == 0)
            {
                Error(Label("请选择可写入的本地文件夹。", "Choose a writable local folder."));
                _primary.Content = Label("选择目录", "Choose folder");
            }
            else if (!SetupEngine.IsLocalFolder(_directory))
            {
                Error(Label("请输入完整的本地文件夹路径。", "Enter a full local folder path."));
                _primary.Content = Label("编辑目录", "Edit folder");
            }
        }

        private void OnPurgeChanged(object sender, RoutedEventArgs e)
        {
            if (_page == Page.Options) UpdatePurgeWarning();
        }

        private void UpdatePurgeWarning()
        {
            _primary.Content = Purge ? Label("卸载并清除设置", "Uninstall & clear") : Label("确认卸载", "Uninstall");
            Text("DetailB", Purge
                ? Label("设置和日志删除后无法恢复", "This cannot be undone.")
                : Label("已保存的截图不受影响", "Saved captures will be kept."));
        }

        private void EditPath()
        {
            if (_uninstall || _editing || _page != Page.Options) return;
            _editing = true;
            _editor.Text = _directory;
            Show("PathButton", false);
            _editor.Visibility = Visibility.Visible;
            _editor.Focus();
            _editor.SelectAll();
        }

        private void EndEdit(bool save)
        {
            if (!_editing) return;
            _editing = false;
            _editor.Visibility = Visibility.Collapsed;
            Show("PathButton", true);
            if (save && _editor.Text != _directory) SetDirectory(_editor.Text);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (_page == Page.Working) return;
            if (_editing && (e.Key == Key.Escape || e.Key == Key.Enter))
            {
                EndEdit(e.Key == Key.Enter);
                _pathButton.Focus();
            }
            else if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.F2 || (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)) EditPath();
            else return;
            e.Handled = true;
        }

        private sealed class DialogOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public DialogOwner(Window window) { Handle = new WindowInteropHelper(window).Handle; }
        }

        private void Browse()
        {
            using (var dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = Label("选择 LumeShot 安装目录", "Choose the LumeShot installation folder");
                dialog.SelectedPath = SetupEngine.IsLocalFolder(_directory) && Directory.Exists(_directory)
                    ? _directory : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (dialog.ShowDialog(new DialogOwner(this)) != Forms.DialogResult.OK ||
                    String.IsNullOrWhiteSpace(dialog.SelectedPath)) return;
                var selected = new DirectoryInfo(dialog.SelectedPath);
                SetDirectory(selected.Name.Equals(SetupEngine.AppName, StringComparison.OrdinalIgnoreCase)
                    ? selected.FullName : Path.Combine(selected.FullName, SetupEngine.AppName));
            }
        }

        private async void OnPrimaryClick(object sender, RoutedEventArgs e)
        {
            if (_page == Page.Working) return;
            if (_page == Page.Damaged || (_page == Page.Finished && _uninstall)) { Close(); return; }
            if (_page == Page.Finished) { OpenTarget(true); return; }
            EndEdit(true);
            if (_directory.Length == 0) { Browse(); return; }
            if (!_uninstall && !SetupEngine.IsLocalFolder(_directory)) { EditPath(); return; }

            var job = new SetupRequest
            {
                Directory = _directory,
                Uninstall = _uninstall,
                Chinese = _zh,
                Desktop = _desktop.IsChecked == true,
                Autostart = _autostart.IsChecked == true,
                RemovePreferences = Purge
            };
            int operation = ++_operation;
            ShowWorking();
            var progress = new Progress<Tuple<int, string>>(p =>
            {
                if (_page == Page.Working && _operation == operation) SetProgress(p.Item1, p.Item2);
            });
            try
            {
                await Task.Run(() =>
                {
                    int last = -1;
                    _execute(job, (fraction, status) =>
                    {
                        int percent = Math.Min(100, Math.Max(0, (int)Math.Round(fraction * 100)));
                        if (percent <= last) return;
                        last = percent;
                        ((IProgress<Tuple<int, string>>)progress).Report(Tuple.Create(percent, status));
                    });
                });
                ShowFinished();
            }
            catch (Exception ex)
            {
                ShowFailure(ex);
            }
        }

        internal void ShowWorking()
        {
            ChangePage(Page.Working);
            Text("Status", VersionLabel());
            if (_uninstall)
            {
                Headings(Label("正在卸载", "Uninstalling"), Label("正在移除", "Removing"),
                    Purge ? Label("同时移除", "Also removing") : Label("保留内容", "Keeping"));
                Text("LineA", Label("程序、快捷方式和启动项", "App, shortcuts and startup"));
                Text("DetailA", _displayPath, _directory);
                Text("LineB", Label("个人设置和日志", "Settings and logs"));
                Text("DetailB", Purge ? Label("不会删除截图", "Captures will be kept.") : Label("已保存的截图", "Saved captures"));
                return;
            }
            Headings(Updating ? Label("正在更新", "Updating") : Label("正在安装", "Installing"),
                Updating ? Label("更新进度", "Progress") : Label("安装进度", "Progress"), Label("当前步骤", "Current step"));
            SetProgress(0, Label("正在准备", "Preparing"));
            Text("DetailB", _displayPath, _directory);
        }

        internal void SetProgress(int percent, string stage)
        {
            Element<ProgressBar>("Track").Value = percent;
            Text("Percentage", percent.ToString(CultureInfo.InvariantCulture) + "%");
            Text("LineB", stage);
        }

        internal void ShowFinished()
        {
            ChangePage(Page.Finished);
            if (_uninstall)
            {
                Headings(Label("卸载完成", "Uninstalled"), Label("已移除", "Removed"), Label("已保留", "Kept"));
                Text("LineA", Label("程序、快捷方式和启动项", "App, shortcuts and startup"));
                string settings = Label("个人设置和日志", "Settings and logs");
                string captures = Label("已保存的截图", "Saved captures");
                Text("DetailA", Purge ? settings : _displayPath, Purge ? null : _directory);
                Text("LineB", Purge ? captures : settings);
                Text("DetailB", Purge ? null : captures);
                Actions(Label("完成", "Done"));
                return;
            }

            Headings(Updating ? Label("更新完成", "Updated") : Label("安装完成", "Installed"),
                Label("安装位置", "Location"), Updating ? Label("个人设置", "Preferences") : Label("默认快捷键", "Default shortcuts"));
            Text("LineA", _displayPath, _directory);
            _folderLink.Content = Label("打开目录 ↗", "Open folder ↗");
            Show("FolderLink", true);
            if (Updating)
            {
                Text("LineB", Label("已保留原有设置", "Your settings are intact"));
                Text("DetailB", Label("快捷键和保存位置不变", "Shortcuts and folder unchanged"));
            }
            else
            {
                Text("KeyA", Label("区域截图", "Capture a region"));
                Text("KeyB", Label("贴到桌面", "Pin to desktop"));
            }
            Actions(Label("启动 LumeShot", "Open LumeShot"), Label("关闭", "Close"));
        }

        internal void ShowFailure(Exception ex)
        {
            ShowOptions();
            if (ex is AppRunningException)
            {
                Text("Heading", Label("请先退出", "Exit LumeShot"));
                Error(Label("请保存贴图，从托盘退出后重试。", "Save your pins, then exit LumeShot from the tray and try again."));
            }
            else if (!_uninstall && (ex is ArgumentException || ex is NotSupportedException ||
                ex is PathTooLongException || ex is UnauthorizedAccessException || ex is DirectoryNotFoundException))
            {
                Error(Label("请选择可写入的本地文件夹。", "Choose a writable local folder."), ex);
            }
            else
            {
                Text("Heading", _uninstall ? Label("无法卸载", "Uninstall failed")
                    : Updating ? Label("更新失败", "Update failed") : Label("安装失败", "Install failed"));
                string message;
                int code = ex.HResult & 0xffff;
                if (ex is IOException && (code == 32 || code == 33))
                    message = Label("文件被占用，请关闭相关程序后重试。", "Files are in use. Close the other app and try again.");
                else if (ex is IOException && (code == 112 || code == 39))
                    message = Label("磁盘空间不足，请清理后重试。", "Free up disk space and try again.");
                else if (ex is UnauthorizedAccessException)
                    message = Label("无法访问程序目录，请检查权限。", "Check your folder permissions.");
                else if (_uninstall && (ex is InvalidDataException || ex is InvalidOperationException))
                    message = Label("请先在原目录重新安装后再卸载。", "Reinstall to the original folder first.");
                else if (ex is AggregateException)
                    message = Label("回退未完成，请保留备份目录。", "Restore incomplete. Keep the backup folder.");
                else if (ex is InvalidDataException)
                    message = Label("请检查程序目录和安装包。", "Check the folder and setup file.");
                else
                    message = Label("请检查文件和权限，再重试。", "Check files and permissions, then retry.");
                Error(message, ex);
            }
            _primary.Content = _uninstall && !(ex is AppRunningException) ? Label("重试卸载", "Retry") : Label("重试", "Retry");
        }

        internal void ShowDamagedPackage()
        {
            ChangePage(Page.Damaged);
            Headings(Label("无法安装", "Setup failed"), Label("安装包", "Installer"), Label("处理方法", "Next step"));
            Text("LineA", Label("安装文件不完整", "Incomplete setup file"));
            Text("LineB", Label("请重新下载完整安装包", "Download the installer again."));
            Actions(Label("关闭", "Close"));
        }

        private void OpenTarget(bool launch)
        {
            try
            {
                string target = launch ? Path.Combine(_directory, "app", "LumeShot.exe") : _directory;
                if (launch ? !File.Exists(target) : !Directory.Exists(target)) throw new FileNotFoundException(target);
                using (Process.Start(new ProcessStartInfo(target)
                {
                    WorkingDirectory = launch ? Path.GetDirectoryName(target) : target,
                    UseShellExecute = true
                })) { }
                if (launch) Close();
            }
            catch (Exception ex)
            {
                Error(launch ? Label("无法启动，请从安装目录打开。", "Open the app from its folder.")
                    : Label("无法打开安装目录。", "Unable to open the folder."), ex);
            }
        }
    }
}
