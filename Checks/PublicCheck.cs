using App;
using Fleet;

static class PublicCheck
{
    static void Verify(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }
    public static async Task LoadLocal()
    {
        // Deliberately fixed to the isolated test host, never to a deployment domain.
        const string domain = "orbit.internal";
        var ips = await System.Net.Dns.GetHostAddressesAsync(domain);
        Verify(ips.Length != 0 && ips.All(System.Net.IPAddress.IsLoopback), "load target resolves only to loopback");
        var server = Endpoints.Public(domain);
        await RoomSession.Check(server);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var tasks = new List<Task>();
        var sessions = new List<RoomSession>();
        var clients = new List<Client>();
        async Task Wait(Func<bool> ok, string name)
        {
            for (int i = 0; i < 400 && !ok(); i++) await Task.Delay(100);
            Verify(ok(), name);
        }
        try
        {
            for (int f = 0; f < 2; f++)
            {
                var owner = Room.Key();
                var session = await RoomSession.Create(server, owner);
                sessions.Add(session);
                for (int i = 0; i < 256; i++)
                {
                    var c = new Client("Pilot " + i, Room.Key()) { Agent = i == 0 ? owner : Room.Key() };
                    clients.Add(c);
                    tasks.Add(c.Run(session.InviteUri, stop.Token));
                    if (i % 32 == 31) await Task.Delay(120);
                }
            }
            await Wait(() => clients.All(c => c.Connected && c.View?.Rows.Length == 256), "512 WSS clients in two fleets");
            foreach (var session in sessions) await session.Control("start");
            int offline = 0;
            for (int t = 0; t < 30; t++)
            {
                for (int i = 0; i < clients.Count; i++) clients[i].Add(new(Room.Utc(), i < 256 ? 100 : 200));
                await Task.Delay(1000);
                offline += clients.Count(c => !c.Connected);
            }
            await Wait(() => clients.Take(256).All(c => c.View?.Rows.All(r => r.Total == 3000) == true) &&
                clients.Skip(256).All(c => c.View?.Rows.All(r => r.Total == 6000) == true),
                "30 seconds WSS scoring, all boards agree, 768000 / 1536000 damage");
            Verify(offline == 0, "no offline samples over TLS");
        }
        finally
        {
            stop.Cancel();
            foreach (var session in sessions) await session.Control("close");
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    public static async Task Run(string domain)
    {
        var server = Endpoints.Public(domain);
        foreach (string host in new[] { "http://example.org", "127.0.0.1", "host/path", "a.b:444", "a@b.test" })
        {
            try { Endpoints.Public(host); throw new Exception("invalid endpoint accepted"); }
            catch (FormatException) { }
        }
        foreach (var link in new[] { "ws://" + domain, "wss://other.invalid", "wss://" + domain + ":8080", "wss://" + domain + "@other.invalid" })
        {
            try { RoomSession.ParseInvite(link + "/fleet#" + Room.Key(), server); throw new Exception("wrong origin"); }
            catch (FormatException) { }
        }
        Verify(true, "reject foreign, malformed and plaintext endpoints");
        string report = "";
        bool success = await RoomSession.Diagnose(server, value => report = value);
        Console.WriteLine(report);
        Verify(success && report.Contains("WSS"), "full diagnostics including WSS echo");
        using var api = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = server };
        using var root = await api.GetAsync("/");
        Verify(root.StatusCode == System.Net.HttpStatusCode.NotFound, "no public management page");
        using var request = new HttpRequestMessage(HttpMethod.Post, "rooms");
        request.Headers.Add("X-Orbit", "1");
        request.Headers.Add("X-Orbit-Agent", Room.Key());
        request.Headers.Add("Origin", "https://other.invalid");
        using var denied = await api.SendAsync(request);
        Verify((int)denied.StatusCode == 403, "browser origin rejected");
        var agent = Room.Key();
        var a = await RoomSession.Create(server, agent);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var tasks = new List<Task>();
        try
        {
            var link = RoomSession.ParseInvite(a.InviteUri.AbsoluteUri, server);
            Verify(link.Scheme == "wss" && !link.AbsoluteUri.Contains(a.OwnerKey), "HTTPS creation, WSS invitation without owner key");
            var host = new Client("Host", Room.Key()) { Agent = agent };
            var guest = new Client("Guest", Room.Key()) { Agent = Room.Key() };
            await a.Control("start");
            tasks.Add(host.Run(link, stop.Token));
            tasks.Add(guest.Run(link, stop.Token));
            host.Add(new(Room.Utc(), 123));
            guest.Add(new(Room.Utc(), 456));
            for (int i = 0; i < 120 && guest.View?.Rows.Sum(r => r.Total) != 579; i++) await Task.Delay(100);
            Verify(guest.View?.Rows.Sum(r => r.Total) == 579 && host.Connected, "two live WSS connections, shared damage");
            await a.Control("pause");
            await a.Control("rotate");
            Verify(a.InviteUri.Fragment != link.Fragment, "HTTPS pause and invitation rotation");
            var stale = new Client("Old", Room.Key());
            tasks.Add(stale.Run(link, stop.Token));
            for (int i = 0; i < 100 && (!stale.Rejected || guest.View?.State != Phase.Paused); i++) await Task.Delay(100);
            Verify(stale.Rejected && guest.Connected && guest.View?.State == Phase.Paused, "revoked invitation rejected, existing connection survives");
        }
        finally
        {
            stop.Cancel();
            await a.Control("close");
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(6));
        }
    }
}
