using System.Windows;
using System.Windows.Controls;
using Fleet;

namespace App;

public partial class RoomActions { public RoomActions() => InitializeComponent(); }
public partial class HostControls { public HostControls() => InitializeComponent(); }

public partial class MainWindow
{
    readonly RoomActions actions = new();
    readonly HostControls admin = new();
    RoomSession? owner;
    int servicePort = 18769;
    Uri? remote;
    string? publicRoot;
    Func<Uri, Action<string>, Task<bool>> diagnose = RoomSession.Diagnose;
    string DomainFile => Path.Combine(publicRoot!, "server-domain.txt");
    Uri Endpoint => remote ?? (publicRoot == null ? new Uri($"http://127.0.0.1:{servicePort}/")
        : throw new InvalidOperationException("请先填写服务器域名。"));
    string EditionName => publicRoot != null ? "公网版" : demo ? "模拟" : "本机版";

    static Uri ParseHost(string input)
    {
        var text = input.Trim();
        if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) text = text[8..];
        if (text.EndsWith('/')) text = text[..^1];
        if (text.Length == 0) throw new FormatException("请填写服务器域名。");
        return Endpoints.Public(text);
    }

    bool ApplyHost(bool initial = false)
    {
        if (publicRoot == null) return true;
        if (busy || Hosting || clients.Count != 0 || !actions.Check.IsEnabled) return false;
        Uri target;
        try { target = ParseHost(actions.Domain.Text); }
        catch (FormatException ex)
        {
            actions.Service.Text = ex.Message;
            actions.Domain.Focus();
            return false;
        }
        bool changed = remote != target;
        if (changed)
        {
            if (restoring != null) return false;
            if (remote != null) SaveWindowSettings();
            remote = target;
            local = Path.Combine(publicRoot, target.Host);
            agent = Token();
            ids.Clear();
            nextSync = 0;
            Title = "OrbitDPS · 公网版 · " + target.Host;
            tray.Text = Title.Length > 62 ? Title[..61] + "…" : Title;
            if (!initial)
            {
                compactSize = null;
                compactPosition = null;
                resumeCompact = false;
                SetPinned(false);
                LoadWindowSettings();
            }
        }
        actions.Domain.Text = target.Host;
        if (restoring == null) RefreshRecovery();
        actions.Service.Text = initial ? "可直接修改域名，按回车保存。" : "已应用 · " + target.Host;
        if (initial) return true;
        try
        {
            Directory.CreateDirectory(publicRoot);
            string temp = DomainFile + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, target.Host);
            File.Move(temp, DomainFile, true);
            actions.Service.Text = "已保存 · " + target.Host;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            actions.Service.Text = "仅本次生效，无法写入本机设置。";
        }
        return true;
    }

    void ConfigurePublic(string defaults)
    {
        publicRoot = Path.Combine(local, "Public");
        local = Path.Combine(publicRoot, "_unconfigured");
        ConfigureUpdates();
        Edition.Text = "公网版";
        Title = tray.Text = "OrbitDPS · 公网版";
        Height = Math.Min(670, SystemParameters.WorkArea.Height);
        actions.ServerEditor.Visibility = Visibility.Visible;
        string host = "";
        try
        {
            var legacy = Path.Combine(publicRoot, "server-domain-0.9.7.txt");
            var source = File.Exists(DomainFile) ? DomainFile : File.Exists(legacy) ? legacy : defaults;
            if (new FileInfo(source).Length <= 2048) host = File.ReadAllText(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { actions.Domain.Text = ParseHost(host).Host; }
        catch (FormatException) { actions.Domain.Text = ""; }
        ApplyHost(initial: true);
        actions.Domain.TextChanged += (_, _) =>
        {
            actions.Report.Visibility = Visibility.Collapsed;
            actions.Details.Text = "";
            actions.Service.Text = "按回车保存，检查连接或入房时也会自动保存。";
            actions.RestoreBar.Visibility = Visibility.Collapsed;
            actions.Saved.Items.Clear();
            Status.Text = "";
        };
        actions.Domain.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            ApplyHost();
        };
        actions.SaveHost.Click += (_, _) => ApplyHost();
        actions.Check.Click += async (_, _) =>
        {
            if (!ApplyHost()) return;
            actions.ServerEditor.IsEnabled = false;
            actions.Report.Visibility = Visibility.Visible;
            Height = Math.Max(Height, Math.Min(765, SystemParameters.WorkArea.Height));
            try
            {
                bool ok = await diagnose(Endpoint, text =>
                {
                    actions.Details.Text = text;
                    if (!busy && clients.Count == 0) Lobby.ScrollToEnd();
                });
                if (!busy && clients.Count == 0) Status.Text = ok ? "连接正常 · 可创建或加入房间" : "检查未通过 · 详见上方结果";
            }
            finally { actions.ServerEditor.IsEnabled = true; }
        };
    }
    bool demo, commandBusy, closingRoom;
    string demoName = "SIM-" + Guid.NewGuid().ToString("N")[..6];
    string notice = "";
    DateTime noticeUntil;
    Action<string> writeClipboard = Clipboard.SetText;

    void ConfigureDemo(string side)
    {
        demo = true;
        local = Path.Combine(local, "Demo", side);
        var area = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = side == "left" ? Math.Max(area.Left, area.Left + area.Width / 2 - Width - 8)
            : Math.Max(area.Left, Math.Min(area.Right - Width, area.Left + area.Width / 2 + 8));
        Top = area.Top + Math.Max(0, (area.Height - 690) / 2);
    }

    void SetupUnified()
    {
        Height = 590;
        Loaded += (_, _) => RefreshRecovery();
        actions.Recover.Click += async (_, _) => await Recover();
        manage.Detach.Click += async (_, _) =>
        {
            if (!commandBusy && !busy && Confirm("空房 5 分钟后解散，离线席位保留 5 分钟。仍有队员时请在房主失联 10 分钟内恢复。")) await Detach();
        };
        manage.Transfer.Click += async (_, _) => await Moderate("transfer");
        manage.RemovePilot.Click += async (_, _) => await Moderate("kick");
        Edition.Text = "本机版";
        HostSlot.Content = actions;
        actions.Create.Click += async (_, _) => await Enter(true);
        admin.Go.Click += async (_, _) => await Command(last?.State switch
        {
            Phase.Paused => "resume", Phase.Running => "pause", _ => "start"
        });
        admin.Finish.Click += async (_, _) =>
        {
            if (Confirm("结束本场并保留最终榜？")) await Command("end");
        };
        admin.Reset.Click += async (_, _) =>
        {
            if (Confirm("清空本场统计并准备下一场？")) await Command("reset");
        };
        admin.Copy.Click += (_, _) => CopyInvitation();
        admin.Rotate.Click += async (_, _) =>
        {
            if (Confirm("旧邀请将失效，队员断线后需要使用新邀请。") && await Command("rotate"))
                CopyInvitation();
        };
    }

    void LoadDemo()
    {
        Edition.Text = "模拟";
        PickButton.Visibility = RefreshButton.Visibility = Visibility.Collapsed;
        PilotHelp.Text = "模拟角色每秒产生一次伤害，开始计时后显示在榜单中。";
        Pilots.IsHitTestVisible = Pilots.Focusable = false;
        Pilots.Items.Clear();
        Pilots.Items.Add(new Pilot(demoName, "模拟角色"));
        Pilots.SelectedIndex = 0;
        Status.Text = "模拟联测 · 不读取游戏日志，不保存战绩。";
    }

    static async Task Simulate(Action<Hit> send, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
            send(new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Random.Shared.Next(350, 2400)) { Repair = Random.Shared.Next(140, 1400) });
    }

    async Task<Uri> PrepareRoom(bool host)
    {
        noticeUntil = default;
        Status.Text = host ? "正在创建房间…" : "正在验证邀请…";
        var invite = host ? null : RoomSession.ParseInvite(Link.Text, Endpoint);
        if (remote != null) await RoomSession.Check(Endpoint);
        if (invite != null) return invite;
        owner = restoring == null ? await RoomSession.Create(Endpoint, agent)
            : await RoomSession.Resume(Endpoint, restoring.Id, restoring.Key);
        return owner.InviteUri;
    }

    async Task WaitForAdmission()
    {
        long deadline = Environment.TickCount64 + (remote == null ? 6000 : 18000);
        while (clients.Values.Any(c => !c.Connected || c.View == null))
        {
            if (clients.Values.Any(c => c.Rejected))
                throw new InvalidOperationException("加入失败，请检查邀请和人数。重名角色的离线席位保留 5 分钟。");
            if (Environment.TickCount64 >= deadline)
            {
                var issue = clients.Values.Select(c => c.Status).FirstOrDefault(s => s.StartsWith("WSS "));
                throw new InvalidOperationException(issue?.Replace("正在重连", "请检查网关") ?? "入房超时，请返回大厅检查连接。");
            }
            await Task.Delay(50);
        }
    }

    void Notify(string text)
    {
        notice = text;
        noticeUntil = DateTime.UtcNow.AddSeconds(4);
        Status.Text = text;
    }

    void CopyInvitation()
    {
        if (owner == null) return;
        try
        {
            writeClipboard(owner.InviteUri.AbsoluteUri);
            Notify(remote == null ? "已复制邀请 · 仅限本机。" : "已复制邀请 · 请发给使用相同服务器的队员。");
        }
        catch (System.Runtime.InteropServices.ExternalException) { Notify("剪贴板正被占用，请重试。"); }
    }

    async Task<bool> Command(string action, string? target = null)
    {
        if (owner == null || commandBusy || busy || closingRoom) return false;
        commandBusy = true;
        admin.IsEnabled = false;
        try
        {
            if (action == "reset") SaveCurrent();
            await owner.Control(action, target);
            if (action == "transfer")
            {
                Forget();
                UpdateRole();
                Notify("已转让房主，你现在是队员。");
            }
            if (action == "kick") Notify("已移除该客户端并更换邀请，请重新复制邀请。");
            return true;
        }
        catch (InvalidOperationException e) { Notify(e.Message); return false; }
        finally { commandBusy = false; admin.IsEnabled = Hosting; }
    }

    async Task ReleaseOwner()
    {
        var session = owner;
        if (session == null) return;
        if (restoring != null) { owner = null; return; }
        try { await session.Control("close"); Forget(); }
        catch (InvalidOperationException) { historyError = "未能确认房间已解散，空房将由服务自动清理。"; }
        finally { owner = null; Unlock(); }
    }

    bool CanCloseUnified()
    {
        if (busy || commandBusy || closingRoom) return false;
        if (!Hosting) return true;
        if (Confirm("退出将解散本房间，其他房间不受影响。确认退出？")) CloseOwnedRoom();
        return false;
    }

    async void CloseOwnedRoom()
    {
        closingRoom = busy = true;
        IsEnabled = false;
        await Task.Yield();
        await ReleaseOwner();
        closingRoom = busy = false;
        Close();
    }

    async void ReturnToLobby()
    {
        busy = true;
        await Clear();
        Status.Text = "已断开 · 房间已解散或邀请已失效，请向房主索取最新邀请。";
        busy = false;
    }
}
