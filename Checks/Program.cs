using Fleet;
using System.Diagnostics;
using System.Text;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
if (args is ["day"])
{
    Lifetime.Day();
    return;
}
if (args is ["lifetime", var lifetimeServer])
{
    Lifetime.Boundaries();
    await Lifetime.RealTime(lifetimeServer);
    return;
}
if (args is ["compat", var compatServer, var clientDll])
{
    await Compatibility.Run(compatServer, clientDll);
    return;
}
if (args.Length == 0) { Lifetime.Boundaries(); Compatibility.HealthChecks(); }
if (args is ["proxy", var proxyServer])
{
    await ProxyChecks.Run(proxyServer);
    return;
}
if (args is ["local-tls-load"])
{
    await PublicCheck.LoadLocal();
    return;
}
if (args is ["public-check", var domain])
{
    await PublicCheck.Run(domain);
    return;
}
if (args is ["upgrade", var oldServer, var newServer])
{
    await Restart.Run(oldServer, newServer);
    return;
}
if (args is ["restart", var restartPath])
{
    await Restart.Run(restartPath);
    return;
}
if (args is ["guards", var guardsPath])
{
    await MultiRoom.Guards(guardsPath);
    return;
}
if (args is ["multi", var serverPath, var loadDuration, ..])
{
    await MultiRoom.Run(serverPath, int.Parse(loadDuration), args.ElementAtOrDefault(3));
    return;
}
if (args is ["member-check", var memberPath])
{
    // Exercise the shipped unified client, not the copy in the host library.
    var assembly = System.Reflection.Assembly.LoadFrom(Path.GetFullPath(memberPath));
    Check(assembly.GetType("Fleet.Server") == null && assembly.GetType("Fleet.Room") == null &&
          !assembly.GetReferencedAssemblies().Any(x => x.Name == "Core" || x.Name!.StartsWith("Microsoft.AspNetCore")),
          "member has no room server");
    var hostRoom = new Room();
    await using var endpoint = new Server(hostRoom);
    await endpoint.Start(0);
    hostRoom.Control("start");
    var type = assembly.GetType("Fleet.Client", true)!;
    var player = Activator.CreateInstance(type, "Guest", Room.Key())!;
    var invite = $"ws://127.0.0.1:{endpoint.Port}/fleet#{hostRoom.Invite}";
    var address = type.GetMethod("Address")!.Invoke(null, [invite]);
    using var timeout = new CancellationTokenSource(10000);
    var listening = (Task)type.GetMethod("Run")!.Invoke(player, [address, timeout.Token])!;
    try
    {
        var hit = Activator.CreateInstance(assembly.GetType("Fleet.Hit", true)!, Room.Utc(), 678);
        type.GetMethod("Add")!.Invoke(player, [hit]);
        long score = 0;
        while (score != 678 && !timeout.IsCancellationRequested)
        {
            await Task.Delay(100);
            var board = type.GetField("View")!.GetValue(player);
            if (board?.GetType().GetProperty("Rows")?.GetValue(board) is Array {Length: 1} rows)
            {
                var row = rows.GetValue(0)!;
                score = (long)row.GetType().GetProperty("Total")!.GetValue(row)!;
            }
        }
        Check(score == 678 && hostRoom.Snapshot().Rows.Single().Total == 678, "shipped member joins, sends damage and receives scoreboard");
    }
    finally { timeout.Cancel(); await listening; }
    return;
}
static void Check(bool ok, string what)
{
    if (!ok) throw new Exception(what);
    Console.WriteLine("PASS " + what);
}
if (args.FirstOrDefault() == "replay")
{
    var files = args.Length > 1 ? args.Skip(1) : new DirectoryInfo(Log.Folder).GetFiles("*.txt").OrderByDescending(x => x.LastWriteTimeUtc).Take(100).Select(x => x.FullName);
    long n = 0, d = 0, bad = 0, logs = 0, cyan = 0; var seconds = new Dictionary<long, long>();
    foreach (string f in files)
    {
        logs++;
        foreach (var line in File.ReadLines(f))
        {
            if (line.Contains("(combat) <color=0xff00ffff>")) cyan++;
            var h = Log.Parse(line, out bool u); if (u) bad++;
            if (h == null) continue;
            n++; d += h.Damage; seconds[h.Time] = seconds.GetValueOrDefault(h.Time) + h.Damage;
        }
    }
    Console.WriteLine($"files={logs} cyan={cyan} hits={n} damage={d} unknown={bad} activeSeconds={seconds.Count}");
    return;
}
if (args.FirstOrDefault() == "load")
{
    int count = int.Parse(args[1]), duration = int.Parse(args[2]);
    if (count < 2 || count > 256 || duration < 5) throw new ArgumentOutOfRangeException();
    var room = new Room();
    using var stop = new CancellationTokenSource();
    await using var server = new Server(room);
    await server.Start(0);
    var host = room.Join(room.Invite, "Host", Room.Key())!;
    var cs = Enumerable.Range(1, count - 1).Select(i => new Client($"P{i}", Room.Key())).ToArray();
    var uri = Client.Address($"ws://127.0.0.1:{server.Port}/fleet#{room.Invite}");
    var runs = cs.Select(c => c.Run(uri, stop.Token)).ToArray();
    for (int i = 0; i < 300 && !cs.All(c => c.View?.Rows.Length == count); i++) await Task.Delay(100);
    Check(cs.All(c => c.View?.Rows.Length == count), "connected " + count);
    room.Control("start");
    var sw = Stopwatch.StartNew(); var delays = new List<double>(); int offline = 0;
    var process = Process.GetCurrentProcess(); var cpu = process.TotalProcessorTime;
    var marks = new Queue<(long total, double ms)>();
    for (int i = 1; i <= duration; i++)
    {
        long ts = Room.Utc();
        room.Apply(host, host.Generation, new(1, i, [new(ts, 100)]));
        foreach (var c in cs) c.Add(new(ts, 100));
        marks.Enqueue((i * 100, sw.Elapsed.TotalMilliseconds));
        while (sw.Elapsed.TotalSeconds < i)
        {
            var v = cs[^1].View!.Rows.First(x => x.Name == "P1");
            while (marks.Count > 0 && v.Total >= marks.Peek().total) delays.Add(sw.Elapsed.TotalMilliseconds - marks.Dequeue().ms);
            await Task.Delay(40);
        }
        offline += cs.Count(c => !c.Connected);
        if (i % 30 == 0 || i == duration)
        {
            process.Refresh();
            Console.WriteLine($"{DateTime.UtcNow:O} t={i} bytes={server.Bytes} disconnectedSamples={offline} memMB={process.WorkingSet64 / 1048576} coreCPU={(process.TotalProcessorTime - cpu).TotalSeconds / sw.Elapsed.TotalSeconds:F2} p95ms={delays.Order().ElementAtOrDefault((int)(delays.Count * .95)):F0}");
        }
    }
    await Task.Delay(3500);
    bool passed = cs.All(c => c.View!.Rows.Length == count && c.View!.Rows.All(x => x.Total == duration * 100L));
    stop.Cancel(); await Task.WhenAll(runs);
    Check(passed, "all views match " + duration * 100L + " per player");
    return;
}
if (args is ["repair-scan"])
{
    int events = 0, incoming = 0, skipped = 0;
    long hp = 0;
    foreach (var f in Directory.EnumerateFiles(Log.Folder, "*.txt"))
    {
        var pilot = Log.Name(f);
        using var rd = new StreamReader(Log.Open(f));
        while (rd.ReadLine() is string line)
        {
            if (!line.Contains("(combat)") || !(line.Contains("远程") || line.Contains("remote", StringComparison.OrdinalIgnoreCase))) continue;
            var hit = Log.Parse(line, out _, pilot);
            if (hit?.Repair > 0) { events++; hp += hit.Repair; }
            else if (line.Contains("维修量由") || line.Contains("回充增量由")) incoming++;
            else if (line.Contains("维修量至") || line.Contains("回充增量至")) skipped++;
        }
    }
    Console.WriteLine($"Ships {events} HP {hp} received excluded {incoming} other excluded {skipped}");
    return;
}
var path = Path.Combine(AppContext.BaseDirectory, "samples.txt");
var samples = File.ReadAllLines(path);
var hits = samples.Select(x => Log.Parse(x, out _)).OfType<Hit>().ToArray();
Check(hits.Length == 4 && hits.Sum(x => x.Damage) == 2774, "zh/en output, identical hits, reject incoming + capacitor + miss");
Hit? RepairLine(string message) => Log.Parse("[ 2026.01.01 10:00:02 ] (combat) " + message, out _, "Me");
Check(RepairLine("<color=0xffccff66><b>312</b>远程装甲维修量至 Amy - 送葬者级海军型* [ABC] - 维修器") is { Damage:0, Repair:312 }
    && RepairLine("1,222 remote armor repaired to Amy - Guardian [ABC] - Remote Armor Repairer II")?.Repair == 1222
    && RepairLine("432 remote shield boosted to Amy (Scimitar) - Remote Shield Booster")?.Repair == 432
    && RepairLine("32远程结构维修量至 Amy - 勒沙克级* - 维修器")?.Repair == 32, "outbound ship repair, zh/en");
