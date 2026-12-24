using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;

namespace Fleet;

public record CheckResult(bool Success, string Message);

public static class HostCheck
{
    public const string Preset = "dps.example.com";

    public static string Normalize(string input)
    {
        string host = input.Trim().ToLowerInvariant();
        if (host.Length == 0) return "";
        foreach (var prefix in new[] { "https://", "wss://" })
            if (host.StartsWith(prefix, StringComparison.Ordinal)) { host = host[prefix.Length..]; break; }
        host = host.TrimEnd('/');
        if (host.EndsWith("/fleet", StringComparison.Ordinal)) host = host[..^6];
        if (host.Length > 253 || !host.Contains('.') || Uri.CheckHostName(host) != UriHostNameType.Dns ||
            host.Split('.').Any(s => s.Length is 0 or > 63 || s[0] == '-' || s[^1] == '-' ||
                s.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw new FormatException("请填写完整域名，不含端口、邀请码或其他路径。");
        return host;
    }

    public static Uri Endpoint(string domain, int port = 18765) =>
        new(domain == "" ? $"ws://127.0.0.1:{port}/fleet" : $"wss://{Normalize(domain)}/fleet");

    public static async Task<CheckResult> Probe(Uri endpoint, Server? expected, CancellationToken token)
    {
        using var ws = new ClientWebSocket();
        ws.Options.Proxy = null;
        ws.Options.CollectHttpResponseDetails = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(endpoint.IsLoopback ? 3 : 9));
        string step = "DNS";
        var code = Guid.NewGuid().ToString("N");
        try
        {
            if (!endpoint.IsLoopback && (await Dns.GetHostAddressesAsync(endpoint.Host, timeout.Token)).Length == 0)
                return new(false, "域名未解析，请检查 Cloudflare 的公开应用路由。");
            step = endpoint.IsLoopback ? "本机服务" : "WSS 握手";
            await ws.ConnectAsync(endpoint, timeout.Token);
            if (expected == null) return new(true, "握手成功，开房后再核对是否连接到本机。");
            // No room key, player identity or logs are sent to an unverified hostname.
            step = "房间核验";
            expected.PendingChecks.TryAdd(code, 0);
            await Wire.Send(ws, JsonSerializer.SerializeToUtf8Bytes(new Hello("", "", code)), timeout.Token);
            var reply = await Wire.Read(ws, timeout.Token, 64);
            if (reply is [1] && !expected.PendingChecks.ContainsKey(code))
                return new(true, endpoint.IsLoopback ? "本机房间正常" : "公网已连回当前房间");
            return new(false, "已连接，但未匹配当前房间。检查转发是否指向本机 18765。");
        }
        catch (OperationCanceledException) { return new(false, step + "超时或已取消"); }
        catch (Exception ex) when (ex is WebSocketException or IOException or SocketException or HttpRequestException or InvalidDataException or AuthenticationException)
        {
            var reason = (int)ws.HttpStatusCode switch
            {
                403 => "403 · 入口拒绝连接，检查 Access 和安全策略。",
                404 => "404 · 检查 /fleet 路径和子域名。",
                502 or 503 or 530 => $"HTTP {(int)ws.HttpStatusCode} · 请先开房，检查转发是否指向 HTTP 127.0.0.1:18765。",
                >= 300 and < 400 => "入口发生重定向，检查登录验证或转发规则。",
                _ when endpoint.IsLoopback => "本机未响应，请先创建房间并检查端口。",
                _ when step == "DNS" => "域名解析失败，请检查 DNS 和服务域名。",
                _ when step == "房间核验" => "房间未响应，请核对版本及路由。",
                _ => "TLS 或 WSS 握手失败，请核对域名、证书和转发配置。"
            };
            return new(false, reason);
        }
        finally { expected?.PendingChecks.TryRemove(code, out _); }
    }
}
