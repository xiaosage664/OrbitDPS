using System.Net;
using System.Security.Cryptography;
using System.Text;
using Fleet;

sealed class AdminPanel(AdminAccess? access, bool local, bool demo, RoomRegistry registry, Func<object> overview)
{
    readonly Budget reads = new(300, 10), writes = new(10, 60);
    static readonly string Page = LoadPage();
    static string LoadPage()
    {
        using var stream = typeof(AdminPanel).Assembly.GetManifestResourceStream("OrbitServer.Admin.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public bool Handles(HttpRequest req) => req.Path.StartsWithSegments("/admin") ||
        access != null && string.Equals(req.Host.Host, access.Host, StringComparison.OrdinalIgnoreCase);

    public async Task Handle(HttpContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers.CacheControl = "private, no-store";
        res.Headers.XFrameOptions = "DENY";
        res.Headers.XContentTypeOptions = "nosniff";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.StatusCode = 404;
        if (ctx.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer) || req.QueryString.HasValue) return;
        string user;
        string origin;
        if (local)
        {
            if (req.Host.Host != "127.0.0.1" || req.Host.Port != ctx.Connection.LocalPort ||
                req.Headers.Keys.Any(k => k.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                    k.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) || k.Equals("X-Orbit-Source", StringComparison.OrdinalIgnoreCase))) return;
            origin = "http://" + req.Host;
            user = demo ? "本机演示" : "本机管理";
        }
        else
        {
            if (access == null || !string.Equals(req.Host.Host, access.Host, StringComparison.OrdinalIgnoreCase) ||
                req.Headers["X-Forwarded-Proto"] != "https" || Visitor.Resolve(req.Headers, out var cf) == null || !cf) return;
            origin = "https://" + access.Host;
            var tokens = req.Headers["Cf-Access-Jwt-Assertion"];
            res.StatusCode = 403;
            if (tokens.Count != 1 || await access.Validate(tokens.ToString(), ctx.RequestAborted) is not string email) return;
            user = email;
        }
        res.StatusCode = 403;
        if (req.Headers.ContainsKey("Origin") && req.Headers.Origin != origin) return;
        string path = req.Path.Value ?? "";
        if (req.Method == "GET" && path is "/" or "/admin" or "/admin/")
        {
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            res.Headers.ContentSecurityPolicy = $"default-src 'none'; connect-src 'self'; style-src 'unsafe-inline'; script-src 'nonce-{nonce}'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            res.StatusCode = 200;
            res.ContentType = "text/html; charset=utf-8";
            await res.WriteAsync(Page.Replace("__NONCE__", nonce), Encoding.UTF8, ctx.RequestAborted);
            return;
        }
        if (req.Headers["X-Orbit-Admin"] != "1" ||
            (req.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site != "same-origin")) return;
        if (req.Method == "GET" && path == "/admin/data")
        {
            if (!reads.Allow()) { res.StatusCode = 429; return; }
            res.StatusCode = 200;
            await res.WriteAsJsonAsync(new { user, mode = demo ? "demo" : local ? "local" : "access", data = overview() });
            return;
        }
        if (req.Method == "POST" && req.Headers.Origin != origin) return;
        if (req.Method == "POST" &&
            path.Split('/') is ["", "admin", "rooms", var id, "close"] && Guid.TryParseExact(id, "N", out _))
        {
            if (!writes.Allow()) { res.StatusCode = 429; return; }
            res.StatusCode = registry.AdminClose(id, req.Headers["X-Orbit-Confirm"].ToString());
            if (res.StatusCode == 204)
            {
                string auditId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user)))[..12];
                Console.WriteLine($"ADMIN_CLOSE utc={DateTimeOffset.UtcNow:O} room={id} actor={auditId}");
            }
            return;
        }
        res.StatusCode = 404;
    }
}
