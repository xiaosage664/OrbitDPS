using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Primitives;

static class Visitor
{
    // Caddy replaces X-Orbit-Source with {remote_host}. Never use X-Forwarded-For.
    // https://www.cloudflare.com/ips-v4 and https://www.cloudflare.com/ips-v6
    static readonly System.Net.IPNetwork[] Edges = """
        173.245.48.0/20 103.21.244.0/22 103.22.200.0/22 103.31.4.0/22
        141.101.64.0/18 108.162.192.0/18 190.93.240.0/20 188.114.96.0/20
        197.234.240.0/22 198.41.128.0/17 162.158.0.0/15 104.16.0.0/13
        104.24.0.0/14 172.64.0.0/13 131.0.72.0/22
        2400:cb00::/32 2606:4700::/32 2803:f800::/32 2405:b500::/32
        2405:8100::/32 2a06:98c0::/29 2c0f:f248::/32
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(System.Net.IPNetwork.Parse).ToArray();

    static IPAddress? Single(StringValues values)
    {
        if (values.Count != 1 || values[0] is not string value || value.Length is 0 or > 45 ||
            value.Any(c => !char.IsAsciiHexDigit(c) && c != ':' && c != '.') ||
            !IPAddress.TryParse(value, out var ip)) return null;
        if (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != value) return null;
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    public static IPAddress? Resolve(IHeaderDictionary headers, out bool cloudflare)
    {
        var edge = Single(headers["X-Orbit-Source"]);
        cloudflare = edge != null && Edges.Any(range => range.Contains(edge));
        if (!cloudflare) return edge;
        var ip = Single(headers["CF-Connecting-IP"]);
        if (ip == null || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return null;
        // Pseudo IPv4 overwrite mode supplies a Class E placeholder plus the original IPv6.
        if (ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] >= 240)
        {
            ip = Single(headers["CF-Connecting-IPv6"]);
            if (ip?.AddressFamily != AddressFamily.InterNetworkV6 || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any))
                return null;
        }
        return ip;
    }
}
