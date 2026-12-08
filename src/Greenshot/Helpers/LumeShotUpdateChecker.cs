using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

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
        public UpdateCheckStatus Status { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string DownloadUrl { get; set; }
        public string ErrorDetail { get; set; }
    }

    /// <summary>
    /// Lightweight on-demand GitHub Releases update checker for LumeShot (zero background polling).
    /// </summary>
    public static class LumeShotUpdateChecker
    {
        public const string RepoUrl = "https://github.com/kamacheng/lumeshot";
        public const string ReleasesPageUrl = "https://github.com/kamacheng/lumeshot/releases/latest";
        public const string ReleasesApiUrl = "https://api.github.com/repos/kamacheng/lumeshot/releases/latest";

        private static readonly Regex TagNameRegex = new Regex("\"tag_name\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HtmlUrlRegex = new Regex("\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SetupAssetRegex = new Regex("\"browser_download_url\"\\s*:\\s*\"(https://[^\"]+-setup\\.exe)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string GetCurrentVersionText()
        {
            try
            {
                string loc = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                {
                    string fv = FileVersionInfo.GetVersionInfo(loc).FileVersion;
                    if (TryParseVersion(fv, out var v))
                    {
                        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
                    }
                }
            }
            catch
            {
                // Fall back to default version
            }

            return "1.0.0";
        }

        public static bool TryParseVersion(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string cleaned = raw.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(1);
            }

            // Strip pre-release or build metadata suffix (e.g. 1.2.0-beta.1 -> 1.2.0)
            int dash = cleaned.IndexOfAny(new[] { '-', '+', ' ' });
            if (dash > 0)
            {
                cleaned = cleaned.Substring(0, dash);
            }

            var parts = cleaned.Split('.');
            if (parts.Length < 2) return false;

            if (!int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor))
            {
                return false;
            }
            int build = 0;
            if (parts.Length >= 3 && !int.TryParse(parts[2], out build))
            {
                build = 0;
            }

            version = new Version(major, minor, build);
            return true;
        }

        public static UpdateCheckResult ParseReleaseJson(string json, string currentVersionText)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Failed,
                    CurrentVersion = currentVersionText,
                    ErrorDetail = "Empty response"
                };
            }

            var tagMatch = TagNameRegex.Match(json);
            if (!tagMatch.Success || !TryParseVersion(tagMatch.Groups[1].Value, out var latestVer))
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Failed,
                    CurrentVersion = currentVersionText,
                    ErrorDetail = "Invalid release tag"
                };
            }

            TryParseVersion(currentVersionText, out var currentVer);
            currentVer ??= new Version(1, 0, 0);

            string latestText = $"{latestVer.Major}.{latestVer.Minor}.{Math.Max(0, latestVer.Build)}";
            var setupMatch = SetupAssetRegex.Match(json);
            var pageMatch = HtmlUrlRegex.Match(json);
            string url = pageMatch.Success
                ? UnescapeJsonUrl(pageMatch.Groups[1].Value)
                : (setupMatch.Success ? UnescapeJsonUrl(setupMatch.Groups[1].Value) : ReleasesPageUrl);

            return new UpdateCheckResult
            {
                Status = latestVer > currentVer ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                CurrentVersion = currentVersionText,
                LatestVersion = latestText,
                DownloadUrl = url
            };
        }

        public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct = default)
        {
            string currentText = GetCurrentVersionText();
            try
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                }
                catch
                {
                    // Already configured on OS default
                }

                var req = (HttpWebRequest)WebRequest.Create(ReleasesApiUrl);
                req.Method = "GET";
                req.Accept = "application/vnd.github+json";
                req.UserAgent = $"LumeShot/{currentText}";
                req.Timeout = 7000;
                req.ReadWriteTimeout = 7000;

                using (ct.Register(() => { try { req.Abort(); } catch { } }))
                using (var resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream))
                {
                    string body = await reader.ReadToEndAsync().ConfigureAwait(false);
                    return ParseReleaseJson(body, currentText);
                }
            }
            catch (WebException wex) when (wex.Response is HttpWebResponse httpResp && httpResp.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.NoReleaseYet,
                    CurrentVersion = currentText,
                    DownloadUrl = RepoUrl
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Failed,
                    CurrentVersion = currentText,
                    ErrorDetail = ex.Message
                };
            }
        }

        private static string UnescapeJsonUrl(string s) => s?.Replace("\\/", "/") ?? ReleasesPageUrl;
    }
}
