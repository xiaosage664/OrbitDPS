using System.Windows;
using System.Windows.Threading;

namespace App;

public partial class MainWindow
{
    ReleaseFeed feed = ReleaseFeed.Official;
    ClientRelease? available;
    readonly CancellationTokenSource updateLife = new();
    CancellationTokenSource? download;
    bool checking, starting;
    bool UpdateBlocked => busy || Hosting || commandBusy || closingRoom || clients.Count != 0 ||
        restoring != null || !actions.ServerEditor.IsEnabled;

    void ConfigureUpdates()
    {
        UpdatePanel.Visibility = Visibility.Visible;
        UpdateVersion.Text = $"OrbitDPS  v{ReleaseFeed.Current}";
        UpdateNote.Text = "通过 GitHub 检查正式版，仅手动安装。";
        var optOut = Path.Combine(publicRoot!, "disable-update-check");
        AutomaticUpdates.IsChecked = !File.Exists(optOut);
        AutomaticUpdates.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(publicRoot!);
                if (AutomaticUpdates.IsChecked == true) File.Delete(optOut);
                else File.WriteAllText(optOut, "");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AutomaticUpdates.IsChecked = !File.Exists(optOut);
                UpdateNote.Text = "无法保存自动检查设置，请检查目录权限。";
            }
        };
        NewVersion.Click += (_, _) => Settings.Visibility = Visibility.Visible;
        UpdateAction.Click += async (_, _) =>
        {
            if (download != null) { download.Cancel(); return; }
            if (available == null) await CheckRelease();
            else await InstallRelease(available);
        };

        var store = UpdateStore.Installed();
        ContentRendered += async (_, _) =>
        {
            await Task.Run(store.Maintain);
            if (store.RollbackVersion() is Version prior)
            {
                RollbackAction.Content = $"恢复 v{prior}";
                RollbackAction.Visibility = Visibility.Visible;
            }
        };
        RollbackAction.Click += (_, _) =>
        {
            if (UpdateBlocked || checking || download != null) { UpdateNote.Text = "请先离房并等待更新操作完成。"; return; }
            if (store.RollbackVersion() is not Version prior) { UpdateNote.Text = "没有可恢复的旧版本。"; return; }
            if (!Confirm($"恢复到 v{prior} 并关闭当前窗口？请从原入口重新启动。")) return;
            try { store.Rollback(prior); Close(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { UpdateNote.Text = "无法恢复，请关闭其他窗口，检查目录权限后重试。"; }
        };
        CleanUpdates.Click += async (_, _) =>
        {
            if (checking || download != null) { UpdateNote.Text = "更新操作完成后再清理。"; return; }
            CleanUpdates.IsEnabled = RollbackAction.IsEnabled = UpdateAction.IsEnabled = false;
            try
            {
                int count = await Task.Run(() => store.Cleanup());
                UpdateNote.Text = $"已清理 {count} 个旧版本，保留可回退版本和使用中的文件。";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { UpdateNote.Text = "缓存正在使用或没有权限，请稍后重试。"; }
            finally { CleanUpdates.IsEnabled = RollbackAction.IsEnabled = UpdateAction.IsEnabled = true; }
        };
        var interval = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        async void Auto(object? sender, EventArgs e)
        {
            if (AutomaticUpdates.IsChecked == true && available == null) await CheckRelease();
        }
        Loaded += (s, e) => { interval.Start(); Auto(s, e); };
        interval.Tick += Auto;
        Closed += (_, _) => { interval.Stop(); updateLife.Cancel(); };
    }

    async Task CheckRelease()
    {
        if (checking || download != null || updateLife.IsCancellationRequested) return;
        checking = true;
        UpdateAction.IsEnabled = false;
        UpdateNote.Text = "正在检查 GitHub 正式版…";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateLife.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            available = await feed.Latest(timeout.Token);
            if (available == null) UpdateNote.Text = "已是最新版本。";
            else
            {
                UpdateAction.Content = "一键更新";
                UpdateNote.Text = $"签名已验证 v{available.Version}  ·  {available.Size / 1048576d:F1} MB  ·  离房后可安装并重启。";
                NewVersion.ToolTip = $"发现 v{available.Version}，点击查看";
                NewVersion.Visibility = Visibility.Visible;
            }
        }
        catch (InvalidDataException e) { UpdateNote.Text = e.Message; }
        catch (Exception) { UpdateNote.Text = "无法检查更新，请稍后重试或检查 GitHub 连接。"; }
        finally { checking = false; UpdateAction.IsEnabled = true; }
    }

    async Task InstallRelease(ClientRelease release)
    {
        if (UpdateBlocked)
        {
            UpdateNote.Text = "请先离开房间或等待当前操作结束，再更新。";
            return;
        }
        busy = true;
        Lobby.IsEnabled = AutomaticUpdates.IsEnabled = false;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        download = limit;
        UpdateAction.Content = "取消";
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateNote.Text = $"正在连接 GitHub · v{release.Version}";
        var progress = new Progress<int>(percent =>
        {
            if (download != limit || starting) return;
            UpdateProgress.Value = Math.Min(percent, 100);
            UpdateNote.Text = percent > 100 ? "校验通过，正在解压…" : $"正在下载 v{release.Version}  ·  {percent}%";
        });
        bool success = false;
        try
        {
            await UpdateStore.Installed().Install(feed, release, progress, limit.Token, async exe =>
            {
                starting = true;
                UpdateAction.IsEnabled = false;
                UpdateNote.Text = "正在启动新版…";
                SaveWindowSettings();
                return await UpdateStore.Launch(exe);
            });
            success = true;
        }
        catch (OperationCanceledException) { UpdateNote.Text = "下载取消或超时，当前版本未变。"; }
        catch (InvalidDataException e) { UpdateNote.Text = e.Message + " 可重试。"; }
        catch (HttpRequestException) { UpdateNote.Text = "下载失败，请检查 GitHub 网络连接后重试。"; }
        catch (Exception) { UpdateNote.Text = "更新失败，请检查磁盘空间、写入权限和其他客户端。"; }
        finally
        {
            download = null;
            starting = busy = false;
            UpdateAction.Content = "重试更新";
            Lobby.IsEnabled = UpdateAction.IsEnabled = AutomaticUpdates.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
        }
        if (success) Close();
    }
}
