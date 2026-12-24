using System.Net;

// Bound memory for source tracking. Keep enough headroom for a fleet behind one NAT.
sealed class RemoteLimits
{
    sealed class Client
    {
        public long Seen;
        public readonly Budget Creation = new(5, 60);
        public readonly Budget Joins = new(640, 10);
        public readonly Budget Requests = new(3000, 10);
    }
    readonly Dictionary<IPAddress, Client> clients = [];
    long sweep;
    public bool Admit(IPAddress source, PathString path)
    {
        lock (clients)
        {
            long now = Environment.TickCount64;
            if (now >= sweep)
            {
                foreach (var item in clients.Where(c => now - c.Value.Seen >= 60000).ToArray())
                    clients.Remove(item.Key);
                sweep = now + 10000;
            }
            if (!clients.TryGetValue(source, out var client))
            {
                if (clients.Count >= 4096) return false;
                clients.Add(source, client = new());
            }
            client.Seen = now;
            var route = path.Value!.TrimEnd('/');
            if (route.Equals("/rooms", StringComparison.OrdinalIgnoreCase)) return client.Creation.Allow();
            if (route.Equals("/fleet", StringComparison.OrdinalIgnoreCase)) return client.Joins.Allow();
            return client.Requests.Allow();
        }
    }
}
