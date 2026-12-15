// Shared by the desktop app, the bootstrapper and Setup. Keep compatible with the inbox .NET 4.8 csc.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace LumeShot.Packaging
{
    internal static class PackageFiles
    {
        internal const string Launcher = "LumeShot.exe";
        internal const string Core = @"app\LumeShot.exe";
        internal const string Preferences = @"app\lumeshot.ini";
        internal const string Manifest = @"app\installed.files";
        internal const string StartupVariable = "LUMESHOT_UPDATE_SESSION";
        internal const string ReadyPrefix = @"Local\LumeShot.Update.Ready.";
        internal const string StagePrefix = ".lumeshot-update-";
        internal const long MaxDownload = 128L * 1024 * 1024;
        private const long MaxExpanded = 384L * 1024 * 1024;
        private static readonly string[] Required =
        {
            Launcher, Core, @"app\LumeShot.exe.config", @"app\Greenshot.Base.dll", @"app\Greenshot.Editor.dll",
            @"app\log4net.xml", @"app\Languages\greenshot.zh-CN.ini", @"app\Languages\greenshot.en-US.ini", Preferences
        };
        private static readonly Regex Allowed = new Regex(
            @"\A(?:LumeShot\.exe|app\\(?:LumeShot\.exe(?:\.config)?|[A-Za-z0-9][A-Za-z0-9._-]*\.dll|log4net\.xml|LICENSE|icon\.ico|lumeshot\.ini|Languages\\greenshot\.(?:zh-CN|zh-TW|en-US)\.ini))\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static void CheckOrdinaryPath(string path)
        {
            // A directory junction (including a broken one) must never redirect a write or a cleanup.
            for (string p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
            {
                try
                {
                    if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("不支持通过目录联接或符号链接更新。");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        internal static string ValidateRoot(string path, bool allowNew)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidDataException("请选择独立的 LumeShot 文件夹。");
            var root = new DirectoryInfo(path);
            if (root.Parent == null || root.FullName.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidDataException("请使用本地独立文件夹。");
            CheckOrdinaryPath(root.FullName);
            if (allowNew)
            {
                if (!root.Exists || !root.EnumerateFileSystemInfos().Any()) return root.FullName;
                // Windows may have kept the running uninstall stub locked on the last uninstall.
                string stub = Path.Combine(root.FullName, "Uninstall.exe");
                CheckOrdinaryPath(stub);
                if (File.Exists(stub))
                {
                    var info = FileVersionInfo.GetVersionInfo(stub);
                    if (info.ProductName != "LumeShot" || info.FileDescription != "LumeShot Setup")
                        throw new InvalidDataException("此目录已有其他卸载程序。");
                    if (!root.EnumerateFileSystemInfos().Skip(1).Any()) return root.FullName;
                }
            }

            foreach (string rel in new[] { Launcher, Core, @"app\Greenshot.Base.dll" })
            {
                string file = Path.Combine(root.FullName, rel);
                CheckOrdinaryPath(file);
                if (!File.Exists(file) || (rel != @"app\Greenshot.Base.dll" &&
                    FileVersionInfo.GetVersionInfo(file).ProductName != "LumeShot"))
                    throw new InvalidDataException("请选择空文件夹或完整的 LumeShot 程序目录。");
            }
            return root.FullName;
        }

        internal static string NewStage(string root)
        {
            string dir = Path.Combine(root, StagePrefix + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(dir)) throw new IOException("无法创建更新目录。");
            Directory.CreateDirectory(dir);
            CheckOrdinaryPath(dir);
            try { File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.Hidden); }
            catch (IOException) { }
            return dir;
        }

        internal static void Verify(Stream input, string expected, CancellationToken ct)
        {
            if (input.Length <= 0 || input.Length > MaxDownload)
                throw new InvalidDataException("更新包大小异常。");
            input.Position = 0;
            using (var hash = SHA256.Create())
            {
                byte[] buffer = new byte[81920];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    hash.TransformBlock(buffer, 0, n, buffer, 0);
                }
                hash.TransformFinalBlock(buffer, 0, 0);
                if (!String.Equals(BitConverter.ToString(hash.Hash).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包校验未通过。");
            }
            input.Position = 0;
        }

        private static bool IsPackageFile(string name)
        {
            return name.Length <= 125 && Allowed.IsMatch(name) && !name.Contains("..") &&
                !Regex.IsMatch(Path.GetFileName(name), @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\.", RegexOptions.IgnoreCase);
        }

        internal static Dictionary<string, ZipArchiveEntry> Inspect(ZipArchive archive)
        {
            var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long remaining = MaxExpanded;
            const string prefix = @"LumeShot\";
            if (archive.Entries.Count > 256) throw new InvalidDataException("更新包文件过多。");
            foreach (var entry in archive.Entries)
            {
                string path = entry.FullName.Replace('/', '\\');
                if (path == prefix || path == prefix + @"app\" || path == prefix + @"app\Languages\") continue;
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("更新包路径错误。");
                string name = path.Substring(prefix.Length);
                if (!IsPackageFile(name) || files.ContainsKey(name) || entry.Length <= 0 || entry.Length > remaining)
                    throw new InvalidDataException("更新包包含异常文件。");
                remaining -= entry.Length;
                files.Add(name, entry);
            }
            if (Required.Any(f => !files.ContainsKey(f))) throw new InvalidDataException("更新包文件不完整。");
            return files;
        }

        // Expand to a private, empty sibling first. Never extract over the running program.
        internal static List<string> Extract(ZipArchive zip, string stage, string version, Action<double> progress)
        {
            var entries = Inspect(zip);
            var names = new List<string>(entries.Keys);
            string next = Path.Combine(stage, "next");
            if (Directory.Exists(next)) throw new IOException("更新目录被占用。");
            Directory.CreateDirectory(Path.Combine(next, @"app\Languages"));
            var buffer = new byte[81920];
            long total = entries.Values.Sum(e => e.Length);
            long extracted = 0;
            try
            {
                foreach (var pair in entries)
                {
                    string file = Path.Combine(next, pair.Key);
                    CheckOrdinaryPath(file);
                    using (var src = pair.Value.Open())
                    using (var dst = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        long left = pair.Value.Length;
                        int n;
                        while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (n > left) throw new InvalidDataException("解压大小异常。");
                            dst.Write(buffer, 0, n);
                            left -= n;
                        }
                        if (left != 0) throw new InvalidDataException("更新文件不完整。");
                    }
                    extracted += pair.Value.Length;
                    if (progress != null) progress((double)extracted / total);
                }
                ValidateRoot(next, false);
                foreach (var rel in new[] { Launcher, Core })
                {
                    var info = FileVersionInfo.GetVersionInfo(Path.Combine(next, rel));
                    if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart).ToString() != version)
                        throw new InvalidDataException("文件版本与发布版本不一致。");
                }
                return names;
            }
            catch
            {
                CleanFiles(next, names);
                throw;
            }
        }

        // Existing preferences are never part of a replacement. Unknown files stay in place.
        // The rollback folder survives if any restore fails, including sharing violations.
        internal static bool Apply(string root, string stage, List<string> files, Func<bool> start)
        {
            string next = Path.Combine(stage, "next");
            string backup = Path.Combine(stage, "previous");
            var changes = new List<string>();
            var originals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(backup)) throw new IOException("备份目录被占用。");
            CheckOrdinaryPath(root);
            CheckOrdinaryPath(stage);
            foreach (var name in files)
            {
                if (!IsPackageFile(name) && name != Manifest && name != "Uninstall.exe")
                    throw new InvalidDataException("异常的更新路径。");
                CheckOrdinaryPath(Path.Combine(root, name));
                CheckOrdinaryPath(Path.Combine(next, name));
            }
            Directory.CreateDirectory(Path.Combine(root, @"app\Languages"));
            Directory.CreateDirectory(Path.Combine(backup, @"app\Languages"));
            try
            {
                foreach (var name in files)
                {
                    string dest = Path.Combine(root, name);
                    string source = Path.Combine(next, name);
                    if (File.Exists(dest))
                    {
                        if (String.Equals(name, Preferences, StringComparison.OrdinalIgnoreCase)) continue;
                        originals.Add(name);
                        File.Replace(source, dest, Path.Combine(backup, name));
                    }
                    else File.Move(source, dest);
                    changes.Add(name);
                }
                // A live process that has not yet reported ready may be blocked on a system prompt.
                // Never replace its files or remove the recovery copy in that case.
                if (start != null && !start()) return false;
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                changes.Reverse();
                foreach (var name in changes)
                {
                    string dest = Path.Combine(root, name);
                    try
                    {
                        CheckOrdinaryPath(dest);
                        if (originals.Contains(name)) File.Replace(Path.Combine(backup, name), dest, null);
                        else File.Delete(dest);
                    }
                    catch (Exception ex) { errors.Add(ex); }
                }
                if (errors.Count > 1) throw new AggregateException("请保留备份目录 " + backup, errors);
                TrimEmpty(backup);
                throw;
            }
            CleanFiles(backup, originals);
            TrimEmpty(backup);
            return true;
        }

        internal static void WriteManifest(string next, List<string> names)
        {
            var owned = names.Where(n => IsPackageFile(n) && !String.Equals(n, Preferences, StringComparison.OrdinalIgnoreCase));
            using (var stream = new FileStream(Path.Combine(next, Manifest), FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream))
                foreach (var file in owned) writer.WriteLine(file);
            names.Add(Manifest);
        }

        internal static string[] ReadManifest(string root)
        {
            string path = Path.Combine(root, Manifest);
            CheckOrdinaryPath(path);
            if (!File.Exists(path) || new FileInfo(path).Length > 65536)
                throw new InvalidDataException("缺少有效的安装清单。");
            string[] names = File.ReadAllLines(path);
            if (names.Length > 256 || names.Any(n => !IsPackageFile(n) ||
                    String.Equals(n, Preferences, StringComparison.OrdinalIgnoreCase)) ||
                Required.Where(n => n != Preferences).Any(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException("安装清单不完整。");
            foreach (string name in names) CheckOrdinaryPath(Path.Combine(root, name));
            return names;
        }

        internal static void RemoveInstalledFiles(string root)
        {
            root = ValidateRoot(root, false);
            string[] names = ReadManifest(root);
            CheckOrdinaryPath(Path.Combine(root, Preferences));
            var stage = NewStage(root);
            Directory.CreateDirectory(Path.Combine(stage, @"app\Languages"));
            var moved = new List<string>();
            try
            {
                foreach (var name in names.Concat(new[] { Preferences, Manifest }))
                {
                    string source = Path.Combine(root, name);
                    if (!File.Exists(source)) continue;
                    File.Move(source, Path.Combine(stage, name));
                    moved.Add(name);
                }
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                moved.Reverse();
                foreach (string name in moved)
                {
                    try { File.Move(Path.Combine(stage, name), Path.Combine(root, name)); }
                    catch (Exception ex) { errors.Add(ex); }
                }
                if (errors.Count > 1) throw new AggregateException("请保留备份目录 " + stage, errors);
                TrimEmpty(stage);
                throw;
            }
            CleanFiles(stage, moved);
        }

        internal static void CleanFiles(string dir, IEnumerable<string> names)
        {
            bool appFiles = false;
            foreach (var name in names)
            {
                try
                {
                    if (name.StartsWith(@"app\", StringComparison.OrdinalIgnoreCase)) appFiles = true;
                    string file = Path.Combine(dir, name);
                    CheckOrdinaryPath(file);
                    File.Delete(file);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidDataException) { }
            }
            TrimEmpty(dir, appFiles);
        }

        internal static void TrimEmpty(string dir, bool includeApp = true)
        {
            var paths = includeApp ? new[] { Path.Combine(dir, @"app\Languages"), Path.Combine(dir, "app"), dir } : new[] { dir };
            foreach (var path in paths)
            {
                try { CheckOrdinaryPath(path); Directory.Delete(path, false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidDataException) { }
            }
        }
    }
}
