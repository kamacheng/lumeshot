using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Greenshot.Base.Threading;
using LumeShot.Packaging;

namespace Greenshot.Helpers
{
    /// <summary>Owns a single verified download until the user asks the launcher to take over.</summary>
    internal sealed class PreparedUpdate : IDisposable
    {
        private readonly string _stage;
        private readonly UpdateCheckResult _release;
        private bool _handedOff;
        internal string Archive => Path.Combine(_stage, "release.zip");
        internal string Version => _release.LatestVersion;

        private PreparedUpdate(string stage, UpdateCheckResult release)
        {
            _stage = stage;
            _release = release;
        }

        internal static PreparedUpdate Create(string appDir, UpdateCheckResult release)
        {
            var app = new DirectoryInfo(appDir);
            if (!app.Name.Equals("app", StringComparison.OrdinalIgnoreCase) || app.Parent == null)
                throw new NotSupportedException("请使用完整的便携版或安装版。");
            string root = PackageFiles.ValidateRoot(app.Parent.FullName, false);
            return new PreparedUpdate(PackageFiles.NewStage(root), release);
        }

        internal void Start()
        {
            if (_handedOff || !File.Exists(Archive)) throw new IOException("请重新下载。");
            string root = PackageFiles.ValidateRoot(Directory.GetParent(_stage).FullName, false);
            PackageFiles.CheckOrdinaryPath(Archive);
            string worker = Path.Combine(_stage, "Apply.exe");
            // Use the currently installed bootstrapper. Nothing from the ZIP runs before verification.
            File.Copy(Path.Combine(root, PackageFiles.Launcher), worker, false);
            try
            {
                using var self = Process.GetCurrentProcess();
                using var process = Process.Start(new ProcessStartInfo(worker, $"--apply-update {self.Id} {Version} {_release.Digest}")
                {
                    WorkingDirectory = root,
                    UseShellExecute = false
                });
                if (process == null) throw new IOException("无法启动更新。");
                _handedOff = true;
            }
            catch
            {
                PackageFiles.CleanFiles(_stage, new[] { "Apply.exe" });
                throw;
            }
        }

        internal static bool ConfirmStartup()
        {
            string id = Environment.GetEnvironmentVariable(PackageFiles.StartupVariable);
            if (!Guid.TryParseExact(id, "N", out _)) return false;
            Environment.SetEnvironmentVariable(PackageFiles.StartupVariable, null);
            if (!EventWaitHandle.TryOpenExisting(PackageFiles.ReadyPrefix + id, out var ready)) return false;
            using (ready) ready.Set();
            CleanupWorkerAsync(id).FireAndLog("Remove completed LumeShot update helper");
            return true;
        }

        private static async Task CleanupWorkerAsync(string id)
        {
            string root = new DirectoryInfo(AppContext.BaseDirectory).Parent.FullName;
            string stage = Path.Combine(root, PackageFiles.StagePrefix + id);
            for (int attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(250).ConfigureAwait(false);
                if (!File.Exists(Path.Combine(stage, "Apply.exe"))) return;
                PackageFiles.CleanFiles(stage, new[] { "Apply.exe" });
                if (!File.Exists(Path.Combine(stage, "Apply.exe"))) return;
            }
        }

        public void Dispose()
        {
            if (!_handedOff) PackageFiles.CleanFiles(_stage, new[] { "release.zip", "Apply.exe" });
        }
    }
}
