using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumeShot.Packaging;

namespace Greenshot.Helpers
{
    public enum UpdateCheckStatus
    {
        UpToDate,
        UpdateAvailable,
        NoReleaseYet,
        Failed
    }

    public sealed class UpdateCheckResult
    {
        public UpdateCheckStatus Status { get; internal set; }
        public string CurrentVersion { get; internal set; }
        public string LatestVersion { get; internal set; }
        public string DownloadUrl { get; internal set; }
        public long Size { get; internal set; }
        internal string Digest { get; set; }
        public string ErrorDetail { get; internal set; }
    }

    /// <summary>Manual checks only. Derive asset URLs from the repository, never from release notes or HTML.</summary>
    public static class LumeShotUpdateChecker
    {
        public const string RepoUrl = "https://github.com/kamacheng/lumeshot";
        private const string Releases = RepoUrl + "/releases";
        private const string ReleasesApiUrl = "https://api.github.com/repos/kamacheng/lumeshot/releases/latest";
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { Timeout = Timeout.InfiniteTimeSpan };

        public static string GetCurrentVersionText()
        {
            var file = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location);
            return new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart).ToString();
        }

        public static bool TryParseVersion(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string value = raw.Trim();
            if (value.StartsWith("v", StringComparison.Ordinal)) value = value.Substring(1);
            if (!Version.TryParse(value, out var parsed) || parsed.Build < 0 || parsed.Revision > 0) return false;
            version = new Version(parsed.Major, parsed.Minor, parsed.Build);
            return true;
        }

        private static UpdateCheckResult Compare(string tag, string current)
        {
            if (!TryParseVersion(tag, out var latest) || tag != "v" + latest ||
                !TryParseVersion(current, out var local) || latest.Major > 65535 || latest.Minor > 65535 || latest.Build > 65535)
                throw new InvalidDataException("版本号无效。");
            return new UpdateCheckResult
            {
                Status = latest > local ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                CurrentVersion = current, LatestVersion = latest.ToString()
            };
        }

        private static UpdateCheckResult Failed(string current, string detail) => new UpdateCheckResult
            { Status = UpdateCheckStatus.Failed, CurrentVersion = current, ErrorDetail = detail };

        public static UpdateCheckResult ParseReleaseJson(string json, string currentVersionText)
        {
            try
            {
                using var doc = JsonDocument.Parse(json ?? "", new JsonDocumentOptions { MaxDepth = 32 });
                var root = doc.RootElement;
                if ((root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) ||
                    (root.TryGetProperty("prerelease", out var beta) && beta.GetBoolean()))
                    return Failed(currentVersionText, "暂时没有可用的正式版");
                var result = Compare(root.GetProperty("tag_name").GetString(), currentVersionText);
                if (result.Status == UpdateCheckStatus.UpToDate) return result;

                string file = $"LumeShot-{result.LatestVersion}-portable-win-x64.zip";
                string url = $"{Releases}/download/v{result.LatestVersion}/{file}";
                foreach (var asset in root.GetProperty("assets").EnumerateArray())
                {
                    if (asset.GetProperty("name").GetString() != file) continue;
                    if (result.DownloadUrl != null || asset.GetProperty("state").GetString() != "uploaded" ||
                        (asset.TryGetProperty("browser_download_url", out var link) && link.GetString() != url))
                        return Failed(currentVersionText, "发布文件信息异常");
                    long size = asset.GetProperty("size").GetInt64();
                    string digest = asset.GetProperty("digest").GetString();
                    if (size <= 0 || size > PackageFiles.MaxDownload ||
                        !Regex.IsMatch(digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z"))
                        return Failed(currentVersionText, "缺少有效的文件校验信息");
                    result.DownloadUrl = url;
                    result.Digest = digest.Substring(7);
                    result.Size = size;
                }
                return result.DownloadUrl != null ? result : Failed(currentVersionText, "新版尚未提供完整更新包");
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException ||
                e is System.Collections.Generic.KeyNotFoundException || e is FormatException || e is InvalidDataException)
            {
                return Failed(currentVersionText, "发布信息不完整，请稍后重试");
            }
        }

        public static Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct = default) =>
            CheckLatestAsync(Client, GetCurrentVersionText(), ct);

        internal static async Task<UpdateCheckResult> CheckLatestAsync(HttpClient client, string current, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            var token = timeout.Token;
            UpdateCheckResult result = null;
            try
            {
                try
                {
                    using var response = await SendAsync(client, new Uri(ReleasesApiUrl), HttpMethod.Get, token).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        result = await ReadReleaseAsync(response, current, token).ConfigureAwait(false);
                        if (result.Status != UpdateCheckStatus.Failed) return result;
                    }
                }
                catch (HttpRequestException) when (!token.IsCancellationRequested) { }

                // Public API quotas are shared by IP. HEAD only reads the latest stable tag.
                using var latest = await SendAsync(client, new Uri(Releases + "/latest"), HttpMethod.Head, token, false)
                    .ConfigureAwait(false);
                if (latest.StatusCode == HttpStatusCode.NotFound)
                    return new UpdateCheckResult { Status = UpdateCheckStatus.NoReleaseYet, CurrentVersion = current };
                const string tagPrefix = Releases + "/tag/";
                var location = latest.Headers.Location;
                if (!IsRedirect(latest.StatusCode) || location == null || !location.IsAbsoluteUri ||
                    !location.AbsoluteUri.StartsWith(tagPrefix, StringComparison.Ordinal))
                    return result ?? Failed(current, "无法获取版本信息，请稍后重试");
                var version = Compare(location.AbsoluteUri.Substring(tagPrefix.Length), current);
                if (version.Status == UpdateCheckStatus.UpToDate) return version;

                // Published alongside the ZIP. Pin both the manifest and the file to the same release.
                var manifest = new Uri($"{Releases}/download/v{version.LatestVersion}/LumeShot-update.json");
                using var backup = await SendAsync(client, manifest, HttpMethod.Get, token).ConfigureAwait(false);
                if (!backup.IsSuccessStatusCode) return result ?? Failed(current, "暂时无法校验新版，请稍后重试");
                var fallback = await ReadReleaseAsync(backup, current, token).ConfigureAwait(false);
                return fallback.LatestVersion == version.LatestVersion ? fallback : Failed(current, "发布信息不一致，请稍后重试");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                (ex is HttpRequestException || ex is IOException || ex is InvalidDataException ||
                 ex is OperationCanceledException || ex is ObjectDisposedException))
            {
                return Failed(current, token.IsCancellationRequested ? "检查超时，请重试" : "无法连接更新服务，请稍后重试");
            }
        }

        private static async Task<UpdateCheckResult> ReadReleaseAsync(HttpResponseMessage response, string current, CancellationToken ct)
        {
            using var data = new MemoryStream();
            await CopyAsync(response, data, 1024 * 1024, null, ct).ConfigureAwait(false);
            return ParseReleaseJson(Encoding.UTF8.GetString(data.ToArray()).TrimStart('\uFEFF'), current);
        }

        private static bool IsRedirect(HttpStatusCode status) =>
            (int)status is 301 or 302 or 303 or 307 or 308;

        private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri url, HttpMethod method,
            CancellationToken ct, bool follow = true)
        {
            for (int redirect = 0; redirect <= 4; redirect++)
            {
                if (url.Scheme != "https" || !url.IsDefaultPort || !string.IsNullOrEmpty(url.UserInfo) ||
                    !(url.Host is "github.com" or "api.github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("下载地址异常。");
                using var request = new HttpRequestMessage(method, url);
                request.Headers.UserAgent.ParseAdd("LumeShot/" + GetCurrentVersionText());
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!follow || !IsRedirect(response.StatusCode)) return response;
                using (response)
                {
                    if (response.Headers.Location == null) throw new InvalidDataException("下载地址缺失。");
                    url = new Uri(url, response.Headers.Location);
                }
            }
            throw new InvalidDataException("重定向次数过多。");
        }

        internal static async Task CopyAsync(HttpResponseMessage response, Stream destination, long limit,
            IProgress<int> progress, CancellationToken ct)
        {
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("更新服务暂不可用。");
            long? length = response.Content.Headers.ContentLength;
            if (length > limit || (progress != null && length.HasValue && length.Value != limit))
                throw new InvalidDataException("文件大小与发布信息不符。");
            using var src = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var registration = ct.Register(src.Dispose);
            var buffer = new byte[81920];
            long total = 0;
            int last = -1, n;
            while ((n = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) != 0)
            {
                total += n;
                if (total > limit) throw new InvalidDataException("文件超出预期大小。");
                await destination.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                int value = (int)(total * 100 / limit);
                if (value != last) progress?.Report(value);
                last = value;
            }
            ct.ThrowIfCancellationRequested();
        }

        internal static Task<PreparedUpdate> DownloadAsync(UpdateCheckResult update, IProgress<int> progress,
            CancellationToken ct) => DownloadAsync(Client, AppContext.BaseDirectory, update, progress, ct);

        internal static async Task<PreparedUpdate> DownloadAsync(HttpClient client, string appDir, UpdateCheckResult update,
            IProgress<int> progress, CancellationToken ct)
        {
            if (update.Status != UpdateCheckStatus.UpdateAvailable || string.IsNullOrEmpty(update.Digest))
                throw new InvalidDataException("缺少校验信息。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var token = timeout.Token;
            var prepared = PreparedUpdate.Create(appDir, update);
            try
            {
                using var response = await SendAsync(client, new Uri(update.DownloadUrl), HttpMethod.Get, token).ConfigureAwait(false);
                using var zip = new FileStream(prepared.Archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
                await CopyAsync(response, zip, update.Size, progress, token).ConfigureAwait(false);
                if (zip.Length != update.Size) throw new InvalidDataException("下载不完整。");
                PackageFiles.Verify(zip, update.Digest, token);
                using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Read, true))
                    PackageFiles.Inspect(archive);
                token.ThrowIfCancellationRequested();
                return prepared;
            }
            catch
            {
                prepared.Dispose();
                throw;
            }
        }
    }
}
