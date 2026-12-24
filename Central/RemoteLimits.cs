using System.Net;

// Bound memory for source tracking. Keep enough headroom for a fleet behind one NAT.
sealed class RemoteLimits
{
    public sealed class Client(bool shared = false)
    {
        public long Seen;
        public readonly Budget InvalidJoins = new(24, 10);
        public readonly Budget InvalidCommands = new(24, 10);
        public readonly Budget Claims = new(shared ? 60 : 2048, 10);
        public readonly Budget Creation = new(shared ? 2 : 5, 60);
        public readonly Budget Joins = new(shared ? 30 : 640, 10);
        public readonly Budget Requests = new(shared ? 90 : 3000, 10);
    }
    readonly Dictionary<IPAddress, Client> clients = [];
    // One fixed fallback protects memory while leaving some capacity for new networks.
    readonly Client overflow = new(true);
    long sweep, fallback;
    public long OverflowRequests => Interlocked.Read(ref fallback);

    // One quota per IPv6 /64. All clients on the same prefix share it.
    static IPAddress Network(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4();
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return ip;
        Span<byte> bytes = stackalloc byte[16];
        ip.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes);
    }
    public static Client? For(HttpContext ctx) => ctx.Items[typeof(Client)] as Client;
    public bool Admit(IPAddress source, HttpContext ctx)
    {
        source = Network(source);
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
                if (clients.Count < 4096) clients.Add(source, client = new());
                else
                {
                    Interlocked.Increment(ref fallback);
                    client = overflow;
                }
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
