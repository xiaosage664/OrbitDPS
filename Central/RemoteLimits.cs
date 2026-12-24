using System.Net;

// Bound memory for source tracking. Keep enough headroom for a fleet behind one NAT.
sealed class RemoteLimits
{
    public sealed class Client
    {
        public long Seen;
        public readonly Budget InvalidJoins = new(24, 10);
        public readonly Budget InvalidCommands = new(24, 10);
        public readonly Budget Claims = new(2048, 10);
        public readonly Budget Creation = new(5, 60);
        public readonly Budget Joins = new(640, 10);
        public readonly Budget Requests = new(3000, 10);
    }
    readonly Dictionary<IPAddress, Client> clients = [];
    long sweep;
    public static Client? For(HttpContext ctx) => ctx.Items[typeof(Client)] as Client;
    public bool Admit(IPAddress source, HttpContext ctx)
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
            ctx.Items[typeof(Client)] = client;
            var route = ctx.Request.Path.Value!.TrimEnd('/');
            if (route.Equals("/rooms/claim", StringComparison.OrdinalIgnoreCase)) return client.Claims.Allow();
            if (route.Equals("/rooms", StringComparison.OrdinalIgnoreCase)) return client.Creation.Allow();
            if (route.Equals("/fleet", StringComparison.OrdinalIgnoreCase)) return client.Joins.Allow();
            return client.Requests.Allow();
        }
    }
}
