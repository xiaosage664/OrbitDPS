using System.Diagnostics;
using System.Text.Json;
using App;

static class ProxyChecks
{
    public static async Task Run(string path)
    {
        const string host = "orbit.internal";
        const string edge = "104.16.1.1", edge6 = "2606:4700::1234", direct = "192.0.2.10";
        var dir = Directory.CreateTempSubdirectory("OrbitSource-");
        var ranges = Path.Combine(dir.FullName,"edges.txt");
        async Task Validate(string text, bool expected)
        {
            File.WriteAllText(ranges, text);
            using var test = Process.Start(new ProcessStartInfo(Path.GetFullPath(path))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                ArgumentList = { "--check-ranges", ranges }
            })!;
            await test.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (test.ExitCode != (expected ? 0 : 2)) throw new Exception("Invalid edge validation result");
        }
        await Validate("0.0.0.0/0\n2606:4700::/32", false);
        await Validate("104.16.0.0/13", false);
        await Validate("104.16.0.0/13\ninvalid\n2606:4700::/32", false);
        await Validate("104.16.0.0/13\n2606:4700::/32\n203.0.113.0/24", true);
        Console.WriteLine("PASS startup range validation");
        using var server = Process.Start(new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            Environment = { ["ORBIT_CF_RANGES"] = ranges },
            ArgumentList = { "--port", "0", "--data", dir.FullName, "--public-host", host, "--stop-on-stdin" }
        })!;
        try
        {
            string? ready = await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (ready?.StartsWith("ORBIT_READY http://127.0.0.1:") != true) throw new IOException("No loopback server");
            var endpoint = new Uri(ready.Split(' ')[1]);
            using var api = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = endpoint };
            // Simulate Caddy on the actual loopback hop. No traffic goes to the address in the headers.
            async Task<string> Call(string peer, string? visitor, int expected, string route = "/healthz", string? v6 = null)
            {
                using var req = new HttpRequestMessage(route == "/healthz" ? HttpMethod.Get : HttpMethod.Post, route);
                req.Headers.Host = host;
                req.Headers.Add("X-Orbit", "1");
                req.Headers.Add("X-Orbit-Source", peer);
                req.Headers.Add("X-Forwarded-Proto", "https");
                req.Headers.Add("X-Forwarded-For", "203.0.113.99");
                if (visitor != null) req.Headers.Add("CF-Connecting-IP", visitor);
                if (v6 != null) req.Headers.Add("CF-Connecting-IPv6", v6);
                using var response = await api.SendAsync(req);
                if ((int)response.StatusCode != expected) throw new Exception($"{route}: expected {expected} got {response.StatusCode}");
                string json = await response.Content.ReadAsStringAsync();
                if (expected != 200) return "";
                if (json.Contains(peer) || visitor != null && json.Contains(visitor)) throw new Exception("Address leaked");
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.GetProperty("route").GetString()!;
            }
            if (await Call("203.0.113.7", "192.0.2.11", 200) != "cloudflare" ||
                await Call(edge, "192.0.2.11", 200) != "cloudflare" ||
                await Call(edge6, "2001:db8::1", 200) != "cloudflare" ||
                await Call("104.32.0.1", "192.0.2.11", 200) != "direct") throw new Exception("Wrong route");
            await Call(edge, "192.0.2.11", 404, "/monitor/data");
            using (var denied = new HttpRequestMessage(HttpMethod.Get, "/monitor"))
            {
                denied.Headers.Host = host;
                denied.Headers.Add("X-Orbit-Source", edge);
                using var response = await api.SendAsync(denied);
                if ((int)response.StatusCode != 404) throw new Exception("monitor exposed");
            }
            Console.WriteLine("PASS monitor unavailable via proxy");
            Console.WriteLine("PASS IPv4/IPv6 Cloudflare, direct and privacy");
            foreach (var bad in new string?[] { null, "1234", "bad", "127.0.0.1", "10.0.0.1, 10.0.0.2", "1.2.3.4:8888", "fe80::1%9", "240.0.0.1" })
                await Call(edge, bad, 403);
            Console.WriteLine("PASS missing and malformed visitor headers rejected");
            // Without a creation agent, a request is a harmless 400 until limited.
            for (int i = 0; i < 5; i++) await Call(direct, $"192.0.2.{i+10}", 400, "/rooms");
            await Call(direct, "192.0.2.21", 429, "/rooms");
            Console.WriteLine("PASS direct callers cannot select their own quota via Cloudflare headers");
            for (int i = 0; i < 5; i++) await Call(edge, "192.0.2.41", 400, "/rooms");
            await Call(edge6, "::ffff:192.0.2.41", 429, "/rooms");
            await Call(edge, "192.0.2.42", 400, "/rooms");
            Console.WriteLine("PASS shared edge isolates visitors, mapped IPv4 shares quota across edges");
            for (int i = 0; i < 5; i++) await Call(edge, "240.1.2.3", 400, "/rooms", "2001:db8::2");
            await Call(edge6, "2001:db8::2", 429, "/rooms");
            await Call(edge, "240.1.2.3", 429, "/rooms", "2001:db8::3");
            await Call(edge, "2001:db8:0:1::2", 400, "/rooms");
            Console.WriteLine("PASS IPv6 /64 groups addresses, adjacent prefixes independent");
            Console.WriteLine("PASS Pseudo IPv4 maps to original IPv6");
            for (int i = 0; i < 24; i++) await Call(edge, "192.0.2.45", 403, "/rooms/unknown/status");
            await Call(edge, "192.0.2.45", 429, "/rooms/unknown/status");
            await Call(edge, "192.0.2.46", 403, "/rooms/unknown/status");
            Console.WriteLine("PASS invalid owner requests limited independently");
            var https = new UriBuilder(endpoint) { Scheme = "https", Port = endpoint.Port }.Uri;
            string report = "";
            if (await RoomSession.Diagnose(https, s => report = s) || !report.Contains("×  TLS")) throw new Exception(report);
            Console.WriteLine("PASS TLS failure identified without accepting an insecure connection");
            await server.StandardInput.WriteLineAsync("stop");
            await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (await RoomSession.Diagnose(https, s => report = s) || !report.Contains("×  TCP")) throw new Exception(report);
            Console.WriteLine("PASS TCP failure identified after shutdown");
        }
        finally
        {
            if (!server.HasExited) { server.Kill(); await server.WaitForExitAsync(); }
            dir.Delete(true);
        }
    }
}
