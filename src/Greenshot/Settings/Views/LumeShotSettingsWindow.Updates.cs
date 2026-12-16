using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Threading;
using Greenshot.Capturing.Views;
using Greenshot.Helpers;
using Greenshot.Pin;
using Greenshot.Shell;

namespace Greenshot.Settings.Views
{
    public partial class LumeShotSettingsWindow
    {
        private static PreparedUpdate _readyUpdate;
        private UpdateCheckResult _available;
        private CancellationTokenSource _updateOperation;
        private bool _restarting;

        static LumeShotSettingsWindow()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => _readyUpdate?.Dispose();
        }

        private void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_restarting) return;
            if (_updateOperation != null)
            {
                CheckUpdateBtn.IsEnabled = false;
                _updateOperation.Cancel();
                return;
            }
            if (_readyUpdate != null) RestartForUpdateAsync().FireAndLog("Apply LumeShot update", Log);
            else RunUpdateAsync().FireAndLog("Check or download LumeShot update", Log);
        }

        private void ShowUpdate(string heading, string detail, string action, int percent = -1)
        {
            UpdateHeading.Text = heading;
            UpdateHeading.Visibility = heading == "版本更新" ? Visibility.Collapsed : Visibility.Visible;
            UpdateStatusText.ToolTip = detail;
            UpdateStatusText.MaxHeight = UpdateHeading.Visibility == Visibility.Visible ? 21 : 38;
            UpdateStatusText.Text = detail;
            CheckUpdateBtn.Content = action;
            UpdateProgress.Visibility = percent < 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateProgress.Value = Math.Max(0, percent);
        }

        private void ShowReadyUpdate() =>
            ShowUpdate($"v{_readyUpdate.Version} 已就绪", "校验通过，重启后保留个人设置", "重启更新");

        private void ShowDownloadProgress(int percent)
        {
            string size = $"{_available.Size / 1048576d:0.#} MB";
            if (percent < 100)
                ShowUpdate($"正在下载 v{_available.LatestVersion}", $"{percent}%　共 {size}", "取消下载", percent);
            else
                ShowUpdate($"正在校验 v{_available.LatestVersion}", "下载完成，正在核对文件…", "取消更新", 100);
        }

        private async Task RunUpdateAsync()
        {
            using var op = new CancellationTokenSource();
            _updateOperation = op;
            var token = op.Token;
            try
            {
                if (_available == null)
                {
                    ShowUpdate("版本更新", "正在检查最新版本…", "取消检查");
#pragma warning disable RS0030 // R10: desktop boundary. Even proxy discovery on first use must stay off the capture dispatcher.
                    var result = await Task.Run(() => LumeShotUpdateChecker.CheckLatestAsync(token), token);
#pragma warning restore RS0030
                    token.ThrowIfCancellationRequested();
                    if (!IsLoaded) return;
                    switch (result.Status)
                    {
                        case UpdateCheckStatus.UpdateAvailable:
                            _available = result;
                            ShowUpdate($"发现新版 v{result.LatestVersion}", $"{result.Size / 1048576d:0.#} MB　下载完成后可稍后重启", "下载更新");
                            break;
                        case UpdateCheckStatus.UpToDate:
                            ShowUpdate("版本更新", $"已是最新版本 v{result.CurrentVersion}", "检查更新");
                            break;
                        case UpdateCheckStatus.NoReleaseYet:
                            ShowUpdate("版本更新", "暂时没有已发布的版本", "检查更新");
                            break;
                        default:
                            ShowUpdate("检查未完成", result.ErrorDetail, "重试");
                            break;
                    }
                    return;
                }

                ShowDownloadProgress(0);
#pragma warning disable RS0030 // R9/R10: capture the WPF synchronization context for progress only. Verify the archive off-thread.
                var progress = new Progress<int>(value =>
                {
                    if (_updateOperation == op && !token.IsCancellationRequested && IsLoaded)
                        ShowDownloadProgress(value);
                });
                var downloaded = await Task.Run(() => LumeShotUpdateChecker.DownloadAsync(_available, progress, token), token);
#pragma warning restore RS0030
                if (token.IsCancellationRequested || !IsLoaded)
                {
                    downloaded.Dispose();
                    token.ThrowIfCancellationRequested();
                    return;
                }
                _readyUpdate = downloaded;
                ShowReadyUpdate();
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                if (!IsLoaded) return;
                if (_available == null) ShowUpdate("版本更新", "已取消检查", "检查更新");
                else ShowUpdate($"发现新版 v{_available.LatestVersion}", "已取消下载", "下载更新");
            }
            catch (Exception ex)
            {
                if (!IsLoaded) return;
                // HTTP exceptions can contain signed redirect URLs. Never log those URLs.
                Log.Warn("Update failed (" + ex.GetType().Name + ")");
                if (_available == null) ShowUpdate("检查未完成", "暂时无法连接，请稍后重试", "重试");
                else if (ex is InvalidDataException)
                {
                    _available = null;
                    ShowUpdate("更新包校验失败", "未安装，请重新检查版本", "重新检查");
                }
                else
                {
                    string detail = ex switch
                    {
                        NotSupportedException => "请使用完整的便携版或安装版",
                        UnauthorizedAccessException => "程序目录不可写，请检查权限",
                        IOException => "请检查磁盘空间和目录权限",
                        OperationCanceledException => "下载超时，请重试",
                        _ => "网络连接中断，请重试"
                    };
                    ShowUpdate("下载未完成", detail, "重新下载");
                }
            }
            finally
            {
                _updateOperation = null;
                CheckUpdateBtn.IsEnabled = true;
            }
        }

        private bool CanRestart()
        {
            if (!IsLoaded || _readyUpdate == null) return false;
            if (!CaptureWindow.IsAnyOpen && PinManager.ActiveCount == 0) return true;
            ShowUpdate($"v{_readyUpdate.Version} 已就绪", "请先结束截图，保存并关闭贴图", "重启更新");
            return false;
        }

        private async Task RestartForUpdateAsync()
        {
            if (!CanRestart()) return;
            _restarting = true;
            CheckUpdateBtn.IsEnabled = false;
            try
            {
                var shell = SimpleServiceProvider.Current.GetInstance<IGreenshotShell>() as GreenshotShell;
                if (shell == null) throw new InvalidOperationException();
                await shell.ExitForUpdateAsync(() =>
                {
                    if (!CanRestart()) return false;
                    SaveIniQuietly();
                    _readyUpdate.Start();
                    _readyUpdate = null;
                    ShowUpdate("正在更新", "即将重新启动 LumeShot…", "重启中…");
                    return true;
                });
            }
            catch (Exception ex)
            {
                Log.Warn("Cannot start LumeShot updater", ex);
                _readyUpdate?.Dispose();
                _readyUpdate = null;
                _available = null;
                if (IsLoaded) ShowUpdate("无法启动更新", "请检查程序目录权限，再重新检查", "重新检查");
            }
            finally
            {
                _restarting = false;
                CheckUpdateBtn.IsEnabled = true;
            }
        }
    }
}
