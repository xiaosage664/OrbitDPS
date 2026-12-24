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
    Uri Endpoint => remote ?? new Uri($"http://127.0.0.1:{servicePort}/");
    string EditionName => remote != null ? "公网版" : demo ? "模拟" : "本机版";

    void ConfigurePublic(string host)
    {
        remote = Endpoints.Public(host);
        local = Path.Combine(local, "Public", remote.Host);
        Edition.Text = "公网版";
        Title = tray.Text = "Orbit · 公网版 · " + remote.Host;
        actions.Service.Text = "公网 · " + remote.Host + " · HTTPS / WSS";
        actions.Check.Visibility = Visibility.Visible;
        actions.Check.Click += async (_, _) =>
        {
            if (busy) return;
            actions.Check.IsEnabled = false;
            actions.Report.Visibility = Visibility.Visible;
            Height = Math.Max(Height, Math.Min(718, SystemParameters.WorkArea.Height));
            try
            {
                bool ok = await RoomSession.Diagnose(Endpoint, text =>
                {
                    actions.Details.Text = text;
                    if (!busy && clients.Count == 0) Lobby.ScrollToEnd();
                });
                if (!busy && clients.Count == 0) Status.Text = ok ? "连接正常 · 可创建或加入房间" : "检查未通过 · 详见上方结果";
            }
            finally { actions.Check.IsEnabled = true; }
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
            if (!commandBusy && !busy && Confirm("暂离后队员继续计分，请在 10 分钟内恢复房间。")) await Detach();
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
            send(new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Random.Shared.Next(350, 2400)));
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
                throw new InvalidOperationException("加入失败，请检查邀请是否已失效、角色重名或房间已满。");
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
