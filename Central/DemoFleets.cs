using Fleet;
using System.Net.Http.Json;

// The preview uses its own temporary server, actual loopback WebSockets and synthetic hits.
static class DemoFleets
{
    record Ticket(string Id, string Owner, string Invite);
    public static async Task Run(RoomRegistry registry, string address, CancellationToken ct)
    {
        try
        {
            using var api = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                { BaseAddress = new Uri(address) };
            api.DefaultRequestHeaders.Add("X-Orbit", "1");
            var fleets = new List<(Ticket Ticket, Client[] Pilots)>();
            foreach (int size in new[] { 16, 8, 4, 2 })
            {
                using var response = await api.PostAsync("/rooms", null, ct);
                if (!response.IsSuccessStatusCode) break;
                var t = (await response.Content.ReadFromJsonAsync<Ticket>(ct))!;
                var uri = new Uri(Endpoints.FleetUrl(api.BaseAddress) + t.Invite);
                var pilots = Enumerable.Range(1, size).Select(i => new Client($"SIM-{i:00}", Room.Key())).ToArray();
                foreach (var pilot in pilots) _ = pilot.Run(uri, ct);
                fleets.Add((t,pilots));
                if (size != 2) registry.Command(t.Id, "Bearer " + t.Owner, "start", null, null);
            }
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            int ticks = 0;
            while (await timer.WaitForNextTickAsync(ct))
            {
                ticks++;
                foreach (var (t, pilots) in fleets)
                {
                    if (registry.Resolve(t.Invite) == null) continue;
                    if (ticks == 5 && pilots.Length == 4) registry.Command(t.Id, "Bearer " + t.Owner, "pause", null, null);
                    if (ticks % 20 == 0) registry.Command(t.Id, "Bearer " + t.Owner, "status", null, null);
                    foreach (var pilot in pilots)
                        pilot.Add(new Hit(Room.Utc(), Random.Shared.Next(600, 2400)) { Repair = Random.Shared.Next(50, 560) });
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Console.Error.WriteLine("Demo stopped: " + ex.GetType().Name); }
    }
}
