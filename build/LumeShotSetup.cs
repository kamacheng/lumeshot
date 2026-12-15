// LumeShot - Windows 11 installer and uninstaller, sharing the embedded SetupWindow.xaml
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
using System.Collections.Generic;
using LumeShot.Packaging;
using System.Windows;
using Microsoft.Win32;

[assembly: AssemblyTitle("LumeShot Setup")]
[assembly: AssemblyDescription("LumeShot Installer & Uninstaller")]
[assembly: AssemblyProduct("LumeShot")]
[assembly: AssemblyCompany("LumeShot")]

namespace LumeShotSetup
{
    internal static class Native
    {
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

        public static bool ShortcutTargets(string shortcut, string root)
        {
            if (!File.Exists(shortcut)) return false;
            try
            {
                var link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(shortcut, 0);
                var target = new StringBuilder(1024);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH, do not resolve remote targets.
                string path = Environment.ExpandEnvironmentVariables(target.ToString());
                return String.Equals(path, Path.Combine(root, PackageFiles.Launcher), StringComparison.OrdinalIgnoreCase)
                    || String.Equals(path, Path.Combine(root, PackageFiles.Core), StringComparison.OrdinalIgnoreCase);
            }
            catch (COMException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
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

    internal sealed class SetupRequest
    {
        internal string Directory;
        internal bool Uninstall, Chinese, Desktop, Autostart, RemovePreferences;
    }

    internal sealed class AppRunningException : IOException { }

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

        internal static string DesktopShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
        }

        // A different portable copy can use the same value name. Only manage our own entry.
        internal static bool HasAutostart(string appExe, bool requireEnabled)
        {
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    string value = run == null ? null : run.GetValue(AppName) as string;
                    if (String.IsNullOrWhiteSpace(value)) return false;
                    string command = value.Trim();
                    if (!String.Equals(command, "\"" + appExe + "\" --autostart", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                if (!requireEnabled) return true;
                using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKey))
                {
                    var state = approved == null ? null : approved.GetValue(AppName) as byte[];
                    return state == null || state.Length == 0 || (state[0] & 1) == 0;
                }
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
            catch (IOException) { return false; }
        }

        internal static void Execute(SetupRequest job, Action<double, string> report)
        {
            if (job.Uninstall) Uninstall(job.Directory, job.RemovePreferences);
            else Install(job.Directory, job.Desktop, job.Autostart, report, job.Chinese);
        }

        internal static bool IsLocalFolder(string directory)
        {
            if (String.IsNullOrWhiteSpace(directory) || directory.Length < 4 || directory[1] != ':' ||
                (directory[2] != '\\' && directory[2] != '/')) return false;
            try
            {
                var folder = new DirectoryInfo(directory);
                return folder.Parent != null && !folder.FullName.StartsWith(@"\\", StringComparison.Ordinal);
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (IOException) { return false; }
        }

        internal static string InstalledVersion(string directory)
        {
            if (!IsLocalFolder(directory)) return null;
            try
            {
                string file = System.IO.Path.Combine(directory, PackageFiles.Core);
                if (!File.Exists(file)) return null;
                var info = FileVersionInfo.GetVersionInfo(file);
                return info.ProductName == AppName
                    ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart).ToString()
                    : null;
            }
            catch (ArgumentException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        private static void RequireStopped(string root)
        {
            string core = System.IO.Path.Combine(root, PackageFiles.Core);
            foreach (var process in Process.GetProcessesByName("LumeShot"))
            {
                using (process)
                {
                    try
                    {
                        if (String.Equals(process.MainModule.FileName, core, StringComparison.OrdinalIgnoreCase))
                            throw new AppRunningException();
                    }
                    catch (InvalidOperationException) { /* Process already exited. */ }
                    catch (System.ComponentModel.Win32Exception) { /* Another user's process. */ }
                }
            }
        }

        // Keep extraction and rollback independent of Shell and HKCU registration.
        internal static string InstallFiles(string selfExe, string targetDir, string roamingIniPath,
            Action<double, string> reportProgress, bool isZh, out long totalUncompressed)
        {
            long payloadOff, payloadLen;
            if (!TryFindPayload(selfExe, out payloadOff, out payloadLen))
            {
                throw new InvalidOperationException(isZh ? "安装包数据不完整或已损坏。" : "Installer payload is missing or corrupted.");
            }

            reportProgress(0.05, isZh ? "正在检查安装目录" : "Checking folder");
            if (!IsLocalFolder(targetDir)) throw new ArgumentException("Invalid installation folder.");
            targetDir = PackageFiles.ValidateRoot(targetDir, true);
            RequireStopped(targetDir);
            Directory.CreateDirectory(targetDir);
            string stage = PackageFiles.NewStage(targetDir);
            string next = System.IO.Path.Combine(stage, "next");
            var files = new List<string>();
            totalUncompressed = 0;
            try
            {
                using (var fs = new FileStream(selfExe, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sub = new SubStream(fs, payloadOff, payloadLen))
                using (var zip = new ZipArchive(sub, ZipArchiveMode.Read))
                {
                    files = PackageFiles.Extract(zip, stage, GetAppVersion(), frac =>
                        reportProgress(0.10 + 0.78 * frac, isZh ? "正在解压程序文件" : "Extracting files"));
                    foreach (var entry in zip.Entries) totalUncompressed += entry.Length;
                }

                if (!File.Exists(System.IO.Path.Combine(targetDir, PackageFiles.Preferences)) && File.Exists(roamingIniPath))
                    File.Copy(roamingIniPath, System.IO.Path.Combine(next, PackageFiles.Preferences), true);

                reportProgress(0.91, isZh ? "正在创建卸载程序" : "Creating uninstaller");
                PackageFiles.WriteManifest(next, files);
                files.Add("Uninstall.exe");
                using (var src = File.OpenRead(selfExe))
                using (var dst = new FileStream(System.IO.Path.Combine(next, "Uninstall.exe"), FileMode.CreateNew, FileAccess.Write))
                {
                    byte[] buf = new byte[65536];
                    long remaining = payloadOff;
                    while (remaining > 0)
                    {
                        int n = src.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
                        if (n <= 0) throw new EndOfStreamException();
                        dst.Write(buf, 0, n);
                        remaining -= n;
                    }
                }
                PackageFiles.Apply(targetDir, stage, files, null);
            }
            finally
            {
                PackageFiles.CleanFiles(next, files);
                PackageFiles.TrimEmpty(stage);
            }

            return targetDir;
        }

        public static void Install(
            string targetDir,
            bool createDesktopShortcut,
            bool enableAutostart,
            Action<double, string> reportProgress,
            bool isZh)
        {
            string roamingIniPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName, "lumeshot.ini");
            long totalUncompressed;
            targetDir = InstallFiles(GetSelfExePath(), targetDir, roamingIniPath, reportProgress, isZh, out totalUncompressed);
            string uninstExe = System.IO.Path.Combine(targetDir, "Uninstall.exe");
            string rootLauncher = System.IO.Path.Combine(targetDir, "LumeShot.exe");
            string appExe = System.IO.Path.Combine(targetDir, "app", "LumeShot.exe");
            string iconIco = System.IO.Path.Combine(targetDir, "app", "icon.ico");
            if (!File.Exists(iconIco)) iconIco = rootLauncher;

            // Start Menu shortcuts
            string smDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                AppName);
            Native.CreateShortcut(System.IO.Path.Combine(smDir, AppName + ".lnk"), rootLauncher, targetDir, iconIco, "LumeShot 截图与贴图工具");
            Native.CreateShortcut(System.IO.Path.Combine(smDir, (isZh ? "卸载 " : "Uninstall ") + AppName + ".lnk"), uninstExe, targetDir, iconIco, "Uninstall " + AppName);

            // Optional Desktop shortcut
            string desktopLnk = DesktopShortcut;
            if (createDesktopShortcut)
            {
                Native.CreateShortcut(desktopLnk, rootLauncher, targetDir, iconIco, "LumeShot 截图与贴图工具");
            }
            else if (Native.ShortcutTargets(desktopLnk, targetDir))
            {
                try { File.Delete(desktopLnk); } catch { }
            }

            // 64-bit HKCU Registry entries (Apps & Features + optional silent autostart)
            reportProgress(0.96, isZh ? "正在注册应用" : "Registering the app");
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
                RemoveAutostartRegistry(appExe);
            }

            Native.NotifyShellChanged();
        }

        private static void RemoveAutostartRegistry(string appExe)
        {
            if (!HasAutostart(appExe, false)) return;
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

        internal static void RemoveFiles(string installDir, bool removePreferences, string roamingDir, string logDir)
        {
            PackageFiles.ReadManifest(installDir);
            RequireStopped(installDir);
            string portableIni = System.IO.Path.Combine(installDir, PackageFiles.Preferences);
            string roamingIni = System.IO.Path.Combine(roamingDir, "lumeshot.ini");
            PackageFiles.CheckOrdinaryPath(portableIni);
            PackageFiles.CheckOrdinaryPath(roamingIni);
            if (!removePreferences && File.Exists(portableIni))
            {
                Directory.CreateDirectory(roamingDir);
                File.Copy(portableIni, roamingIni, true);
            }

            // Only registered, explicitly listed program files. Never recurse into a user-selected folder.
            PackageFiles.RemoveInstalledFiles(installDir);
            if (removePreferences)
            {
                if (File.Exists(roamingIni)) File.Delete(roamingIni);
                PackageFiles.CleanFiles(logDir, new[] { "LumeShot.log", "LumeShot.log.1", "LumeShot.log.2", "LumeShot.log.3" });
            }
        }

        public static void Uninstall(string installDir, bool removePreferences)
        {
            installDir = PackageFiles.ValidateRoot(installDir, false);
            using (var key = Registry.CurrentUser.OpenSubKey(AppRegKey))
            {
                if (key == null || !String.Equals(key.GetValue("InstallDir") as string, installDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("此目录与已注册的 LumeShot 安装位置不一致。");
            }

            string roamingDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
            string logDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
            RemoveFiles(installDir, removePreferences, roamingDir, logDir);

            string desktopLnk = DesktopShortcut;
            if (Native.ShortcutTargets(desktopLnk, installDir))
                try { File.Delete(desktopLnk); } catch (IOException) { }
            string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
            PackageFiles.CleanFiles(smDir, new[] { "LumeShot.lnk", "卸载 LumeShot.lnk", "Uninstall LumeShot.lnk" });
            RemoveAutostartRegistry(Path.Combine(installDir, PackageFiles.Core));
            TryDeleteSubKeyTree(UninstKey);
            TryDeleteSubKeyTree(AppRegKey);
            Native.NotifyShellChanged();

            // A running uninstall stub may be locked. Leave that one file instead of a command shell deletion.
            PackageFiles.CleanFiles(installDir, new[] { "Uninstall.exe" });
            PackageFiles.TrimEmpty(installDir);
        }

        private static void TryDeleteSubKeyTree(string subKey)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch { }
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
                String.Equals(exeName, "Uninstall.exe", StringComparison.OrdinalIgnoreCase);
            if (silent)
            {
                if (!hasPayload && !uninstallMode) return 1;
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
            bool chinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string folder = uninstallMode
                ? System.IO.Path.GetDirectoryName(selfExe)
                : SetupEngine.GetDefaultInstallDir();
            var win = new SetupWindow(uninstallMode, folder, chinese, SetupEngine.Execute);
            if (!hasPayload && !uninstallMode) win.ShowDamagedPackage();
            else if (win.Updating)
                win.SetOptions(Native.ShortcutTargets(SetupEngine.DesktopShortcut, folder),
                    SetupEngine.HasAutostart(Path.Combine(folder, PackageFiles.Core), true));
            app.Run(win);
            return !hasPayload && !uninstallMode ? 1 : 0;
        }
    }
}
