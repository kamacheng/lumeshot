// Compiled into the root launcher. Only the copy in a private update directory can apply a release.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using LumeShot.Packaging;

internal static class ApplyUpdate
{
    private const string CleanupFlag = "--finish-lumeshot-update";

    internal static bool IsWorker()
    {
        return String.Equals(Path.GetFileName(Assembly.GetExecutingAssembly().Location), "Apply.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidId(string id)
    {
        Guid guid;
        return Guid.TryParseExact(id, "N", out guid);
    }

    internal static int Run(string[] args)
    {
        var stage = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        string prefix = PackageFiles.StagePrefix;
        int pid;
        Version version;
        if (!stage.Name.StartsWith(prefix, StringComparison.Ordinal) || !ValidId(stage.Name.Substring(prefix.Length)) ||
            stage.Parent == null || args.Length != 4 || args[0] != "--apply-update" || !int.TryParse(args[1], out pid) ||
            pid <= 0 || !Version.TryParse(args[2], out version) || version.Build < 0 || version.Revision >= 0 ||
            !Regex.IsMatch(args[3], @"\A[0-9a-fA-F]{64}\z")) return 1;

        string root = stage.Parent.FullName;
        string archive = Path.Combine(stage.FullName, "release.zip");
        string id = stage.Name.Substring(prefix.Length);
        bool canRestart = false;
        try
        {
            PackageFiles.ValidateRoot(root, false);
            PackageFiles.CheckOrdinaryPath(archive);
            var current = FileVersionInfo.GetVersionInfo(Path.Combine(root, PackageFiles.Core));
            if (new Version(current.FileMajorPart, current.FileMinorPart, current.FileBuildPart) >= version)
                throw new InvalidDataException("当前版本已是最新版本。");

            Process parent = null;
            try { parent = Process.GetProcessById(pid); }
            catch (ArgumentException) { /* Graceful shutdown already completed. */ }
            using (parent)
            {
                if (parent != null && !parent.HasExited)
                {
                    try
                    {
                        if (!String.Equals(parent.MainModule.FileName, Path.Combine(root, PackageFiles.Core),
                            StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("更新进程不匹配。");
                        if (!parent.WaitForExit(45000)) throw new TimeoutException("程序仍在使用中，更新已取消。");
                    }
                    catch (InvalidOperationException) { if (!parent.HasExited) throw; }
                    catch (System.ComponentModel.Win32Exception) { if (!parent.HasExited) throw; }
                }
            }
            canRestart = true;
            if (!Install(root, stage.FullName, args[2], args[3], delegate { return StartAndConfirm(root, id); }))
            {
                MessageBox.Show("新版仍在启动，已保留原文件备份。\n" + Path.Combine(stage.FullName, "previous"),
                    "LumeShot", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
            UpdateDisplayVersion(root, args[2]);
            return 0;
        }
        catch (AggregateException ex)
        {
            MessageBox.Show("未能完整恢复，已保留原文件备份。\n" + ex.Message, "LumeShot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        catch (Exception ex)
        {
            MessageBox.Show("更新未完成。\n" + ex.Message, "LumeShot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (canRestart) { try { Restart(root, id); } catch { } }
            return 1;
        }
        finally
        {
            PackageFiles.CleanFiles(stage.FullName, new[] { "release.zip" });
        }
    }

    internal static bool Install(string root, string stage, string version, string digest, Func<bool> restart)
    {
        List<string> names;
        using (var file = File.OpenRead(Path.Combine(stage, "release.zip")))
        {
            // The user may have deferred the restart. Verify again with the archive locked.
            PackageFiles.Verify(file, digest, CancellationToken.None);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                names = PackageFiles.Extract(zip, stage, version, null);
        }
        string next = Path.Combine(stage, "next");
        try
        {
            if (File.Exists(Path.Combine(root, PackageFiles.Manifest)))
                PackageFiles.WriteManifest(next, names);
            return PackageFiles.Apply(root, stage, names, restart);
        }
        finally { PackageFiles.CleanFiles(next, names); }
    }

    internal static bool StartAndConfirm(string root, string id)
    {
        var info = new ProcessStartInfo(Path.Combine(root, PackageFiles.Core))
            { UseShellExecute = false, WorkingDirectory = root };
        info.EnvironmentVariables[PackageFiles.StartupVariable] = id;
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, PackageFiles.ReadyPrefix + id))
        using (var child = Process.Start(info))
        {
            if (child == null) throw new IOException("无法启动新版。");
            for (int i = 0; i < 300; ++i)
            {
                if (ready.WaitOne(100)) return true;
                if (child.HasExited) throw new IOException("新版在启动时退出，已恢复上一版本。");
            }
            return false;
        }
    }

    private static void Restart(string root, string id)
    {
        using (var child = Process.Start(new ProcessStartInfo(Path.Combine(root, PackageFiles.Launcher), CleanupFlag + " " + id)
            { UseShellExecute = false, WorkingDirectory = root }))
        {
            if (child == null) throw new IOException("无法重新启动 LumeShot。");
        }
    }

    internal static bool Finish(string root, string[] args)
    {
        if (args.Length != 2 || args[0] != CleanupFlag || !ValidId(args[1])) return false;
        string stage = Path.Combine(root, PackageFiles.StagePrefix + args[1]);
        for (int i = 0; i < 20 && File.Exists(Path.Combine(stage, "Apply.exe")); ++i)
        {
            PackageFiles.CleanFiles(stage, new[] { "Apply.exe" });
            if (File.Exists(Path.Combine(stage, "Apply.exe"))) Thread.Sleep(50);
        }
        return true;
    }

    private static void UpdateDisplayVersion(string root, string version)
    {
        if (!File.Exists(Path.Combine(root, PackageFiles.Manifest))) return;
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\LumeShot", true))
                if (key != null && String.Equals(key.GetValue("InstallLocation") as string, root, StringComparison.OrdinalIgnoreCase))
                    key.SetValue("DisplayVersion", version);
        }
        catch { /* An uneditable DisplayVersion must not roll back a successful update. */ }
    }
}
