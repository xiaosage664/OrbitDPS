using System.Diagnostics;
using System.Net.Http.Json;
using Fleet;

static class MultiRoom
{
    record Ticket(string Id, string Owner, string Invite);
    record Info(string State, int Online, long Damage, string Invite, long ServerBytes);
    static void Assert(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
    static async Task Wait(Func<bool> done, string description, int timeout = 12)
    {
        var sw = Stopwatch.StartNew();
        while (!done() && sw.Elapsed.TotalSeconds < timeout) await Task.Delay(60);
        Assert(done(), description);
    }
    public static async Task Guards(string path)
    {
        long clock = 1000;
        var room = new Room(() => clock, guarded: true);
        var pilot = room.Join(room.Invite, "Test", Room.Key())!;
        room.Control("start");
        clock += 400;
        room.Apply(pilot, pilot.Generation, new(1, 1, [new(clock, 9000000), new(clock - 301, 111), new(clock + 3, 999)]));
        room.Apply(pilot, pilot.Generation, new(1, 2, [new(clock, 1000001), new(clock, 42)]));
        Assert(pilot.Total == 9000042, "reject old, future and excessive per-second damage across batches");

        using var service = Process.Start(new ProcessStartInfo(Path.GetFullPath(path), "--port 0 --owner-timeout 3")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            var ready = await service.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var endpoint = new Uri(ready!.Split(' ')[1]);
            using var api = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = endpoint };
            api.DefaultRequestHeaders.Add("X-Orbit", "1");
            api.DefaultRequestHeaders.Add("X-Orbit-Agent", Room.Key());
            async Task<Ticket?> Request(string route, int expected, string? key = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, route);
                if (key != null) request.Headers.Authorization = new("Bearer", key);
                using var response = await api.SendAsync(request);
                if ((int)response.StatusCode != expected) throw new IOException($"{route}: {response.StatusCode} expected {expected}");
                return route == "rooms" && expected == 200 ? await response.Content.ReadFromJsonAsync<Ticket>() : null;
            }
            var t = (await Request("rooms", 200))!;
            await Request("rooms", 409);
            string route = $"rooms/{t.Id}/status";
            for (int i = 0; i < 24; i++) await Request(route, 403, t.Invite);
            await Request(route, 429, t.Invite);
            for (int i = 0; i < 30; i++) await Request(route, 200, t.Owner);
            await Request(route, 429, t.Owner);
            await Request($"rooms/{t.Id}/close", 204, t.Owner);
            Assert(true, "one room per agent, invalid auth limit, control limit and emergency close");
            t = (await Request("rooms", 200))!;
            for (int i = 0; i < 9; i++) await Request("rooms", 409);
            await Request("rooms", 429);
            Assert(true, "creation rate limit");
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var c = new Client("Guest", Room.Key());
            var task = c.Run(Client.Address($"ws://127.0.0.1:{endpoint.Port}/fleet#{t.Invite}"), stop.Token);
            await Wait(() => c.Connected, "guest connected during recovery window");
            await Wait(() => c.Rejected, "expired owner closes room even with guest online");
            await task;
        }
        finally { if (!service.HasExited) { service.Kill(); await service.WaitForExitAsync(); } }
    }

    public static async Task Run(string path, int seconds, string? memberPath)
    {
        if (seconds is < 5 or > 3600) throw new ArgumentOutOfRangeException(nameof(seconds));
        var data = Directory.CreateTempSubdirectory("OrbitLoad-");
        var startInfo = new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        startInfo.RedirectStandardInput = true;
        foreach (var arg in new[] { "--port", "0", "--rooms", "2", "--idle-seconds", "4", "--data", data.FullName, "--stop-on-stdin" })
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["DOTNET_PROCESSOR_COUNT"] = "2";
        using var service = Process.Start(startInfo)!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 120));
        var runs = new List<Task>();
        try
        {
            var ready = await service.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (ready == null || !ready.StartsWith("ORBIT_READY http://127.0.0.1:")) throw new IOException("Server not ready: " + ready);
            var endpoint = new Uri(ready.Split(' ')[1]);
            using var api = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(8) };
            api.DefaultRequestHeaders.Add("X-Orbit", "1");
            async Task<T> Post<T>(string route, Ticket? ticket = null, int expected = 200)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, route);
                if (ticket != null) req.Headers.Authorization = new("Bearer", ticket.Owner);
                using var response = await api.SendAsync(req);
                if ((int)response.StatusCode != expected) throw new IOException($"Expected {expected}, got {response.StatusCode} on {route}");
                return expected == 200 ? (await response.Content.ReadFromJsonAsync<T>())! : default!;
            }
            Task<Info> Do(Ticket t, string action, int code = 200) => Post<Info>($"rooms/{t.Id}/{action}", t, code);
            Client Join(Ticket t, string name, string? id = null, CancellationToken? token = null)
            {
                var c = new Client(name, id ?? Room.Key());
                runs.Add(c.Run(Client.Address($"ws://127.0.0.1:{endpoint.Port}/fleet#{t.Invite}"), token ?? stop.Token));
                return c;
            }
            var health = await api.GetFromJsonAsync<System.Text.Json.JsonElement>("/healthz");
            Assert(health.GetProperty("version").GetString() == "1.0.0" &&
                health.GetProperty("serverVersion").GetString() == Endpoints.Version &&
                health.GetProperty("minWireVersion").GetInt32() == 2 && health.GetProperty("wireVersion").GetInt32() == 2 &&
                health.GetProperty("idleSeconds").GetInt32() == 4, "server health, v1.0.0 compatibility and idle timeout");
            Assert((await api.GetStringAsync("/")).Contains("创建房间"), "local control panel");
            Assert((await api.GetStringAsync("/monitor")).Contains("实时监控"), "local monitor");
            if (memberPath != null)
            {
                var ticket = await Post<Ticket>("rooms");
                await Do(ticket, "start");
                var assembly = System.Reflection.Assembly.LoadFrom(Path.GetFullPath(memberPath));
                var type = assembly.GetType("Fleet.Client", true)!;
                var guest = Activator.CreateInstance(type, "Old Guest", Room.Key())!;
                var address = type.GetMethod("Address")!.Invoke(null, [$"ws://127.0.0.1:{endpoint.Port}/fleet#{ticket.Invite}"]);
                runs.Add((Task)type.GetMethod("Run")!.Invoke(guest, [address, stop.Token])!);
                var hit = Activator.CreateInstance(assembly.GetType("Fleet.Hit", true)!, Room.Utc(), 678);
                type.GetMethod("Add")!.Invoke(guest, [hit]);
                await Wait(() =>
                {
                    var board = type.GetField("View")!.GetValue(guest);
                    if (board?.GetType().GetProperty("Rows")?.GetValue(board) is not Array { Length: 1 } rows) return false;
                    var row = rows.GetValue(0)!;
                    return (long)row.GetType().GetProperty("Total")!.GetValue(row)! == 678;
                }, "released client joins central server, sends and receives damage");
                await Do(ticket, "close", 204);
            }
            var a = await Post<Ticket>("rooms");
            var b = await Post<Ticket>("rooms");
            await Post<Ticket>("rooms", expected: 429);
            await Do(a with { Owner = b.Owner }, "start", 403);
            await Do(a with { Owner = a.Invite }, "start", 403);
            await Do(a, "pause", 409);
            Assert(a.Id != b.Id && a.Invite != b.Invite && a.Owner != a.Invite, "capacity, separate owner credentials, invalid transitions");
            string id = Room.Key();
            using var disconnect = new CancellationTokenSource();
            var x = Join(a, "Shared Pilot", id, disconnect.Token);
            var y = Join(b, "Shared Pilot", id);
            await Wait(() => x.Connected && y.Connected, "same name and client identity join two rooms");
            await Do(a, "start");
            await Do(b, "start");
            x.Add(new(Room.Utc(), 101)); y.Add(new(Room.Utc(), 302));
            await Wait(() => x.View?.Rows.Single().Total == 101 && y.View?.Rows.Single().Total == 302, "independent totals");
            await Task.Delay(1050);
            await Do(a, "pause");
            x.Add(new(Room.Utc(), 1000)); y.Add(new(Room.Utc(), 400));
            await Wait(() => x.View?.State == Phase.Paused && y.View?.Rows.Single().Total == 702, "pause A while B scores");
            await Task.Delay(1100);
            Assert((await Do(a, "resume")).Damage == 101, "paused hits excluded");
            var renewed = a with { Invite = (await Do(a, "rotate")).Invite };
            var denied = Join(a, "Stale");
            await Wait(() => denied.Status.StartsWith("拒绝") && x.Connected, "rotation rejects old invite, existing connection survives");
            disconnect.Cancel();
            await Wait(() => !x.Connected, "owner pilot disconnect");
            x = Join(renewed, "Shared Pilot", id);
            await Wait(() => x.View?.Rows.Single().Total == 101, "reconnect with new invite preserves total");
            await Do(a, "end");
            await Do(a, "reset");
            await Wait(() => x.View is { Round: 2, State: Phase.Ready } && x.View.Rows[0].Total == 0 &&
                y.View is { Round: 1, State: Phase.Running } && y.View.Rows[0].Total == 702, "reset isolated");
            await Do(a, "close", 204);
            await Wait(() => !x.Connected && y.Connected, "closing A leaves B online");
            var idle = await Post<Ticket>("rooms");
            await Task.Delay(8500);
            await Do(idle, "status", 403);
            Assert((await Do(b, "status")).Online == 1, "empty room expired while active room stayed online");
            await Do(b, "close", 204);
            await Wait(() => !y.Connected, "test rooms closed");

            a = await Post<Ticket>("rooms"); b = await Post<Ticket>("rooms");
            var rooms = new[] { a, b };
            var fleets = rooms.Select(t => Enumerable.Range(1, 256).Select(i => Join(t, "Pilot " + i)).ToArray()).ToArray();
            var all = fleets.SelectMany(group => group).ToArray();
            await Wait(() => all.All(c => c.Connected && c.View?.Rows.Length == 256), "2 x 256 WebSockets fully synchronized", 35);
            var extra = rooms.Select(t => Join(t, "Extra")).ToArray();
            await Wait(() => extra.All(c => c.Status.StartsWith("拒绝")), "257th pilot rejected in both rooms");
            using (var monitor = System.Text.Json.JsonDocument.Parse(await api.GetStringAsync("/monitor/data")))
            {
                var points = monitor.RootElement.GetProperty("history");
                Assert(points.GetArrayLength() > 0 && points[0].TryGetProperty("rss", out _)
                    && !monitor.RootElement.ToString().Contains(a.Invite), "aggregate metrics only");
            }
            await Do(a, "start");
            long baseline = (await Do(b, "start")).ServerBytes;
            var cpu = service.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            Assert(all.All(c=>c.SupportsHints && !c.PendingOwner), "all 512 clients negotiated role hints");
            var claimDue = all.Select(c=>(long)Client.ClaimDelay(c.SupportsHints)).ToArray();
            int requests = 0;
            int offline = 0;
            for (int tick = 1; tick <= seconds; tick++)
            {
                var now = Room.Utc();
                for (int f = 0; f < 2; f++)
                    foreach (var c in fleets[f]) c.Add(new(now, 100 + f * 100) { Repair = (f + 1) * 30 });
                await Task.Delay(Math.Max(1, tick * 1000 - (int)clock.ElapsedMilliseconds), stop.Token);
                offline += all.Count(c => !c.Connected);
                // One window per guest, two hosts excluded. Steady state after the initial check.
                var due = new List<Task>();
                for (int i=0; i<all.Length; i++)
                    if (i%256 != 0 && claimDue[i] <= tick*1000L)
                    {
                        due.Add(Post<Info>("rooms/claim", a with { Owner=Room.Key() }, 204));
                        requests++;
                        claimDue[i] += Client.ClaimDelay(all[i].SupportsHints);
                    }
                await Task.WhenAll(due);
                if (tick % 30 == 0 || tick == seconds)
                {
                    await Do(b, "status");
                    long bytes = (await Do(a, "status")).ServerBytes - baseline;
                    using var snapshot = System.Text.Json.JsonDocument.Parse(await api.GetStringAsync("/monitor/data"));
                    var history = snapshot.RootElement.GetProperty("history");
                    var sample = history[history.GetArrayLength()-1];
                    Console.WriteLine($"claimsSent={requests} claimsSampled={sample.GetProperty("claimRequests")} writes={sample.GetProperty("writes")}");
                    service.Refresh();
                    double elapsed = clock.Elapsed.TotalSeconds;
                    Console.WriteLine($"t={elapsed:F1}s bytes={bytes} payloadMbps={bytes*8/elapsed/1e6:F2} serverPeakMiB={service.PeakWorkingSet64/1048576} serverCores={(service.TotalProcessorTime-cpu).TotalSeconds/elapsed:F2} offlineSamples={offline}");
                }
            }
            await Wait(() => fleets[0].All(c => c.View?.Rows.Length == 256 && c.View.Rows.All(r => r.Total == seconds * 100L && r.Repairs == seconds * 30L)) &&
                fleets[1].All(c => c.View?.Rows.Length == 256 && c.View.Rows.All(r => r.Total == seconds * 200L && r.Repairs == seconds * 60L)), "all 512 clients agree on every row in their own room");
            int previous = seconds / 3 * 510;
            Assert(requests > 0 && requests <= previous/7, $"steady state fallback claims {requests}, old 3s schedule {previous}");
            Assert(offline == 0, "no offline samples");
            Console.WriteLine($"PASS A={(await Do(a, "status")).Damage} B={(await Do(b, "status")).Damage}");
            await service.StandardInput.WriteLineAsync("stop");
            await service.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert(service.ExitCode == 0, "clean shutdown with full fleets");
            await Wait(() => all.All(c => !c.Connected), "all clients waiting for restart");
            startInfo.ArgumentList[1] = endpoint.Port.ToString();
            startInfo.ArgumentList[5] = "900";
            if (!service.Start()) throw new IOException("Cannot restart load service");
            var restarted = await service.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert(restarted == ready, "same address reopened with persistent store");
            await Wait(() => all.All(c => c.Connected && c.View?.Rows.Count(r => r.Online) == 256),
                "all 512 clients reconnected to their rooms", 40);
            await Wait(() => fleets[0].All(c => c.View!.Rows.All(r => r.Repairs == seconds * 30L)) &&
                fleets[1].All(c => c.View!.Rows.All(r => r.Repairs == seconds * 60L)), "repair totals restored on all clients");
            Assert((await Do(a, "status")).Damage == seconds * 25600L &&
                (await Do(b, "status")).Damage == seconds * 51200L, "both fleet totals unchanged after restart");
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(8)); }
            finally
            {
                if (!service.HasExited)
                {
                    try
                    {
                        await service.StandardInput.WriteLineAsync("stop");
                        await service.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
                    }
                    finally { if (!service.HasExited) { service.Kill(); await service.WaitForExitAsync(); } }
                }
                for (int retry = 0; ; retry++)
                {
                    try { data.Delete(true); break; }
                    catch (IOException) when (retry < 10) { await Task.Delay(200); }
                }
            }
        }
    }
}
