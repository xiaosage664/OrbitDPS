using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using Fleet;

static class Restart
{
    record Ticket(string Id, string Owner, string Invite);
    record Status(string State, int Round, int Online, long Damage, long Repairs, string Invite, long Seconds);

    static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidOperationException(text);
        Console.WriteLine("PASS " + text);
    }

    public static async Task Run(string path, string? upgradeTo = null)
    {
        // Replaying a delayed batch must use the original timestamp, even after a long outage.
        long now = 1000;
        var r = new Room(() => now, guarded: true, durable: true);
        var id = Room.Key();
        var member = r.Join(r.Invite, "Test", id)!;
        r.Control("start");
        var snapshot = r.Capture(out _);
        var batch = new Batch(1, 1, [new(now, 750) { Repair = 280 }]);
        r.Apply(member, member.Generation, batch);
        var delta = r.Capture(out _);
        now += 400;
        var copy = new Room(() => now, guarded: true, durable: true);
        copy.Replay(snapshot, 1000);
        copy.Replay(delta, 1000);
        member = copy.Join(r.Invite, "Test", id)!;
        copy.Apply(member, member.Generation, batch);
        Check(member.Total == 750 && member.Repairs == 280 && member.Ack == 1 && copy.Snapshot().Rows[0].Recent == 0, "aged replay preserves totals, rejects duplicate sequence and expires live DPS");

        var directory = Directory.CreateTempSubdirectory("OrbitRestart-");
        Process? service = null;
        Uri endpoint = null!;
        using var api = new HttpClient(new HttpClientHandler { UseProxy = false });
        api.DefaultRequestHeaders.Add("X-Orbit", "1");
        Process Launch() => Process.Start(new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = true,
            ArgumentList = { "--port", "0", "--data", directory.FullName, "--stop-on-stdin", "--owner-timeout", "15" }
        })!;
        async Task Boot()
        {
            service = Launch();
            string? line = await service.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (line?.StartsWith("ORBIT_READY http://127.0.0.1:") != true) throw new IOException("Startup failed: " + line);
            endpoint = new Uri(line.Split(' ')[1]);
        }
        async Task Stop()
        {
            await service!.StandardInput.WriteLineAsync("stop");
            await service.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
            if (service.ExitCode != 0) throw new IOException("Shutdown failed");
            service.Dispose();
            service = null;
        }
        async Task Rejected(string name)
        {
            using var second = Launch();
            try
            {
                await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                Check(second.ExitCode == 2, name);
            }
            finally { if (!second.HasExited) { second.Kill(); await second.WaitForExitAsync(); } }
        }
        async Task<Ticket> Create()
        {
            using var reply = await api.PostAsync(new Uri(endpoint, "/rooms"), null);
            return (await reply.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Ticket>())!;
        }
        async Task<Status> Command(Ticket ticket, string action, int expected = 200)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, $"/rooms/{ticket.Id}/{action}"));
            req.Headers.Authorization = new("Bearer", ticket.Owner);
            using var response = await api.SendAsync(req);
            if ((int)response.StatusCode != expected) throw new IOException($"{action} returned {response.StatusCode}");
            return expected == 200 ? (await response.Content.ReadFromJsonAsync<Status>())! : null!;
        }
        try
        {
            await Boot();
            var a = await Create();
            var b = await Create();
            var closed = await Create();
            await Command(closed, "close", 204);
            await Command(a, "start");
            await Command(b, "reset");
            await Command(b, "start");
            await Command(b, "end");
            var invite = (await Command(a, "rotate")).Invite;
            await Rejected("second writer refused");
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var c = new Client("Persisted Pilot", Room.Key());
            var run = c.Run(Client.Address($"ws://127.0.0.1:{endpoint.Port}/fleet#{invite}"), stop.Token);
            c.Add(new(Room.Utc(), 98765) { Repair = 345 });
            for (int i = 0; i < 80 && c.View?.Rows[0].Total != 98765; i++) await Task.Delay(100);
            Check(c.View?.Rows[0].Total == 98765, "score acknowledged before clean shutdown");
            await Stop();
            stop.Cancel();
            await run;
            if (upgradeTo != null) path = upgradeTo;
            string database = Path.Combine(directory.FullName, "rooms.sqlite3");
            string raw = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(database));
            Check(!raw.Contains(a.Owner) && !raw.Contains(invite) && !raw.Contains("Persisted Pilot"), "no plaintext credentials or pilot name in database");
            await Boot();
            var x = await Command(a, "status");
            var y = await Command(b, "status");
            Check(x is { State: "Running", Damage: 98765, Repairs: 345, Online: 0 } && x.Invite == invite && invite != a.Invite,
                "clean restart restores scores and rotated invitation without ghost connections");
            Check(y is { State: "Ended", Round: 2, Damage: 0 }, "ended round preserved independently");
            await Command(closed, "status", 403);
            await Command(a, "reset");
            await Stop();
            await Boot();
            Check((await Command(a, "status")) is { Round: 2, Damage: 0, Repairs: 0, State: "Ready" }, "no resurrection of closed room or pre-reset damage");
            await Stop();
            await Task.Delay(15500);
            await Boot();
            await Command(a, "status", 403);
            await Command(b, "status", 403);
            Check(true, "expiry includes downtime");
            await Create();
            await Stop();
            var bytes = await File.ReadAllBytesAsync(database);
            bytes[0] ^= 1;
            await File.WriteAllBytesAsync(database, bytes);
            await Rejected("damaged database refuses startup");
            var after = await File.ReadAllBytesAsync(database);
            Check(bytes.SequenceEqual(after), "damaged file preserved");
        }
        finally
        {
            if (service is { HasExited: false }) { service.Kill(); await service.WaitForExitAsync(); }
            service?.Dispose();
            directory.Delete(true);
        }
    }
}
