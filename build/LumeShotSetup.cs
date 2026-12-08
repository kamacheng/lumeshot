// LumeShot - Native Windows 11 Frosted Acrylic Single-Page Installer & Uninstaller
// Compiled as 64-bit WPF (.NET Framework 4.8 inbox, zero external runtime dependencies).
// Payload format: [PE stub][ZIP archive][Int64 payloadOffset][ASCII "LSSETUP1"].
// When copied to Uninstall.exe (stub only) or launched with --uninstall, enters Uninstall mode.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

[assembly: AssemblyTitle("LumeShot Setup")]
[assembly: AssemblyDescription("LumeShot Installer & Uninstaller")]
[assembly: AssemblyProduct("LumeShot")]
[assembly: AssemblyCompany("LumeShot")]

namespace LumeShotSetup
{
    internal static class Native
    {
        public const int WM_NCCALCSIZE = 0x0083;
        public const int GWL_STYLE = -16;
        public const int WS_SYSMENU = 0x00080000;
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const int DWMWA_CAPTION_COLOR = 35;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        public const uint DWMWCP_ROUND = 2;
        public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
        public const uint DWMSBT_TRANSIENTWINDOW = 3; // True Windows 11 Acrylic
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_FRAMECHANGED = 0x0020;

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint val, int size);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("shell32.dll")]
        public static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static void NotifyShellChanged()
        {
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        public static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string iconPath, string description)
        {
            string dir = System.IO.Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var link = (IShellLinkW)new ShellLink();
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workingDir);
            if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, 0);
            if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
            ((IPersistFile)link).Save(lnkPath, false);
        }
    }

    internal sealed class SubStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _offset;
        private readonly long _length;
        private long _pos;

        public SubStream(Stream inner, long offset, long length)
        {
            _inner = inner;
            _offset = offset;
            _length = length;
            _inner.Seek(offset, SeekOrigin.Begin);
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return _length; } }
        public override long Position
        {
            get { return _pos; }
            set { Seek(value, SeekOrigin.Begin); }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long rem = _length - _pos;
            if (rem <= 0) return 0;
            if (count > rem) count = (int)rem;
            _inner.Seek(_offset + _pos, SeekOrigin.Begin);
            int read = _inner.Read(buffer, offset, count);
            _pos += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin == SeekOrigin.Begin ? offset
                : origin == SeekOrigin.Current ? _pos + offset
                : _length + offset;
            if (target < 0) target = 0;
            if (target > _length) target = _length;
            _pos = target;
            _inner.Seek(_offset + _pos, SeekOrigin.Begin);
            return _pos;
        }

        public override void Flush() { }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }

    internal static class SetupEngine
    {
        public const string AppName = "LumeShot";
        public const string AppRegKey = @"Software\LumeShot";
        public const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LumeShot";
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string StartupApprovedRunKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("LSSETUP1");

        public static string GetAppVersion()
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            return ver != null ? (ver.Major + "." + ver.Minor + "." + ver.Build) : "1.0.0";
        }

        public static string GetSelfExePath()
        {
            return Process.GetCurrentProcess().MainModule.FileName;
        }

        public static bool TryFindPayload(string exePath, out long payloadOffset, out long payloadLength)
        {
            payloadOffset = 0;
            payloadLength = 0;
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 16) return false;
                    fs.Seek(-16, SeekOrigin.End);
                    byte[] tail = new byte[16];
                    if (fs.Read(tail, 0, 16) != 16) return false;
                    for (int i = 0; i < 8; i++)
                    {
                        if (tail[8 + i] != Magic[i]) return false;
                    }
                    long off = BitConverter.ToInt64(tail, 0);
                    long len = fs.Length - 16 - off;
                    if (off <= 0 || len <= 0) return false;
                    payloadOffset = off;
                    payloadLength = len;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string GetDefaultInstallDir()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AppRegKey))
                {
                    if (key != null)
                    {
                        string existing = key.GetValue("InstallDir") as string;
                        if (!string.IsNullOrWhiteSpace(existing)) return existing;
                    }
                }
            }
            catch { }
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                AppName);
        }

        public static bool IsAlreadyInstalled(string dir)
        {
            return File.Exists(System.IO.Path.Combine(dir, "app", "LumeShot.exe"));
        }

        public static void StopRunningInstances(string hintDir)
        {
            try
            {
                // 1. Ask existing LumeShot instance to exit gracefully via IPC (--exit)
                string candidate = !string.IsNullOrEmpty(hintDir)
                    ? System.IO.Path.Combine(hintDir, "app", "LumeShot.exe")
                    : null;
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate) && Process.GetProcessesByName("LumeShot").Length > 0)
                {
                    try
                    {
                        using (var p = Process.Start(new ProcessStartInfo(candidate, "--exit")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        }))
                        {
                            if (p != null) p.WaitForExit(2000);
                        }
                        Thread.Sleep(350);
                    }
                    catch { }
                }

                // 2. Ensure all remaining LumeShot processes have exited before overwriting files
                foreach (var p in Process.GetProcessesByName("LumeShot"))
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.CloseMainWindow();
                            if (!p.WaitForExit(1200)) p.Kill();
                            p.WaitForExit(1000);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void Install(
            string targetDir,
            bool createDesktopShortcut,
            bool enableAutostart,
            Action<double, string> reportProgress,
            bool isZh)
        {
            string selfExe = GetSelfExePath();
            long payloadOff, payloadLen;
            if (!TryFindPayload(selfExe, out payloadOff, out payloadLen))
            {
                throw new InvalidOperationException(isZh ? "安装包数据不完整或已损坏。" : "Installer payload is missing or corrupted.");
            }

            reportProgress(0.05, isZh ? "正在检查运行中的实例…" : "Closing running instances…");
            StopRunningInstances(targetDir);
            Thread.Sleep(150);

            Directory.CreateDirectory(targetDir);

            // Preserve user's existing lumeshot.ini across upgrades or previous uninstall-with-keep-prefs!
            string appDir = System.IO.Path.Combine(targetDir, "app");
            string existingIniPath = System.IO.Path.Combine(appDir, "lumeshot.ini");
            string roamingIniPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                AppName,
                "lumeshot.ini");
            byte[] preservedIni = null;
            if (File.Exists(existingIniPath))
            {
                try { preservedIni = File.ReadAllBytes(existingIniPath); } catch { }
            }
            else if (File.Exists(roamingIniPath))
            {
                try { preservedIni = File.ReadAllBytes(roamingIniPath); } catch { }
            }

            // Clean old app/ directory if upgrading so stale DLLs never linger
            if (Directory.Exists(appDir))
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    try
                    {
                        Directory.Delete(appDir, true);
                        break;
                    }
                    catch
                    {
                        Thread.Sleep(200);
                    }
                }
            }

            reportProgress(0.10, isZh ? "正在解压程序文件…" : "Extracting application files…");

            long totalUncompressed = 0;
            using (var fs = new FileStream(selfExe, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sub = new SubStream(fs, payloadOff, payloadLen))
            using (var zip = new ZipArchive(sub, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries) totalUncompressed += entry.Length;
                if (totalUncompressed <= 0) totalUncompressed = 1;

                long extracted = 0;
                byte[] buf = new byte[65536];
                foreach (var entry in zip.Entries)
                {
                    string rel = entry.FullName.Replace('/', '\\');
                    if (rel.StartsWith("LumeShot\\", StringComparison.OrdinalIgnoreCase))
                    {
                        rel = rel.Substring("LumeShot\\".Length);
                    }
                    if (string.IsNullOrEmpty(rel)) continue;

                    string outPath = System.IO.Path.Combine(targetDir, rel);
                    if (rel.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(outPath);
                        continue;
                    }

                    string parent = System.IO.Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                    using (var es = entry.Open())
                    using (var os = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int n;
                        while ((n = es.Read(buf, 0, buf.Length)) > 0)
                        {
                            os.Write(buf, 0, n);
                            extracted += n;
                        }
                    }

                    double frac = 0.10 + 0.78 * Math.Min(1.0, (double)extracted / totalUncompressed);
                    reportProgress(frac, isZh ? "正在解压程序文件…" : "Extracting application files…");
                }
            }

            // Restore preserved user settings if upgrading / reinstalling
            if (preservedIni != null && preservedIni.Length > 0)
            {
                try { File.WriteAllBytes(existingIniPath, preservedIni); } catch { }
            }

            // Write ~80 KB Uninstall.exe (stub only, identical Win11 Acrylic UI!)
            reportProgress(0.91, isZh ? "正在创建卸载程序与快捷方式…" : "Creating uninstaller & shortcuts…");
            string uninstExe = System.IO.Path.Combine(targetDir, "Uninstall.exe");
            using (var src = new FileStream(selfExe, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var dst = new FileStream(uninstExe, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buf = new byte[65536];
                long remaining = payloadOff;
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(buf.Length, remaining);
                    int n = src.Read(buf, 0, toRead);
                    if (n <= 0) break;
                    dst.Write(buf, 0, n);
                    remaining -= n;
                }
            }

            string rootLauncher = System.IO.Path.Combine(targetDir, "LumeShot.exe");
            string appExe = System.IO.Path.Combine(targetDir, "app", "LumeShot.exe");
            string iconIco = System.IO.Path.Combine(targetDir, "app", "icon.ico");
            if (!File.Exists(iconIco)) iconIco = rootLauncher;
            string workDir = System.IO.Path.Combine(targetDir, "app");

            // Start Menu shortcuts
            string smDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                AppName);
            Native.CreateShortcut(System.IO.Path.Combine(smDir, AppName + ".lnk"), rootLauncher, targetDir, iconIco, "LumeShot 截图与贴图工具");
            Native.CreateShortcut(System.IO.Path.Combine(smDir, (isZh ? "卸载 " : "Uninstall ") + AppName + ".lnk"), uninstExe, targetDir, iconIco, "Uninstall " + AppName);

            // Optional Desktop shortcut
            string desktopLnk = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                AppName + ".lnk");
            if (createDesktopShortcut)
            {
                Native.CreateShortcut(desktopLnk, rootLauncher, targetDir, iconIco, "LumeShot 截图与贴图工具");
            }
            else if (File.Exists(desktopLnk))
            {
                try { File.Delete(desktopLnk); } catch { }
            }

            // 64-bit HKCU Registry entries (Apps & Features + optional silent autostart)
            reportProgress(0.96, isZh ? "正在写入系统注册信息…" : "Registering application…");
            WriteRegistry(targetDir, appExe, iconIco, uninstExe, totalUncompressed, enableAutostart);
            Native.NotifyShellChanged();

            reportProgress(1.0, isZh ? "安装完成" : "Complete");
        }

        private static void WriteRegistry(string installDir, string appExe, string iconIco, string uninstExe, long sizeBytes, bool enableAutostart)
        {
            string version = GetAppVersion();
            int sizeKb = (int)Math.Max(1, sizeBytes / 1024);

            using (var k = Registry.CurrentUser.CreateSubKey(AppRegKey))
            {
                k.SetValue("InstallDir", installDir);
            }

            using (var u = Registry.CurrentUser.CreateSubKey(UninstKey))
            {
                u.SetValue("DisplayName", AppName);
                u.SetValue("DisplayVersion", version);
                u.SetValue("Publisher", AppName);
                u.SetValue("DisplayIcon", iconIco);
                u.SetValue("InstallLocation", installDir);
                u.SetValue("UninstallString", "\"" + uninstExe + "\"");
                u.SetValue("QuietUninstallString", "\"" + uninstExe + "\" /S");
                u.SetValue("NoModify", 1, RegistryValueKind.DWord);
                u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                u.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            }

            if (enableAutostart)
            {
                using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    // Exact format expected by StartupHelper.cs: "<appExe>" --autostart
                    run.SetValue(AppName, "\"" + appExe + "\" --autostart");
                }
                try
                {
                    using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKey, true))
                    {
                        if (approved != null) approved.DeleteValue(AppName, false);
                    }
                }
                catch { }
            }
            else
            {
                RemoveAutostartRegistry();
            }

            Native.NotifyShellChanged();
        }

        private static void RemoveAutostartRegistry()
        {
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (run != null) run.DeleteValue(AppName, false);
                }
            }
            catch { }

            try
            {
                using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKey, true))
                {
                    if (approved != null) approved.DeleteValue(AppName, false);
                }
            }
            catch { }
        }

        public static void Uninstall(string installDir, bool removePreferences)
        {
            StopRunningInstances(installDir);
            Thread.Sleep(200);

            string roamingDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                AppName);
            string localLogDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppName);

            // If user chooses to KEEP preferences, safely back up portable app\lumeshot.ini to %APPDATA%\LumeShot\ before removing installDir
            if (!removePreferences && !string.IsNullOrEmpty(installDir))
            {
                string portableIni = System.IO.Path.Combine(installDir, "app", "lumeshot.ini");
                if (File.Exists(portableIni))
                {
                    try
                    {
                        Directory.CreateDirectory(roamingDir);
                        File.Copy(portableIni, System.IO.Path.Combine(roamingDir, "lumeshot.ini"), true);
                    }
                    catch { }
                }
            }
            else if (removePreferences)
            {
                try { if (Directory.Exists(roamingDir)) Directory.Delete(roamingDir, true); } catch { }
                try { if (Directory.Exists(localLogDir)) Directory.Delete(localLogDir, true); } catch { }
            }

            // Remove Desktop & Start Menu shortcuts
            string desktopLnk = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                AppName + ".lnk");
            try { if (File.Exists(desktopLnk)) File.Delete(desktopLnk); } catch { }

            string smDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                AppName);
            try { if (Directory.Exists(smDir)) Directory.Delete(smDir, true); } catch { }

            // Remove autostart & HKCU uninstall/app registry keys
            RemoveAutostartRegistry();
            TryDeleteSubKeyTree(UninstKey);
            TryDeleteSubKeyTree(AppRegKey);

            Native.NotifyShellChanged();

            // Remove app/ and root launcher immediately, then schedule clean self-delete of Uninstall.exe & installDir
            if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
            {
                string appDir = System.IO.Path.Combine(installDir, "app");
                try { if (Directory.Exists(appDir)) Directory.Delete(appDir, true); } catch { }
                string rootLauncher = System.IO.Path.Combine(installDir, "LumeShot.exe");
                try { if (File.Exists(rootLauncher)) File.Delete(rootLauncher); } catch { }

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + installDir.TrimEnd('\\') + "\"",
                        WorkingDirectory = System.IO.Path.GetTempPath(),
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    Process.Start(psi);
                }
                catch { }
            }
        }

        private static void TryDeleteSubKeyTree(string subKey)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch { }
        }
    }

    internal sealed class SetupWindow : Window
    {
        private readonly bool _isZh;
        private readonly bool _uninstallMode;
        private readonly string _version;
        private string _installDir;
        private bool _busy;
        private bool _enabledAutostart;

        private Border _rootShell;
        private Button _closeBtn;
        private Grid _bodyHost;

        // Install page controls
        private TextBox _pathBox;
        private CheckBox _chkDesktop;
        private CheckBox _chkAutostart;
        private Button _installBtn;
        private TextBlock _errText;

        // Progress controls
        private Grid _progTrack;
        private Border _progFill;
        private TextBlock _progPct;
        private TextBlock _progStatus;

        // Uninstall controls
        private CheckBox _chkRemovePrefs;

        public SetupWindow(bool uninstallMode)
        {
            _isZh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            _uninstallMode = uninstallMode;
            _version = SetupEngine.GetAppVersion();
            _installDir = uninstallMode
                ? (System.IO.Path.GetDirectoryName(SetupEngine.GetSelfExePath()) ?? SetupEngine.GetDefaultInstallDir())
                : SetupEngine.GetDefaultInstallDir();

            Title = uninstallMode
                ? (_isZh ? "卸载 LumeShot" : "Uninstall LumeShot")
                : "LumeShot";
            Width = 448;
            Height = uninstallMode ? 348 : 382;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

            SourceInitialized += OnSourceInitialized;
            BuildChrome();
            if (_uninstallMode) ShowUninstallView();
            else ShowInstallFormView();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;

            // Remove Win32 system menu / native close button while preserving Win11 rounded corners, shadow & Acrylic
            int style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);
            Native.SetWindowLong(hwnd, Native.GWL_STYLE, style & ~Native.WS_SYSMENU);

            var src = HwndSource.FromHwnd(hwnd);
            if (src != null)
            {
                src.CompositionTarget.BackgroundColor = Color.FromArgb(0, 0, 0, 0);
                src.AddHook(WndProc);
            }

            var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);

            uint dark = 1;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);

            uint round = Native.DWMWCP_ROUND;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);

            uint border = 0x00464242;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref border, 4);

            uint noCap = Native.DWMWA_COLOR_NONE;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_CAPTION_COLOR, ref noCap, 4);

            uint acrylic = Native.DWMSBT_TRANSIENTWINDOW;
            int hr = Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref acrylic, 4);
            if (hr != 0)
            {
                _rootShell.Background = new SolidColorBrush(Color.FromArgb(245, 20, 22, 27));
            }

            Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_FRAMECHANGED);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_NCCALCSIZE && wParam != IntPtr.Zero)
            {
                handled = true;
                return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }

        private void BuildChrome()
        {
            _rootShell = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(156, 18, 20, 25))
            };

            var rootGrid = new Grid();
            rootGrid.MouseLeftButtonDown += (s, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };

            // Subtle optical top specular highlight
            var topHighlight = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)),
                IsHitTestVisible = false
            };
            rootGrid.Children.Add(topHighlight);

            // Minimal top-right close button with Win11 crimson hover
            _closeBtn = CreateCloseButton();
            _closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
            _closeBtn.VerticalAlignment = VerticalAlignment.Top;
            _closeBtn.Click += (s, e) => { if (!_busy) Close(); };
            Panel.SetZIndex(_closeBtn, 10);
            rootGrid.Children.Add(_closeBtn);

            var layout = new Grid { Margin = new Thickness(32, 0, 32, 24) };
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Unified Centered Brand Anchor (Plain Frame monochrome frosted-glass aesthetic)
            var header = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 24, 0, 14)
            };

            var emblemWrap = new Grid
            {
                Width = 56,
                Height = 44,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            var haloBrush = new RadialGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(28, 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(8, 255, 255, 255), 0.55),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0)
                });
            emblemWrap.Children.Add(new Ellipse
            {
                Width = 64,
                Height = 64,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = haloBrush,
                IsHitTestVisible = false
            });
            emblemWrap.Children.Add(CreateLumeShotLogo(36));
            header.Children.Add(emblemWrap);

            header.Children.Add(CreateTrackedBrandText());

            header.Children.Add(new TextBlock
            {
                Text = _uninstallMode
                    ? (_isZh ? "卸载程序 · v" + _version : "Uninstaller · v" + _version)
                    : ("v" + _version),
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(98, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });

            Grid.SetRow(header, 0);
            layout.Children.Add(header);

            // Whisper-thin horizontal hairline divider
            var headerRule = new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Color.FromArgb(19, 255, 255, 255))
            };
            Grid.SetRow(headerRule, 1);
            layout.Children.Add(headerRule);

            _bodyHost = new Grid();
            Grid.SetRow(_bodyHost, 2);
            layout.Children.Add(_bodyHost);

            rootGrid.Children.Add(layout);
            _rootShell.Child = rootGrid;
            Content = _rootShell;
        }

        private void ShowInstallFormView()
        {
            _bodyHost.Children.Clear();

            var dock = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            dock.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            dock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var stack = new StackPanel();

            // Install Location Label
            stack.Children.Add(new TextBlock
            {
                Text = _isZh ? "安装位置" : "Install Location",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(112, 255, 255, 255)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            // Single sleek frosted path bar
            var pathRow = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Height = 36,
                Padding = new Thickness(12, 0, 4, 0)
            };
            var pathGrid = new Grid();
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _pathBox = new TextBox
            {
                Text = _installDir,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromArgb(224, 255, 255, 255)),
                CaretBrush = Brushes.White,
                FontSize = 12.5,
                FontWeight = FontWeights.Normal,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _pathBox.TextChanged += (s, e) => RefreshInstallCtaLabel();
            Grid.SetColumn(_pathBox, 0);
            pathGrid.Children.Add(_pathBox);

            var pathSep = new Border
            {
                Width = 1,
                Height = 16,
                Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 4, 0)
            };
            Grid.SetColumn(pathSep, 1);
            pathGrid.Children.Add(pathSep);

            var browseBtn = CreateGhostInlineButton(_isZh ? "更改" : "Browse");
            browseBtn.Click += OnBrowseClick;
            Grid.SetColumn(browseBtn, 2);
            pathGrid.Children.Add(browseBtn);

            pathRow.Child = pathGrid;
            stack.Children.Add(pathRow);

            // Hairline-separated option rows with monochrome pill switches
            var optionsStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };

            _chkDesktop = CreateMonochromeSwitch(true);
            optionsStack.Children.Add(CreateOptionRow(
                _isZh ? "创建桌面快捷方式" : "Create desktop shortcut",
                null,
                _chkDesktop,
                true));

            _chkAutostart = CreateMonochromeSwitch(true);
            optionsStack.Children.Add(CreateOptionRow(
                _isZh ? "开机静默自启动" : "Start silently with Windows",
                _isZh ? "后台驻留系统托盘，随时 F1 截图 / F3 贴图" : "Runs quietly in tray for instant F1 capture & F3 pin",
                _chkAutostart,
                false));

            stack.Children.Add(optionsStack);

            _errText = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(235, 248, 170, 168)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed
            };
            stack.Children.Add(_errText);

            Grid.SetRow(stack, 0);
            dock.Children.Add(stack);

            bool upgrading = SetupEngine.IsAlreadyInstalled(_installDir);
            _installBtn = CreatePrimaryButton(
                upgrading
                    ? (_isZh ? "更新安装" : "Update")
                    : (_isZh ? "立即安装" : "Install"));
            _installBtn.Click += OnStartInstallClick;
            Grid.SetRow(_installBtn, 1);
            dock.Children.Add(_installBtn);

            _bodyHost.Children.Add(dock);
        }

        private void RefreshInstallCtaLabel()
        {
            if (_installBtn == null || _pathBox == null) return;
            string candidate = (_pathBox.Text ?? "").Trim();
            bool upgrading = !string.IsNullOrEmpty(candidate) && SetupEngine.IsAlreadyInstalled(candidate);
            _installBtn.Content = upgrading
                ? (_isZh ? "更新安装" : "Update")
                : (_isZh ? "立即安装" : "Install");
        }

        private void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = _isZh ? "选择 LumeShot 安装目录" : "Choose LumeShot installation folder";
                dlg.SelectedPath = Directory.Exists(_pathBox.Text)
                    ? _pathBox.Text
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    string chosen = dlg.SelectedPath.TrimEnd('\\');
                    if (!chosen.EndsWith("LumeShot", StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = System.IO.Path.Combine(chosen, "LumeShot");
                    }
                    _pathBox.Text = chosen;
                }
            }
        }

        private async void OnStartInstallClick(object sender, RoutedEventArgs e)
        {
            string dir = (_pathBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(dir))
            {
                _errText.Text = _isZh ? "请选择有效的安装路径。" : "Please select a valid install path.";
                _errText.Visibility = Visibility.Visible;
                return;
            }

            _installDir = dir;
            bool desktop = _chkDesktop.IsChecked == true;
            _enabledAutostart = _chkAutostart.IsChecked == true;

            _busy = true;
            _closeBtn.IsEnabled = false;
            _closeBtn.Opacity = 0.28;
            ShowProgressView();

            try
            {
                await Task.Run(() =>
                {
                    SetupEngine.Install(_installDir, desktop, _enabledAutostart, (frac, msg) =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            double pct = Math.Max(0, Math.Min(1, frac));
                            double trackWidth = (_progTrack != null && _progTrack.ActualWidth > 0) ? _progTrack.ActualWidth : 384.0;
                            _progFill.Width = trackWidth * pct;
                            _progPct.Text = ((int)Math.Round(pct * 100)).ToString(CultureInfo.InvariantCulture) + "%";
                            _progStatus.Text = msg;
                        }));
                    }, _isZh);
                });

                _busy = false;
                _closeBtn.IsEnabled = true;
                _closeBtn.Opacity = 1.0;
                ShowDoneView();
            }
            catch (Exception ex)
            {
                _busy = false;
                _closeBtn.IsEnabled = true;
                _closeBtn.Opacity = 1.0;
                ShowInstallFormView();
                _errText.Text = (_isZh ? "安装失败：" : "Installation failed: ") + ex.Message;
                _errText.Visibility = Visibility.Visible;
            }
        }

        private void ShowProgressView()
        {
            _bodyHost.Children.Clear();

            var dock = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            dock.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            dock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 11) };
            _progStatus = new TextBlock
            {
                Text = _isZh ? "正在准备安装…" : "Preparing installation…",
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(224, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _progPct = new TextBlock
            {
                Text = "0%",
                FontSize = 12.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(136, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            topRow.Children.Add(_progStatus);
            topRow.Children.Add(_progPct);
            center.Children.Add(topRow);

            _progTrack = new Grid { Height = 3 };
            _progTrack.Children.Add(new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255))
            });
            _progFill = new Border
            {
                Height = 3,
                Width = 0,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(1.5),
                Background = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255))
            };
            _progTrack.Children.Add(_progFill);
            center.Children.Add(_progTrack);

            center.Children.Add(new TextBlock
            {
                Text = _installDir,
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(92, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 12, 0, 0)
            });

            Grid.SetRow(center, 0);
            dock.Children.Add(center);

            var footerNote = new TextBlock
            {
                Text = _isZh ? "正在写入文件，请稍候" : "Writing files, please wait",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(78, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            Grid.SetRow(footerNote, 1);
            dock.Children.Add(footerNote);

            _bodyHost.Children.Add(dock);
        }

        private void ShowDoneView()
        {
            _bodyHost.Children.Clear();
            var dock = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            dock.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            dock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var center = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var checkCanvas = new Canvas { Width = 16, Height = 16 };
            checkCanvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M3.2,8.4 L6.5,11.6 L12.8,4.8"),
                Stroke = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });

            var badge = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(20),
                Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(41, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = checkCanvas
            };
            center.Children.Add(badge);

            center.Children.Add(new TextBlock
            {
                Text = _isZh ? "安装完成" : "Installation Complete",
                FontSize = 15,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 6)
            });

            center.Children.Add(new TextBlock
            {
                Text = _isZh
                    ? "启动后按 F1 截图标注 · Alt+F1 截全屏 · F3 贴图置顶"
                    : "Press F1 to capture · Alt+F1 fullscreen · F3 to pin",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            });

            Grid.SetRow(center, 0);
            dock.Children.Add(center);

            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

            var closeBtn = CreateSecondaryButton(_isZh ? "完成" : "Done", 38);
            closeBtn.Click += (s, e) => Close();
            Grid.SetColumn(closeBtn, 0);
            btnRow.Children.Add(closeBtn);

            var launchBtn = CreatePrimaryButton(_isZh ? "启动 LumeShot" : "Launch LumeShot");
            launchBtn.Click += (s, e) => LaunchAndClose();
            Grid.SetColumn(launchBtn, 2);
            btnRow.Children.Add(launchBtn);

            Grid.SetRow(btnRow, 1);
            dock.Children.Add(btnRow);
            _bodyHost.Children.Add(dock);
        }

        private void LaunchAndClose()
        {
            string exe = System.IO.Path.Combine(_installDir, "app", "LumeShot.exe");
            if (File.Exists(exe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        WorkingDirectory = System.IO.Path.GetDirectoryName(exe),
                        UseShellExecute = true
                    });
                }
                catch { }
            }
            Close();
        }

        private void ShowUninstallView()
        {
            _bodyHost.Children.Clear();
            var dock = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            dock.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            dock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var stack = new StackPanel();

            // Clean single-line description + quiet path
            var summaryBlock = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(17, 255, 255, 255)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 13)
            };
            var summaryStack = new StackPanel();
            summaryStack.Children.Add(new TextBlock
            {
                Text = _isZh ? "将移除程序文件、快捷方式及开机自启动项" : "Removes program files, shortcuts, and autostart entry.",
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(224, 255, 255, 255))
            });
            summaryStack.Children.Add(new TextBlock
            {
                Text = _installDir,
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(92, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4, 0, 0)
            });
            summaryBlock.Child = summaryStack;
            stack.Children.Add(summaryBlock);

            // Opt-in preference deletion toggle (OFF by default)
            _chkRemovePrefs = CreateMonochromeSwitch(false);
            TextBlock prefsHint;
            Border prefsRow = CreateOptionRowWithHintRef(
                _isZh ? "同时删除个人偏好与日志" : "Also delete personal settings & logs",
                _isZh ? "默认保留 lumeshot.ini 快捷键与磨砂配置" : "Kept by default (hotkeys & frost settings)",
                _chkRemovePrefs,
                false,
                out prefsHint);
            prefsRow.Padding = new Thickness(0, 13, 0, 4);

            RoutedEventHandler syncPrefsHint = (s, e) =>
            {
                bool on = _chkRemovePrefs.IsChecked == true;
                if (on)
                {
                    prefsHint.Text = _isZh
                        ? "将一并清除 lumeshot.ini 与 %LOCALAPPDATA%\\LumeShot 日志"
                        : "Will permanently remove lumeshot.ini and local logs";
                    prefsHint.Foreground = new SolidColorBrush(Color.FromArgb(200, 248, 198, 196));
                }
                else
                {
                    prefsHint.Text = _isZh
                        ? "默认保留 lumeshot.ini 快捷键与磨砂配置"
                        : "Kept by default (hotkeys & frost settings)";
                    prefsHint.Foreground = new SolidColorBrush(Color.FromArgb(98, 255, 255, 255));
                }
            };
            _chkRemovePrefs.Checked += syncPrefsHint;
            _chkRemovePrefs.Unchecked += syncPrefsHint;

            stack.Children.Add(prefsRow);

            Grid.SetRow(stack, 0);
            dock.Children.Add(stack);

            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var cancelBtn = CreateSecondaryButton(_isZh ? "取消" : "Cancel", 38);
            cancelBtn.Click += (s, e) => Close();
            Grid.SetColumn(cancelBtn, 0);
            btnRow.Children.Add(cancelBtn);

            var uninstBtn = CreateDangerButton(_isZh ? "确认卸载" : "Uninstall", 38);
            uninstBtn.Click += async (s, e) =>
            {
                bool removePrefs = _chkRemovePrefs.IsChecked == true;
                _busy = true;
                _closeBtn.IsEnabled = false;
                _closeBtn.Opacity = 0.28;
                prefsRow.IsEnabled = false;
                prefsRow.Opacity = 0.55;
                uninstBtn.IsEnabled = false;
                cancelBtn.IsEnabled = false;
                uninstBtn.Content = _isZh ? "正在卸载…" : "Uninstalling…";
                await Task.Run(() => SetupEngine.Uninstall(_installDir, removePrefs));
                _busy = false;
                Close();
            };
            Grid.SetColumn(uninstBtn, 2);
            btnRow.Children.Add(uninstBtn);

            Grid.SetRow(btnRow, 1);
            dock.Children.Add(btnRow);
            _bodyHost.Children.Add(dock);
        }

        // ---- Minimalist Monochrome Visual Primitives ----

        private static UIElement CreateTrackedBrandText()
        {
            const string brand = "LUMESHOT";
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var font = new FontFamily("Segoe UI Variable Display, Segoe UI");
            var fg = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255));

            for (int i = 0; i < brand.Length; i++)
            {
                bool isLast = (i == brand.Length - 1);
                sp.Children.Add(new TextBlock
                {
                    Text = brand[i].ToString(),
                    FontFamily = font,
                    FontSize = 13.5,
                    FontWeight = FontWeights.Light,
                    Foreground = fg,
                    Margin = new Thickness(0, 0, isLast ? 0 : 4.0, 0)
                });
            }
            return sp;
        }

        private static Viewbox CreateLumeShotLogo(double size)
        {
            // Minimalist monochrome precision viewfinder emblem matching LumeShot's app icon
            var canvas = new Canvas { Width = 128, Height = 128 };

            // 03 交叉裁切角 (Interlocking Crop)
            var backBlade = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 94,114 C 94,117 92,118 89,118 H 81 C 78,118 76,116 76,113 V 52 H 15 C 12,52 10,50 10,47 V 39 C 10,36 12,34 15,34 H 86 C 91,34 94,37 94,42 Z"),
                Fill = new LinearGradientBrush(
                    Color.FromRgb(134, 140, 157),
                    Color.FromRgb(74, 79, 95),
                    new Point(0, 0),
                    new Point(1, 1)),
                Stroke = new SolidColorBrush(Color.FromArgb(110, 28, 32, 42)),
                StrokeThickness = 1.8
            };
            canvas.Children.Add(backBlade);

            var frontBlade = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 34,14 C 34,11 36,10 39,10 H 47 C 50,10 52,12 52,15 V 76 H 113 C 116,76 118,78 118,81 V 89 C 118,92 116,94 113,94 H 42 C 37,94 34,91 34,86 Z"),
                Fill = new LinearGradientBrush(
                    Colors.White,
                    Color.FromRgb(200, 206, 224),
                    new Point(0, 0),
                    new Point(1, 1)),
                Stroke = new SolidColorBrush(Color.FromArgb(120, 28, 32, 44)),
                StrokeThickness = 2.0
            };
            canvas.Children.Add(frontBlade);

            var centerDot = new Rectangle
            {
                Width = 13.5,
                Height = 13.5,
                RadiusX = 3.2,
                RadiusY = 3.2,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromArgb(120, 28, 32, 44)),
                StrokeThickness = 1.8
            };
            Canvas.SetLeft(centerDot, 57.25);
            Canvas.SetTop(centerDot, 57.25);
            canvas.Children.Add(centerDot);

            return new Viewbox { Width = size, Height = size, Child = canvas };
        }

        private static Button CreateCloseButton()
        {
            var btn = new Button
            {
                Width = 42,
                Height = 32,
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false
            };

            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(0, 7, 0, 0));

            var xPath = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            xPath.Name = "xpath";
            xPath.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M1,1 L9,9 M9,1 L1,9"));
            xPath.SetValue(System.Windows.Shapes.Path.WidthProperty, 10.0);
            xPath.SetValue(System.Windows.Shapes.Path.HeightProperty, 10.0);
            xPath.SetValue(System.Windows.Shapes.Path.StrokeProperty, new TemplateBindingExtension(Button.ForegroundProperty));
            xPath.SetValue(System.Windows.Shapes.Path.StrokeThicknessProperty, 1.15);
            xPath.SetValue(System.Windows.Shapes.Path.StrokeStartLineCapProperty, PenLineCap.Round);
            xPath.SetValue(System.Windows.Shapes.Path.StrokeEndLineCapProperty, PenLineCap.Round);
            xPath.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            xPath.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(xPath);
            tpl.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(224, 196, 43, 28)), "bd"));
            hover.Setters.Add(new Setter(Button.ForegroundProperty, Brushes.White));
            tpl.Triggers.Add(hover);

            btn.Template = tpl;
            return btn;
        }

        private static Button CreateGhostInlineButton(string text)
        {
            var btn = CreateStyledButton(
                text,
                28,
                4,
                Color.FromArgb(0, 255, 255, 255),
                Color.FromArgb(20, 255, 255, 255),
                Color.FromArgb(12, 255, 255, 255),
                Color.FromArgb(158, 255, 255, 255),
                Color.FromArgb(245, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                12.0,
                new Thickness(10, 0, 10, 0));
            btn.Focusable = false;
            return btn;
        }

        private static Button CreatePrimaryButton(string text)
        {
            return CreateStyledButton(
                text,
                38,
                6,
                Color.FromArgb(235, 242, 242, 246),
                Color.FromArgb(255, 255, 255, 255),
                Color.FromArgb(215, 232, 232, 238),
                Color.FromArgb(255, 17, 19, 23),
                Color.FromArgb(255, 17, 19, 23),
                Color.FromArgb(165, 255, 255, 255),
                Color.FromArgb(220, 255, 255, 255),
                13.0,
                new Thickness(14, 0, 14, 0));
        }

        private static Button CreateSecondaryButton(string text, double height)
        {
            return CreateStyledButton(
                text,
                height,
                6,
                Color.FromArgb(17, 255, 255, 255),
                Color.FromArgb(29, 255, 255, 255),
                Color.FromArgb(13, 255, 255, 255),
                Color.FromArgb(220, 255, 255, 255),
                Color.FromArgb(255, 255, 255, 255),
                Color.FromArgb(32, 255, 255, 255),
                Color.FromArgb(52, 255, 255, 255),
                13.0,
                new Thickness(14, 0, 14, 0));
        }

        private static Button CreateDangerButton(string text, double height)
        {
            return CreateStyledButton(
                text,
                height,
                6,
                Color.FromArgb(62, 196, 64, 58),
                Color.FromArgb(219, 196, 56, 50),
                Color.FromArgb(185, 168, 44, 38),
                Color.FromArgb(255, 248, 200, 198),
                Color.FromArgb(255, 255, 255, 255),
                Color.FromArgb(92, 242, 118, 114),
                Color.FromArgb(140, 255, 138, 134),
                13.0,
                new Thickness(14, 0, 14, 0));
        }

        private static Button CreateStyledButton(
            string text, double height, double cornerRadius,
            Color bg, Color hoverBg, Color pressBg,
            Color fg, Color hoverFg,
            Color borderCol, Color hoverBorderCol,
            double fontSize, Thickness padding)
        {
            var btn = new Button
            {
                Content = text,
                Height = height,
                FontSize = fontSize,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(fg),
                Background = new SolidColorBrush(bg),
                BorderBrush = new SolidColorBrush(borderCol),
                BorderThickness = new Thickness(borderCol.A > 0 ? 1 : 0),
                Cursor = Cursors.Hand,
                Padding = padding
            };

            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(hoverBg), "bd"));
            if (hoverBorderCol.A > 0)
            {
                hover.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(hoverBorderCol), "bd"));
            }
            if (hoverFg != fg)
            {
                hover.Setters.Add(new Setter(Button.ForegroundProperty, new SolidColorBrush(hoverFg)));
            }
            tpl.Triggers.Add(hover);

            var press = new Trigger { Property = Button.IsPressedProperty, Value = true };
            press.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(pressBg), "bd"));
            tpl.Triggers.Add(press);

            btn.Template = tpl;
            return btn;
        }

        private static Border CreateOptionRow(string title, string subtitle, CheckBox toggle, bool bottomDivider)
        {
            TextBlock ignored;
            return CreateOptionRowWithHintRef(title, subtitle, toggle, bottomDivider, out ignored);
        }

        private static Border CreateOptionRowWithHintRef(
            string title, string subtitle, CheckBox toggle, bool bottomDivider, out TextBlock hintRef)
        {
            hintRef = null;
            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = new SolidColorBrush(Color.FromArgb(17, 255, 255, 255)),
                BorderThickness = new Thickness(0, 0, 0, bottomDivider ? 1 : 0),
                Padding = new Thickness(0, 11, 0, 11),
                Cursor = Cursors.Hand
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            labelStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(224, 255, 255, 255))
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                hintRef = new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Normal,
                    Foreground = new SolidColorBrush(Color.FromArgb(98, 255, 255, 255)),
                    Margin = new Thickness(0, 2, 0, 0)
                };
                labelStack.Children.Add(hintRef);
            }
            Grid.SetColumn(labelStack, 0);
            grid.Children.Add(labelStack);

            toggle.IsHitTestVisible = false;
            toggle.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(toggle, 1);
            grid.Children.Add(toggle);

            rowBorder.Child = grid;
            rowBorder.MouseLeftButtonDown += (s, e) =>
            {
                toggle.IsChecked = !(toggle.IsChecked == true);
                e.Handled = true;
            };

            return rowBorder;
        }

        private static CheckBox CreateMonochromeSwitch(bool isChecked)
        {
            var cb = new CheckBox
            {
                IsChecked = isChecked,
                Width = 34,
                Height = 18,
                Focusable = false,
                Cursor = Cursors.Hand
            };

            var tpl = new ControlTemplate(typeof(CheckBox));
            var track = new FrameworkElementFactory(typeof(Border));
            track.Name = "track";
            track.SetValue(Border.WidthProperty, 34.0);
            track.SetValue(Border.HeightProperty, 18.0);
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            track.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(31, 255, 255, 255)));
            track.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)));
            track.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            track.SetValue(Border.PaddingProperty, new Thickness(2));

            var thumb = new FrameworkElementFactory(typeof(Border));
            thumb.Name = "thumb";
            thumb.SetValue(Border.WidthProperty, 12.0);
            thumb.SetValue(Border.HeightProperty, 12.0);
            thumb.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            thumb.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            thumb.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Center);
            thumb.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(143, 255, 255, 255)));

            track.AppendChild(thumb);
            tpl.VisualTree = track;

            var checkedTrig = new Trigger { Property = CheckBox.IsCheckedProperty, Value = true };
            checkedTrig.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(230, 238, 238, 242)), "track"));
            checkedTrig.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(242, 255, 255, 255)), "track"));
            checkedTrig.Setters.Add(new Setter(Border.HorizontalAlignmentProperty, HorizontalAlignment.Right, "thumb"));
            checkedTrig.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(255, 20, 22, 26)), "thumb"));
            tpl.Triggers.Add(checkedTrig);

            cb.Template = tpl;
            return cb;
        }
    }

    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string selfExe = SetupEngine.GetSelfExePath();
            string exeName = System.IO.Path.GetFileName(selfExe) ?? "";
            bool hasUninstallFlag = false;
            bool silent = false;
            bool purgeConfig = false;
            bool noDesktop = false;
            bool noAutostart = false;
            string customDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)) hasUninstallFlag = true;
                else if (string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
                else if (string.Equals(a, "--purge-config", StringComparison.OrdinalIgnoreCase)) purgeConfig = true;
                else if (string.Equals(a, "--no-desktop", StringComparison.OrdinalIgnoreCase)) noDesktop = true;
                else if (string.Equals(a, "--no-autostart", StringComparison.OrdinalIgnoreCase)) noAutostart = true;
                else if (string.Equals(a, "--dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    customDir = args[++i];
                }
            }

            long pOff, pLen;
            bool hasPayload = SetupEngine.TryFindPayload(selfExe, out pOff, out pLen);
            bool uninstallMode = hasUninstallFlag ||
                                 exeName.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 !hasPayload;

            if (silent)
            {
                try
                {
                    if (uninstallMode)
                    {
                        string dir = !string.IsNullOrWhiteSpace(customDir)
                            ? customDir
                            : (System.IO.Path.GetDirectoryName(selfExe) ?? SetupEngine.GetDefaultInstallDir());
                        SetupEngine.Uninstall(dir, purgeConfig);
                    }
                    else
                    {
                        string dir = !string.IsNullOrWhiteSpace(customDir)
                            ? customDir
                            : SetupEngine.GetDefaultInstallDir();
                        SetupEngine.Install(dir, !noDesktop, !noAutostart, (f, m) => { }, true);
                    }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            var app = new Application();
            var win = new SetupWindow(uninstallMode);
            app.Run(win);
            return 0;
        }
    }
}