foreach (var skip in new[] { "52远程装甲维修量由 Bob - 执事级 - 维修器", "123 remote armor repaired from Alice - Guardian - rep",
    "85远程护盾回充增量至 Me - 巴盖斯级 - 增量器", "23远程护盾回充增量至 A - 安塞波跳跃桥接* - 远程护盾",
    "0远程装甲维修量至 Amy - 勒沙克级 - 维修器", "52远程电容传输至 A - 勒沙克级 - 能量",
    "123 remote shield boosted to Guardian - Astrahus - booster", "12远程装甲维修量至 A - 武士 II - 维修器" })
    Check(RepairLine(skip) == null, "non-ship, incoming, self, zero or capacitor ignored");
{
    long t = 100;
    var rr = new Room(() => t);
    var pilot = rr.Join(rr.Invite, "Medic", Room.Key())!;
    rr.Control("start");
    rr.Apply(pilot, 1, new(1,1,[new(t,30) { Repair = 300 }]));
    var full = rr.Snapshot();
    rr.Join(rr.Invite, "Next", Room.Key());
    var plus = rr.Snapshot();
    var delta = Frames.Pack(plus,full);
    Check(delta.Length < Frames.Pack(plus,null).Length && Frames.Unpack(delta,full).Rows.SequenceEqual(plus.Rows), "append-only roster delta");
    Check(full.Rows[0].RecentRepairs == 300 && full.Rows[0].Live == 1, "independent healing and damage");
    t += 30;
    Check(rr.Snapshot().Rows[0] is { RecentRepairs:0, Repairs:300 }, "RPS window expires");
    rr.Apply(pilot,1,new(1,2,[new(t,0) {Repair=57}]));
    rr.Control("pause");
    rr.Apply(pilot,1,new(1,3,[new(t,0) {Repair=300}]));
    t++; rr.Control("resume");
    Check(rr.Snapshot().Rows[0] is { RecentRepairs:0, Repairs:300 }, "pause excludes boundary and paused healing");
    rr.Control("reset");
    Check(rr.Snapshot().Rows[0].Repairs == 0, "reset clears healing");
}
long time = 100;
var r = new Room(() => time);
var m = r.Join(r.Invite, "A", Room.Key())!;
Check(r.Join("bad", "B", Room.Key()) == null && r.Join(r.Invite, "A", Room.Key()) == null, "auth + duplicate");
r.Control("start"); r.Apply(m, 1, new(1, 1, [new(100, 540000)]));
time = 400; r.Control("pause");
time = 520; r.Control("resume");
r.Apply(m, 1, new(1, 2, [new(420, 60000), new(520, 30000)]));
r.Apply(m, 1, new(1, 2, [new(520, 30000)]));
time = 549; var b = r.Snapshot();
Check(b.Rows[0].Live == 1000 && b.Rows[0].Total == 570000 && b.Seconds == 329, "pause+resume+dedupe");
time = 550; var b2 = r.Snapshot();
Check(b2.Rows[0].Live == 0 && b2.Seconds == 330, "30s eviction");
foreach (var invalid in new[] { b with { State = (Phase)255 }, b with { Seconds = -1 },
    b with { Rows = [new("Bad", 1, 2, true)] }, b with { Rows = [new("Bad", 0, 0, true, -1)] } })
{
    try { Frames.Unpack(Frames.Pack(invalid, null), null); throw new Exception("Invalid frame accepted"); }
    catch (InvalidDataException) { }
}
Check(true, "invalid board states and totals rejected");
var bb = Frames.Unpack(Frames.Pack(b, null), null);
Check(Frames.Unpack(Frames.Pack(b2, b), bb).Rows.SequenceEqual(b2.Rows), "binary snapshot + delta");
r.Control("end"); r.Control("reset"); r.Control("start");
Check(r.Apply(m, 1, new(1, 3, [new(550, 777)])) < 0 && r.Snapshot().Rows[0].Total == 0, "reset isolation");
var edge = new Room(() => time);
var a = edge.Join(edge.Invite, "A", Room.Key())!;
edge.Control("start"); time += 10;
edge.Apply(a, 1, new(1, 1, [new(time - 1, 420), new(time, 700)]));
edge.Control("pause"); time += 8;
edge.Apply(a, 1, new(1, 2, [new(time - 12, 80), new(time - 1, 500)]));
edge.Control("resume");
Check(edge.Snapshot().Rows[0].Total == 500 && edge.Snapshot().Rows[0].Recent == 0, "late hits, pause boundary, resume reset");
var old = edge.Invite; edge.Rotate();
Check(edge.Join(old, "B", Room.Key()) == null, "invitation revocation");
var hour = new Room(() => time); var fleet = Enumerable.Range(0, 256).Select(i => hour.Join(hour.Invite, "p" + i, Room.Key())!).ToArray();
Check(hour.Join(hour.Invite, "overflow", Room.Key()) == null, "capacity");
hour.Control("start");
Board? baseline = null;
for (int sec = 1; sec <= 3600; sec++)
{
    time++;
    foreach (var p in fleet) hour.Apply(p, 1, new(1, sec, [new(time, 123) { Repair = 21 }]));
    var frame = hour.Snapshot();
    baseline = Frames.Unpack(Frames.Pack(frame, baseline), baseline);
}
Check(baseline!.Rows.All(x => x.Total == 442800 && x.Recent == 3690 && x.Repairs == 75600 && x.RecentRepairs == 630), "accelerated 256 x 3600 ticks");
using var ct = new CancellationTokenSource();
string folder = Directory.CreateTempSubdirectory().FullName;
string file = Path.Combine(folder, "a.txt");
File.WriteAllText(file, "收听者: Demo\n" + samples[0] + "\n");
var tail = new Tail(file, "Demo"); int amount = 0;
var task = tail.Run(x => Interlocked.Add(ref amount, x.Damage), ct.Token);
File.AppendAllText(file, samples[0][..31]); await Task.Delay(300);
File.AppendAllText(file, samples[0][31..] + "\n" + samples[0] + "\n"); await Task.Delay(450);
Check(amount == 2 * hits[0].Damage, "tail partial + skip history");
using (var locked = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
{
    for (int i = 0; i < 40 && !tail.WaitingForLog; i++) await Task.Delay(50);
    Check(tail.WaitingForLog, "temporary log lock detected");
}
File.AppendAllText(file, samples[0] + "\n");
for (int i = 0; i < 50 && amount != 3 * hits[0].Damage; i++) await Task.Delay(50);
Check(amount == 3 * hits[0].Damage, "resume after lock without replaying old damage");
ct.Cancel(); try { await task; } catch (OperationCanceledException) { }
File.Delete(file);
var rotation = new LogRotation();
var logA = Path.Combine(folder, "alpha.txt");
var logB = Path.Combine(folder, "bravo.txt");
await Task.Delay(100);
File.WriteAllText(logA, "Listener: Alpha\n");
File.WriteAllText(logB, "收听者: Bravo\n");
Check(rotation.Latest(folder, "", "Alpha", DateTime.MinValue)?.FullName == logA &&
      rotation.Latest(folder, "", "Bravo", DateTime.MinValue)?.FullName == logB,
      "shared directory separates characters");
File.Delete(logA); File.Delete(logB);
var history = new BattleHistory(folder);
var own = new HashSet<string> { "Bravo" };
var finished = new Board(1, Phase.Ended, 30, [new("Alpha", 1200, 0, true), new("Bravo", 600, 0, true)]);
history.Save(finished with { State = Phase.Ready }, own);
Check(!BattleHistory.Read(folder).Any(), "skip idle history");
var trends = new TrendSeries();
trends.Observe(finished with { State=Phase.Running, Rows=[new("Bravo",600,300,true,140,120)] },own);
trends.Observe(finished with { State=Phase.Paused },own);
history.Save(finished, own, trends);
Check(BattleHistory.Read(folder).Single().Trend is [{Fleet:300,Mine:300,Repairs:120,MyRepairs:120}], "DPS and RPS trend persisted through pause");
history.Save(finished with { Rows = [new("Bravo", 1450, 0, false), new("Alpha", 1200, 0, true)] }, own);
var battle = BattleHistory.Read(folder).Single();
Check(battle.Finished && battle.Scores.First() == new Score("Bravo", 1450, true), "late correction updates same battle");
history.Save(finished with { Round = 2, State = Phase.Running }, own);
new BattleHistory(folder).Save(finished, own);
File.WriteAllText(Path.Combine(folder, "broken.json"), "{");
Check(BattleHistory.Read(folder).Count() == 3 && BattleHistory.Read(folder).Count(x=>!x.Finished)==1,
    "round and session separation, snapshot and bad file handling");
foreach (var f in Directory.GetFiles(folder, "*.json")) File.Delete(f);
Directory.Delete(folder);
await using var srv = new Server(r);
await srv.Start(0);
Check(HostCheck.Normalize(" HTTPS://DPS.example.com/fleet/ ") == HostCheck.Preset &&
    HostCheck.Endpoint(HostCheck.Preset).AbsoluteUri == "wss://dps.example.com/fleet", "normalize host and WSS endpoint");
foreach (var input in new[] { "ws://host.name", "host.name:443", "x@y.com", "a..b", "127.0.0.1", "host.name/fleet#secret" })
{
    try { HostCheck.Normalize(input); throw new Exception("invalid host accepted"); }
    catch (FormatException) { }
}
Check(true,"reject invite, credentials, port and invalid domain");
var loop = HostCheck.Endpoint("", srv.Port);
var before = r.Snapshot().Rows;
Check((await HostCheck.Probe(loop, null, default)).Success, "handshake only");
Check((await HostCheck.Probe(loop, srv, default)).Success, "match local host");
Check(!(await HostCheck.Probe(loop, new Server(new Room()), default)).Success, "wrong room rejected");
Check(before.SequenceEqual(r.Snapshot().Rows), "probe does not add players or affect scores");
using var cancel = new CancellationTokenSource();
var cli = new Client("B", Room.Key());
var run = cli.Run(Client.Address($"ws://127.0.0.1:{srv.Port}/fleet#{r.Invite}"), cancel.Token);
cli.Add(new(550, 555)); await Task.Delay(2200);
Check(cli.View?.Rows.Last().Total == 555, "live websocket");
var runtimeMember = r.Join(r.Invite, "Test", Room.Key())!;
Check(runtimeMember != null, "member add");
await srv.DisposeAsync();
Check(!(await HostCheck.Probe(loop, null, default)).Success, "detect stopped room");
cli.Add(new(550, 345));
await using var replacement = new Server(r); await replacement.Start(srv.Port);
for (int i = 0; i < 100 && cli.View?.Rows.First(x => x.Name == "B").Total != 900; i++) {
    if(run.IsCompleted) await run;
    await Task.Delay(100);
}
Check(cli.View?.Rows.First(x => x.Name == "B").Total == 900, "reconnect after server interruption + queued hits");
cancel.Cancel(); await run;
Console.WriteLine("All tests passed.");
