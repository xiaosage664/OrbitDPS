using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Fleet;
using Forms = System.Windows.Forms;

namespace App;

public partial class MainWindow : Window
{
    record Pilot(string Name, string File)
    {
        public string Date => DateTime.TryParseExact(FileName, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date) ? date.ToString("yyyy-MM-dd") : FileName;
        string FileName => System.IO.Path.GetFileNameWithoutExtension(File).Split('_')[0];
    }
    readonly Forms.NotifyIcon tray = new() { Icon = System.Drawing.SystemIcons.Application, Text = "OrbitDPS · 双击返回主界面", Visible = true };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitFleetDps");
    readonly Dictionary<string, string> ids = new();
    IntPtr handle;
    int sort;
    bool ascending;
    bool busy, simulate;
    double lobbyHeight;
    CancellationTokenSource? cts;
#if UNIFIED
    const string SettingsFile = "orbit-settings.txt";
    string SavedDomain => "";
    bool Hosting => owner != null;
#elif LOCAL_HOST
    Room? room;
    Server? server;
    string domain = "";
    readonly HostLobby hostLobby = new();
    readonly HostControls admin = new();
    readonly HostHealth health = new();
    bool Hosting => room != null;
    const string SettingsFile = "settings.txt";
    string SavedDomain => HostCheck.Normalize(hostLobby.Domain.Text);
#else
    bool Hosting => false;
    const string SettingsFile = "member-settings.txt";
    string SavedDomain => "";
#endif
    readonly Dictionary<string, Client> clients = new();
    readonly List<Tail> tails = new();
    readonly HashSet<string> mine = new(StringComparer.OrdinalIgnoreCase);
    bool onlyMine;
    BattleHistory? archive;
    readonly TrendSeries trends = new();
    readonly TrendPlot chart = new();
    void ToggleTrend(object sender, RoutedEventArgs e)
    {
        bool show = TrendHost.Visibility != Visibility.Visible;
        TrendHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TrendButton.Foreground = show ? Ice : Light;
        if (show)
        {
            chart.Set(trends.Points, repairs);
            Height = Math.Max(Height, Math.Min(630, SystemParameters.WorkArea.Height));
        }
    }
    string failure = "", historyError = "";
    string HistoryFolder => Path.Combine(local, "History");
    // A restarted server starts its frame counter over. Offline pilots can retain
    // higher frame numbers from the previous process.
    Board? CurrentView() => clients.Values.Where(c => c.Connected).Select(c => c.View)
        .OfType<Board>().MaxBy(b => b.Version) ?? last;
    void Archive(Board? b)
    {
        if (archive == null || AutoSave.IsChecked != true || b == null) return;
        try { archive.Save(b, mine, trends); historyError = ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { historyError = "战绩写入失败，请检查目录权限"; }
    }
    void SaveCurrent()
    {
#if LOCAL_HOST
        if (room != null) { Archive(room.Snapshot()); return; }
#endif
        Archive(CurrentView() ?? last);
    }
    Board? last;
    void SaveWindowSettings()
    {
        try
        {
            Directory.CreateDirectory(local);
            File.WriteAllLines(Path.Combine(local, SettingsFile), [SavedDomain, BackgroundLevel.Value.ToString(), (AutoSave.IsChecked == true).ToString()]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "无法保存窗口设置，请检查目录权限。";
        }
    }

    void LoadWindowSettings()
    {
        BackgroundLevel.Value = 1;
        AutoSave.IsChecked = true;
        try
        {
            string[] lines = File.ReadAllLines(Path.Combine(local, SettingsFile));
#if LOCAL_HOST
            hostLobby.Domain.Text = HostCheck.Normalize(lines[0]);
#endif
            if (double.TryParse(lines[1], out double level) && double.IsFinite(level))
                BackgroundLevel.Value = Math.Clamp(level, 0.35, 1);
            // v0.7.2 and earlier stored the save flag in the fourth line.
            AutoSave.IsChecked = lines.Length < 3 || lines[lines.Length >= 4 ? 3 : 2] != "False";
        }
        catch { }
        LoadCompactPreferences();
    }

    public MainWindow()
    {
        InitializeComponent();
        SetupBackground();
        TrendHost.Content = chart;
#if UNIFIED
        if (Environment.ProcessPath is string exe)
        {
            try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(exe) ?? tray.Icon; }
            catch (Exception ex) when (ex is ArgumentException or IOException or System.ComponentModel.Win32Exception) { }
        }
        SetupUnified();
#elif MEMBER
        Edition.Text = "队员版";
        Height = 470;
#else
        Edition.Text = "房主版";
        Height = 590;
        HostSlot.Content = hostLobby;
        hostLobby.Domain.Text = HostCheck.Preset;
        hostLobby.Create.Click += Host;
        admin.Go.Click += GoClick;
        admin.Finish.Click += EndClick;
        admin.Reset.Click += ResetClick;
        admin.Copy.Click += CopyClick;
        admin.Rotate.Click += RotateClick;
        health.Recheck.Click += CheckClick;
#endif
        Title += " · " + Edition.Text;
        tray.Text = Title + " · 双击返回主界面";
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => { WindowState = WindowState.Normal; SetCompact(false); Show(); Activate(); });
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(Proc);
            LoadWindowSettings();
        };
        Loaded += (_, _) => Refresh(this, new());
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control && Panel.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                if (!e.IsRepeat) SetCompact(!compact);
            }
        };
        timer.Tick += (_, _) => Tick(); timer.Start();
        Closing += (_, e) =>
        {
#if UNIFIED
            if (!CanCloseUnified()) { e.Cancel = true; return; }
#else
            if (Hosting && !Confirm("关闭程序将断开所有队员。继续关闭？")) { e.Cancel = true; return; }
#endif
            if (compact) SaveCompactPreferences(true);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    SaveCurrent();
                    SaveWindowSettings();
                }
                catch { }
            }
            timer.Stop(); tray.Dispose(); cts?.Cancel();
        };
    }
    IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool used)
    {
        if (msg == 0x84 && compact && Mini.IsVisible && WindowState == WindowState.Normal)
        {
            long coords = l.ToInt64();
            var p = Mini.PointFromScreen(new Point((short)coords, (short)(coords >> 16)));
            int hit = ResizeHit(p, Mini.ActualWidth, Mini.ActualHeight);
            if (hit != 0)
            {
                used = true;
                return new IntPtr(hit);
            }
        }
        if (msg == 0x0232 && compact) SaveCompactPreferences(true); // WM_EXITSIZEMOVE
        return IntPtr.Zero;
    }
    void Drag(object s, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    void PinClick(object s, RoutedEventArgs e) { Topmost = !Topmost; ((Button)s).Content = Topmost ? "置顶 ✓" : "置顶"; }
    void SettingsClick(object s, RoutedEventArgs e) => Settings.Visibility = Settings.IsVisible ? Visibility.Collapsed : Visibility.Visible;
    void MinimizeClick(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void ExitClick(object s, RoutedEventArgs e) => Close();
    bool Confirm(string msg) => MessageBox.Show(this, msg, "Orbit", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Picked != null) Picked.Text = $"已选 {Pilots.SelectedItems.Count} 个角色";
    }
    void Refresh(object s, RoutedEventArgs e)
    {
#if UNIFIED
        if (demo) { LoadDemo(); return; }
#endif
        var keep = Pilots.SelectedItems.Cast<Pilot>().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Pilots.Items.Clear();
        try
        {
            foreach (var p in Log.Recent(Log.Folder)) Pilots.Items.Add(new Pilot(p.name, p.file));
            foreach (Pilot item in Pilots.Items)
                if (keep.Contains(item.Name)) Pilots.SelectedItems.Add(item);
            if (keep.Count == 0 && Pilots.Items.Count > 0) Pilots.SelectedIndex = 0;
            Status.Text = Pilots.Items.Count == 0 ? "未识别角色，请手动选择战斗日志。" : "仅同步参战角色及伤害、维修统计 · 战绩保存在本机";
        }
        catch { Status.Text = "未找到默认日志目录，请手动选择文件。"; }
    }
    void Pick(object s, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "EVE 战斗日志|*.txt" };
        if (d.ShowDialog() != true) return;
        try
        {
            foreach (var file in d.FileNames.OrderBy(File.GetLastWriteTimeUtc))
            {
                var name = Log.Name(file);
                if (name == "") throw new Exception("日志头未找到角色名");
                var old = Pilots.Items.Cast<Pilot>().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (old != null) Pilots.Items.Remove(old);
                var item = new Pilot(name, file);
                Pilots.Items.Insert(0, item);
                Pilots.SelectedItems.Add(item);
            }
            Pilots.ScrollIntoView(Pilots.Items[0]);
            Status.Text = "同名角色只使用一份日志，请核对勾选项。";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void ShowBoard()
    {
        lobbyHeight = Height;
        Height = Math.Max(Hosting ? 690 : 640, Height);
        onlyMine = false; Filter.Content = "只看本机";
#if UNIFIED
        UpdateRole();
        admin.IsEnabled = false;
#elif LOCAL_HOST
        HealthSlot.Content = Hosting ? health : null;
        ControlSlot.Content = Hosting ? admin : null;
#endif
        fullMotion.Clear(); miniMotion.Clear();
        trends.Clear();
        last = null; Lobby.Visibility = Visibility.Collapsed; Panel.Visibility = Visibility.Visible;
        Scroll.ScrollToTop();
        if (resumeCompact) SetCompact(true);
    }
    async void Join(object s, RoutedEventArgs e) => await Enter(false);
#if LOCAL_HOST
    async void CheckClick(object s, RoutedEventArgs e) => await CheckRoom();
    async Task CheckRoom()
    {
        if (server is not { } current || cts == null) return;
        var token = cts.Token;
        health.Recheck.IsEnabled = false;
        health.Report.Foreground = Dim;
        health.Report.Text = "检查本机房间…";
        var result = await HostCheck.Probe(HostCheck.Endpoint("", current.Port), current, token);
        if (current != server) return;
        if (result.Success && domain != "")
        {
            health.Report.Text = "本机正常 · 正在核对公网入口…";
            result = await HostCheck.Probe(HostCheck.Endpoint(domain), current, token);
            if (current != server) return;
        }
        health.Report.Foreground = result.Success ? Ice : Brushes.Orange;
        health.Report.Text = $"{DateTime.Now:HH:mm:ss}  {result.Message}";
        health.Recheck.IsEnabled = true;
    }
    async void Host(object s, RoutedEventArgs e) => await Enter(true);
    long renderedAt;
    async Task Simulate(Action<Hit> emit, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(1000, ct);
            emit(new(Room.Utc(), Random.Shared.Next(350, 2400)));
        }
    }
#endif
    async Task Enter(bool host, bool sim = false, int port = 18765)
    {
        if (busy) return;
        var selected = Pilots.SelectedItems.Cast<Pilot>().DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
#if UNIFIED
        if (publicRoot != null && !ApplyHost()) return;
        sim = demo;
#elif MEMBER
        if (host || sim) throw new InvalidOperationException("队员版仅支持加入房间");
#else
        if (sim && !host && !Link.Text.Trim().StartsWith($"ws://127.0.0.1:{port}/fleet#")) { Status.Text = "模拟队员只允许使用本机邀请"; return; }
        if (sim) selected = [new Pilot("SIM-" + Guid.NewGuid().ToString("N")[..6], "")];
#endif
        if (selected.Length is 0 or > 256) { Status.Text = "请选择 1 至 256 个参战角色"; return; }
        busy = true; Lobby.IsEnabled = false;
        try
        {
            failure = historyError = ""; simulate = sim;
            mine.Clear();
            foreach (var pilot in selected)
            {
                if (!sim && !string.Equals(Log.Name(pilot.File), pilot.Name, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("日志已变更，请刷新后重新选择。");
                mine.Add(pilot.Name);
            }
            archive = sim ? null : new BattleHistory(HistoryFolder);
            cts = new();
#if LOCAL_HOST
            if (host)
            {
                renderedAt = 0;
                domain = sim ? "" : HostCheck.Normalize(hostLobby.Domain.Text);
                if (!sim) hostLobby.Domain.Text = domain;
                room = new(); server = new(room);
                await server.Start(port);
            }
#endif
#if UNIFIED
            var uri = await PrepareRoom(host);
#else
            var uri = host ? null : Client.Address(Link.Text);
#endif
            var rotation = new LogRotation();
            foreach (var p in selected)
            {
                Action<Hit> send;
#if LOCAL_HOST
                if (room is { } activeRoom)
                {
                    var member = activeRoom.Join(activeRoom.Invite, p.Name, Room.Key()) ?? throw new FormatException($"角色无法入房 · {p.Name}");
                    int current = 0; long seq = 0;
                    send = h =>
                    {
                        var round = activeRoom.Round;
                        if (current != round) { current = round; seq = 0; }
                        activeRoom.Apply(member, member.Generation, new(round, ++seq, [h]));
                    };
                }
                else
#endif
                {
                    string key = uri!.Host + "|" + p.Name;
                    if (!ids.TryGetValue(key, out var id)) ids[key] = id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
                    var client = new Client(p.Name, id);
                    clients.Add(p.Name, client);
#if UNIFIED
                    client.Agent = agent;
                    Observe(client.RunWithInvite(() => owner?.InviteUri ?? uri, cts.Token), cts.Token, p.Name);
#else
                    Observe(client.Run(uri, cts.Token), cts.Token, p.Name);
#endif
                    send = client.Add;
                }
#if LOCAL_HOST || UNIFIED
                if (sim) { Observe(Simulate(send, cts.Token), cts.Token, p.Name); continue; }
#endif
                var tail = new Tail(p.File, p.Name, rotation);
                tails.Add(tail);
                Observe(tail.Run(send, cts.Token), cts.Token, p.Name);
            }
#if UNIFIED
            await WaitForAdmission();
            if (Hosting) Backup();
            Link.Clear();
#endif
            ShowBoard();
#if UNIFIED
            if (CurrentView() is { } initial) Render(initial);
#else
            Tick();
#endif
#if LOCAL_HOST
            if (host) _ = CheckRoom();
#endif
        }
        catch (Exception ex)
        {
#if UNIFIED
            if (ex is RoomSession.Revoked && restoring != null) DeleteRecord(restoring.Id);
#endif
            await Clear();
            Status.Text = ex is IOException ? "端口占用或日志无法打开，请检查。" : ex.Message;
        }
        finally { busy = false; Lobby.IsEnabled = true; }
    }
    async void Observe(Task task, CancellationToken token, string name)
    {
        try { await task; } catch (Exception e) { if (!token.IsCancellationRequested) failure = name + " · 采集或连接异常 · " + e.GetType().Name + "，请重新入房"; }
    }
    async Task Clear()
    {
        SetCompact(false);
        SaveCurrent(); archive = null;
        cts?.Cancel(); clients.Clear(); tails.Clear(); last = null;
#if UNIFIED
        await ReleaseOwner();
        Edition.Text = EditionName;
        ControlSlot.Content = HealthSlot.Content = null;
        RefreshRecovery();
#elif LOCAL_HOST
        room = null;
        if (server is { } srv) { server = null; await srv.DisposeAsync(); }
#else
        await Task.CompletedTask;
#endif
        if (lobbyHeight > 0) Height = lobbyHeight;
        Rows.Children.Clear(); Self.Content = null; Total.Text = Personal.Text = Summary.Text = Clock.Text = State.Text = "";
        Panel.Visibility = Visibility.Collapsed; Lobby.Visibility = Visibility.Visible; Status.Text = historyError == "" ? "已离开房间" : historyError;
    }
    async void Leave(object s, RoutedEventArgs e)
    {
#if UNIFIED
        if (commandBusy) return;
#endif
        if (busy || Hosting && !Confirm("离开后所有队员将断开。确认离开？")) return;
        busy = true; await Clear(); busy = false;
    }
#if LOCAL_HOST
    void GoClick(object s, RoutedEventArgs e)
    {
        room?.Control(last?.State switch { Phase.Paused => "resume", Phase.Running => "pause", _ => "start" });
        if (room != null) Render(room.Snapshot());
    }
    void EndClick(object s, RoutedEventArgs e) { if (Confirm("结束本场并保留最终榜？") && room?.Control("end") == true) Render(room.Snapshot()); }
    void ResetClick(object s, RoutedEventArgs e) { if (Confirm("清空本场统计并准备下一场？") && room != null) { SaveCurrent(); room.Control("reset"); Render(room.Snapshot()); } }
    void CopyClick(object s, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(HostCheck.Endpoint(domain).AbsoluteUri + "#" + room!.Invite);
            MessageBox.Show(this, domain == "" ? "已复制本机测试邀请，外网不可用。" : "邀请已复制。请仅发给可信队员。", "Orbit");
        }
        catch { MessageBox.Show(this, "复制失败，请重试。"); }
    }
    void RotateClick(object s, RoutedEventArgs e) { if (Confirm("旧邀请将失效。已在线队员重连需使用新邀请。")) { room?.Rotate(); CopyClick(s, e); } }
#endif
    bool repairs;
    string Metric => repairs ? "RPS" : "DPS";
    string AmountLabel => repairs ? "累计维修" : "累计伤害";
    void MetricClick(object sender, RoutedEventArgs e)
    {
        repairs = sender == MiniMetric ? !repairs : sender == RepairTab;
        fullMotion.Clear(); miniMotion.Clear();
        Scroll.ScrollToTop(); MiniScroll.ScrollToTop();
        SetPinned(pinMine);
        if (last != null) Render(last);
        e.Handled = true;
    }
    string SortLabel(int column, string label) =>
        column == sort ? label + (ascending ? " ↑" : " ↓") : label;

    void Sort(object sender, RoutedEventArgs e)
    {
        int column = int.Parse((string)((Button)e.Source).Tag);
        ascending = sort == column && !ascending;
        sort = column;
        if (last != null) Render(last);
        else if (compact) RenderCompact(null, []);
        Scroll.ScrollToTop();
        MiniScroll.ScrollToTop();
    }
    void FilterClick(object s, RoutedEventArgs e)
    {
        onlyMine = !onlyMine;
        Filter.Content = onlyMine ? "显示全队" : "只看本机";
        if (last != null) Render(last);
        Scroll.ScrollToTop();
    }
    void Tick()
    {
#if UNIFIED
        if (busy) return;
        if (clients.Count > 0 && !commandBusy) SyncRole();
        if (!commandBusy && clients.Count > 0 && clients.Values.All(c => c.Rejected))
        {
            ReturnToLobby();
            return;
        }
#endif
        if (Hosting || clients.Count > 0)
        {
            var ms = clients.Values.Select(c => c.CurrentLatency).DefaultIfEmpty(-1).Max();
            MiniPing.Text = ms < 0 ? "— ms" : ms == 0 ? "<1 ms" : $"{ms} ms";
            Ping.Text = "网络延迟  " + MiniPing.Text;
            Ping.Foreground = MiniPing.Foreground = ms < 0 ? Dim : ms < 150 ? Brush("#7ADDC0") : ms < 350 ? Brush("#F8CB84") : Brush("#FFA199");
            var issue = clients.FirstOrDefault(p => p.Value.Status != "已连接");
            string connection = $"已连接 {clients.Values.Count(c => c.Connected)}/{clients.Count}";
            if (issue.Value != null) connection += $" · {issue.Key} · {issue.Value.Status}";
#if UNIFIED
            connection = (Hosting ? "房主 · " + owner!.Id[..8].ToUpperInvariant() : "队员") + " · " + connection;
            if (DateTime.UtcNow < noticeUntil) connection = notice;
#elif LOCAL_HOST
            if (Hosting) connection = domain == "" ? "房主 · 本机测试" : "房主 · " + domain;
#endif
            if (tails.Any(t => t.WaitingForLog)) connection += " · 日志暂时不可读，重试中";
            var unknown = tails.Sum(t => t.Unknown);
            Status.Text = failure != "" ? failure : historyError != "" ? historyError :
                connection + (simulate ? " · 模拟数据" : "") + (unknown > 0 ? $" · 未识别 {unknown} 条" : "");
        }
#if LOCAL_HOST
        if (room != null && Room.Utc() != renderedAt) { renderedAt = Room.Utc(); Render(room.Snapshot()); }
#endif
        if (CurrentView() is { } v && v != last) Render(v);
    }
    static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b;
    }
    static readonly Brush Ice = Brush("#8FC5FF"), Dim = Brush("#94A8BF"), Light = Brush("#E8EFF9"), Accent = Brush("#233D61"), Band = Brush("#162032");
    void Render(Board b)
    {
        if (last != null && last.Round != b.Round) Archive(last);
        if (b.State == Phase.Ended && last?.State != Phase.Ended && sort == 0) (sort, ascending) = (2, false);
        if (b.State == Phase.Ready && last?.Round != b.Round) (sort, ascending) = (0, false);
        trends.Observe(b, mine);
        if (TrendHost.Visibility == Visibility.Visible && !compact) chart.Set(trends.Points, repairs);
        last = b;
        if (b.State == Phase.Ended) Archive(b);
        // Keep last and the archive in the original dual-metric format.
        if (repairs) b = b with { Rows = b.Rows.Select(x => x with { Total = x.Repairs, Recent = x.RecentRepairs }).ToArray() };
        var tint = repairs ? Brush("#74E2C0") : Ice;
        DamageTab.Background = repairs ? Band : Accent;
        DamageTab.Foreground = repairs ? Dim : Ice;
        RepairTab.Background = repairs ? Brush("#16423E") : Band;
        RepairTab.Foreground = repairs ? tint : Dim;
        FleetMetric.Text = $"舰队 {Metric} · 30 秒";
        MiniMetricLabel.Text = $"舰队 {Metric} ⇄";
        Total.Foreground = MiniTotal.Foreground = MiniMetricLabel.Foreground = tint;
        // Average uses the same elapsed time for every pilot, so it shares the total key.
        long Score(Row row) => sort == 0 ? row.Recent : row.Total;
        var sorted = (ascending ? b.Rows.OrderBy(Score) : b.Rows.OrderByDescending(Score))
            .ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        if (compact)
        {
            RenderCompact(b, sorted);
            return;
        }
        Total.Text = b.Rows.Sum(x => x.Live).ToString("N0");
        var own = sorted.Where(x => mine.Contains(x.Name)).ToArray();
        Personal.Text = own.Sum(x => x.Live).ToString("N0");
        PersonalLabel.Text = $"本机 {Metric} · {own.Length} 角色";
        long damage = sorted.Sum(x => x.Total) + (repairs ? b.RetiredRepairs : b.RetiredDamage);
        Summary.Text = $"第 {b.Round} 场    累计 {damage:N0}    本机贡献 {(damage == 0 ? 0 : own.Sum(x => x.Total) / (double)damage):P1}";
        State.Foreground = b.State == Phase.Running ? Ice : Dim;
        Clock.Text = TimeSpan.FromSeconds(b.Seconds).ToString(@"hh\:mm\:ss");
        State.Text = new[] { "准备中", "交战中", "已暂停", "已结束" }[(int)b.State] + $"  ·  {b.Rows.Count(x => x.Online)}/{b.Rows.Length} 在线";
#if UNIFIED
        admin.IsEnabled = Hosting && !commandBusy;
#endif
#if LOCAL_HOST || UNIFIED
        admin.Go.Content = b.State == Phase.Running ? "暂停" : b.State == Phase.Paused ? "继续" : "开始";
        admin.Go.IsEnabled = b.State != Phase.Ended; admin.Finish.IsEnabled = b.State is Phase.Running or Phase.Paused;
#endif
        Live.Content = SortLabel(0, "实时");
        Avg.Content = SortLabel(1, "平均");
        Sum.Content = SortLabel(2, AmountLabel);
        var headers = new[] { Live, Avg, Sum };
        for (int j = 0; j < headers.Length; j++)
        {
            headers[j].Foreground = j == sort ? Ice : Dim;
            headers[j].Background = j == sort ? Accent : Brushes.Transparent;
        }
        const double step = 34;
        fullMotion.Begin(step);
        int visible = 0;
        Self.Content = null;
        for (int i = 0; i < sorted.Length; i++)
        {
            var x = sorted[i]; bool localPilot = mine.Contains(x.Name);
            if (onlyMine && !localPilot) continue;
            if (visible == Rows.Children.Count) Rows.Children.Add(new Line());
            var row = (Line)Rows.Children[visible];
            row.Update(x, i + 1, b.Seconds, localPilot, sort + 2, RowFill(localPilot, i + 1));
            double y = visible * step - Scroll.VerticalOffset;
            fullMotion.Place(row, x.Name, visible, step, Panel.IsVisible && y >= -step && y < Scroll.ViewportHeight);
            visible++;
            if (!onlyMine && own.Length == 1 && localPilot && i >= 10)
            {
                var line = new Line(); line.Update(x, i + 1, b.Seconds, true, sort + 2, localRow); Self.Content = line;
            }
        }
        while (Rows.Children.Count > visible) Rows.Children.RemoveAt(Rows.Children.Count - 1);
    }
    static Border LocalMarker() => new() { Width = 3, Background = Ice, HorizontalAlignment = HorizontalAlignment.Left };
    static void StyleScore(TextBlock cell, int i, int active, bool mine, bool header = false)
    {
        bool highlight = i == active || (i == 1 && mine);
        cell.Foreground = highlight ? Ice : header || i == 0 ? Dim : Light;
        cell.FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Normal;
    }

    sealed class Line : Grid
    {
        public int Rank { get; private set; }
        readonly TextBlock[] cells = new TextBlock[5]; readonly Border marker = LocalMarker();
        public Line()
        {
            Height = 32; Margin = new Thickness(0, 1, 0, 1);
            foreach (int n in new[] { 34, 0, 85, 85, 98 }) ColumnDefinitions.Add(new() { Width = n == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(n) });
            Children.Add(marker);
            for (int i = 0; i < 5; i++)
            {
                var cell = cells[i] = i == 1 ? new PilotLabel(13) : new TextBlock();
                cell.VerticalAlignment = VerticalAlignment.Center;
                cell.Margin = new Thickness(4, 0, 6, 0);
                cell.TextTrimming = TextTrimming.CharacterEllipsis;
                cell.TextAlignment = i == 1 ? TextAlignment.Left : TextAlignment.Right;
                cell.FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
                SetColumn(cell, i); Children.Add(cell);
            }
        }
        public void Update(Row x, int rank, long seconds, bool mine, int active, Brush fill)
        {
            Rank = rank;
            marker.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
            Background = fill;
            ToolTip = x.Name + (x.Online ? "" : " · 离线");
            Opacity = x.Online ? 1 : 0.55;
            cells[0].Text = rank.ToString(); ((PilotLabel)cells[1]).ShowName((x.Online ? "" : "○ ") + x.Name, mine);
            cells[2].Text = x.Live.ToString("N0"); cells[3].Text = seconds > 0 ? x.Average(seconds).ToString("N0") : "—"; cells[4].Text = x.Total.ToString("N0");
            for (int i = 0; i < 5; i++) StyleScore(cells[i], i, active, mine);
        }
    }
}
