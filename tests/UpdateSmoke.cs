// Test only the release parser, offline transport and file transaction. Never start a program or call Setup.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Greenshot.Helpers;
using LumeShot.Packaging;
using Check = Greenshot.Helpers.LumeShotUpdateChecker;

internal static class UpdateSmoke
{
    private static int checks;
    private static void Require(bool value, string context)
    {
        if (!value) throw new Exception(context);
        checks++;
    }

    private static void Reject<T>(Action func, string context) where T : Exception
    {
        try { func(); }
        catch (T) { checks++; return; }
        throw new Exception("Accepted " + context);
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, HttpResponseMessage> Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Reply(req));
        }
    }

    private sealed class ProgressSink : IProgress<int>
    {
        internal int Value = -1;
        internal Action OnProgress;
        public void Report(int value)
        {
            if (value <= Value || value > 100) throw new Exception("Unstable download progress");
            Value = value;
            if (OnProgress != null) OnProgress();
        }
    }

    private static HttpResponseMessage Redirect(string url)
    {
        var result = new HttpResponseMessage(HttpStatusCode.Found);
        result.Headers.Location = new Uri(url);
        return result;
    }

    private static HttpResponseMessage Data(byte[] bytes)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }

    static int Main(string[] args)
    {
        try
        {
            Test(File.ReadAllBytes(args[0]), File.ReadAllText(args[1]));
            Console.WriteLine("PASS {0} update assertions. Isolated fixture only.", checks);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static void Test(byte[] bytes, string manifest)
    {
        const string old = "0.0.1";
        var good = Check.ParseReleaseJson(manifest, old);
        Require(good.Status == UpdateCheckStatus.UpdateAvailable && good.Size == bytes.Length, "metadata");
        string version = good.LatestVersion;
        Require(good.DownloadUrl == Check.RepoUrl + "/releases/download/v" + version + "/LumeShot-" + version +
            "-portable-win-x64.zip", "unexpected download URL");
        Require(Check.ParseReleaseJson(manifest, version).Status == UpdateCheckStatus.UpToDate, "repeat");
        Require(Check.ParseReleaseJson(manifest, "65535.0.0").Status == UpdateCheckStatus.UpToDate, "downgrade");
        foreach (string bad in new[] { "", "{}", "not JSON", manifest.Replace("v" + version, "v" + version + "-beta"),
            manifest.Replace("v" + version, "../"), manifest.Replace("sha256:", "sha1:"), manifest.Replace("uploaded", "draft"),
            manifest.Replace("win-x64", "win-arm64"), manifest.Replace("\"digest\"", "\"missing\""),
            manifest.Insert(manifest.IndexOf('{') + 1, "\"prerelease\":true,"),
            manifest.Insert(manifest.IndexOf('{') + 1, "\"draft\":true,"),
            manifest.Insert(manifest.IndexOf("\"digest\"", StringComparison.Ordinal), "\"browser_download_url\":\"https://example.org/file\",") })
            Require(Check.ParseReleaseJson(bad, old).Status == UpdateCheckStatus.Failed, "invalid release accepted");

        var fake = new FakeServer();
        using (var http = new HttpClient(fake))
        {
            var token = CancellationToken.None;
            fake.Reply = req => new HttpResponseMessage(HttpStatusCode.NotFound);
            Require(Check.CheckLatestAsync(http, old, token).GetAwaiter().GetResult().Status == UpdateCheckStatus.NoReleaseYet, "missing release");
            int requests = 0;
            fake.Reply = req =>
            {
                requests++;
                if (req.RequestUri.Host == "api.github.com") return new HttpResponseMessage(HttpStatusCode.Forbidden);
                if (req.Method == HttpMethod.Head) return Redirect(Check.RepoUrl + "/releases/tag/v" + version);
                Require(req.RequestUri.AbsoluteUri == Check.RepoUrl + "/releases/download/v" + version + "/LumeShot-update.json",
                    "fallback tag not pinned");
                return Data(System.Text.Encoding.UTF8.GetBytes(manifest));
            };
            var release = Check.CheckLatestAsync(http, old, token).GetAwaiter().GetResult();
            Require(release.Digest == good.Digest && requests == 3, "rate-limit fallback failed");
            requests = 0;
            Require(Check.CheckLatestAsync(http, version, token).GetAwaiter().GetResult().Status == UpdateCheckStatus.UpToDate &&
                requests == 2, "unnecessary fallback download");

            var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixture-" + Guid.NewGuid().ToString("N"));
            var app = Path.Combine(root, "app");
            var core = Path.Combine(root, PackageFiles.Core);
            var prefs = Path.Combine(root, PackageFiles.Preferences);
            var dll = Path.Combine(root, @"app\Greenshot.Base.dll");
            var extra = Path.Combine(app, "mine.txt");
            var inventory = Path.Combine(root, PackageFiles.Manifest);
            Directory.CreateDirectory(app);
            File.WriteAllText(extra, "untouched");
            Reject<InvalidDataException>(() => PackageFiles.ValidateRoot(root, true), "unrelated directory");
            File.Copy("LumeShot.exe", Path.Combine(root, PackageFiles.Launcher));
            File.Copy("LumeShot.exe", core);
            File.WriteAllText(dll, "old version");
            File.WriteAllText(prefs, "RegionHotkey=Ctrl+4");
            File.WriteAllText(inventory, "old inventory");
            Reject<InvalidDataException>(() => PackageFiles.ReadManifest(root), "incomplete manifest");

            fake.Reply = req => Redirect("https://example.org/untrusted");
            Reject<InvalidDataException>(() => Check.DownloadAsync(http, app, release, new ProgressSink(), token)
                .GetAwaiter().GetResult(), "foreign redirect");
            fake.Reply = req => Data(new byte[bytes.Length - 1]);
            Reject<InvalidDataException>(() => Check.DownloadAsync(http, app, release, new ProgressSink(), token)
                .GetAwaiter().GetResult(), "short response");
            fake.Reply = req => Data(new byte[bytes.Length]);
            Reject<InvalidDataException>(() => Check.DownloadAsync(http, app, release, new ProgressSink(), token)
                .GetAwaiter().GetResult(), "checksum mismatch");
            fake.Reply = req => Data(bytes);
            using (var cts = new CancellationTokenSource())
            {
                var cancelling = new ProgressSink { OnProgress = cts.Cancel };
                Reject<OperationCanceledException>(() => Check.DownloadAsync(http, app, release, cancelling, cts.Token)
                    .GetAwaiter().GetResult(), "cancelled download");
            }
            Require(Directory.GetDirectories(root, PackageFiles.StagePrefix + "*").Length == 0, "download debris");
            foreach (var evil in new[] { "LumeShot/../../mine.txt", "LumeShot/app/not-ours.exe", "LumeShot/app/AUX.dll",
                "LumeShot/app/b.dll:metadata", "LumeShot/app/LUMESHOT.EXE", @"LumeShot\app\..\a.dll" })
            {
                using (var buffer = new MemoryStream())
                {
                    buffer.Write(bytes, 0, bytes.Length);
                    buffer.Position = 0;
                    using (var z = new ZipArchive(buffer, ZipArchiveMode.Update, true))
                    using (var stream = z.CreateEntry(evil).Open()) stream.WriteByte(42);
                    buffer.Position = 0;
                    using (var z = new ZipArchive(buffer, ZipArchiveMode.Read))
                        Reject<InvalidDataException>(() => PackageFiles.Inspect(z), evil);
                }
            }
            var progress = new ProgressSink();
            fake.Reply = req => req.RequestUri.AbsoluteUri == release.DownloadUrl ?
                Redirect("https://release-assets.githubusercontent.com/test") : Data(bytes);
            using (var download = Check.DownloadAsync(http, app, release, progress, token).GetAwaiter().GetResult())
            {
                Require(progress.Value == 100 && File.Exists(download.Archive), "download incomplete");
                string stage = Path.GetDirectoryName(download.Archive);
                Reject<InvalidDataException>(() => ApplyUpdate.Install(root, stage, version, new string('0', 64), null), "changed checksum at restart");
                Reject<InvalidDataException>(() => ApplyUpdate.Install(root, stage, "88.77.66", release.Digest, null), "mismatched binaries");
                using (var locked = File.Open(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Reject<IOException>(() => ApplyUpdate.Install(root, stage, version, release.Digest, null), "locked previous version");
                VerifyPrevious(root, prefs, dll, extra, inventory);
                Reject<IOException>(() => ApplyUpdate.Install(root, stage, version, release.Digest,
                    delegate { throw new IOException("Simulated launch failure"); }), "simulated failure");
                VerifyPrevious(root, prefs, dll, extra, inventory);
                bool started = false;
                ApplyUpdate.Install(root, stage, version, release.Digest, delegate { started = true; return true; });
                Require(started && new FileInfo(dll).Length > 1024, "release not applied");
                Require(File.ReadAllText(prefs) == "RegionHotkey=Ctrl+4" && File.ReadAllText(extra) == "untouched", "lost user data");
                var owned = PackageFiles.ReadManifest(root);
                Require(owned.Contains(PackageFiles.Core) && !owned.Contains(PackageFiles.Preferences) &&
                    !owned.Contains(@"app\mine.txt"), "uninstall includes user data");
                using (var locked = File.Open(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Reject<IOException>(() => PackageFiles.RemoveInstalledFiles(root), "locked file during removal");
                Require(File.Exists(core) && File.Exists(prefs) && File.Exists(inventory), "failed removal did not roll back");
                PackageFiles.RemoveInstalledFiles(root);
                Require(!File.Exists(core) && !File.Exists(inventory) && File.Exists(extra), "wrong file ownership during cleanup");
            }
            PackageFiles.CleanFiles(root, new[] { PackageFiles.Manifest, PackageFiles.Preferences, @"app\mine.txt" });
            Require(!Directory.Exists(root), "staging folder not cleaned");
        }
    }

    private static void VerifyPrevious(string root, string prefs, string dll, string extra, string manifest)
    {
        Require(File.ReadAllText(prefs) == "RegionHotkey=Ctrl+4" && File.ReadAllText(extra) == "untouched" &&
            File.ReadAllText(dll) == "old version" && File.ReadAllText(manifest) == "old inventory", "rollback lost original files");
        Require(Directory.GetFiles(Path.Combine(root, "app"), "*", SearchOption.AllDirectories).Length == 5, "rollback left new files");
    }
}
