using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Net.Security;
using System.Net.Sockets;
using System.Net;
using System.Diagnostics;
using System.Text.Json;

namespace App;

// The endpoint is configured independently of untrusted invitations. Owner credentials
// never travel in player invitations, URLs, settings or status messages.
sealed class RoomSession
{
    static readonly HttpClient Api = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 262144 };
    readonly Uri endpoint;
    public readonly string OwnerKey;
    public string Id { get; }
    public volatile Uri InviteUri;
    sealed record Ticket(string Id, string Owner, string Invite);
    sealed record Reply(string Invite);

    RoomSession(Uri endpoint, Ticket t)
    {
        this.endpoint = endpoint;
        if (!Guid.TryParseExact(t.Id, "N", out _) || t.Owner is not { Length: 48 } || t.Invite is not { Length: 48 } ||
            !t.Owner.All(char.IsAsciiHexDigit) || !t.Invite.All(char.IsAsciiHexDigit) || t.Invite == t.Owner)
            throw new InvalidOperationException("服务返回了无效的房间信息。");
        Id = t.Id;
        OwnerKey = t.Owner;
        InviteUri = Address(t.Invite);
    }

    Uri Address(string key) => Fleet.Client.Address(Fleet.Endpoints.FleetUrl(endpoint) + key);
    public static Uri ParseInvite(string text, Uri endpoint)
    {
        var prefix = Fleet.Endpoints.FleetUrl(endpoint);
        text = text.Trim();
        if (text.Length != prefix.Length + 48 || !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !text.Skip(prefix.Length).All(char.IsAsciiHexDigit))
            throw new FormatException("邀请和当前服务器不匹配，请确认版本、域名及完整链接。");
        return Fleet.Client.Address(prefix + text[prefix.Length..]);
    }

    sealed record Denial(string Error);
    internal sealed record Health(string? Version, string Status, bool Persistent, string? PublicHost, string? Route,
        string? ServerVersion = null, int? WireVersion = null, int? MinWireVersion = null);

    internal static string CompatibleVersion(Health health)
    {
        // Only known pre-negotiation servers may omit the range.
        if (health is { ServerVersion: null, WireVersion: null, MinWireVersion: null })
        {
            if (health.Version is "0.9.7" or Fleet.Endpoints.LegacyHealthVersion) return health.Version;
            throw new InvalidOperationException("服务端未声明兼容协议，请核对版本或联系管理员升级。");
        }
        if (!Version.TryParse(health.ServerVersion, out var actual) || actual.Build < 0 ||
            actual.Revision >= 0 || actual.ToString() != health.ServerVersion ||
            health.MinWireVersion is not int min || health.WireVersion is not int max || min < 1 || max < min)
            throw new InvalidOperationException("服务端版本或协议范围无效。");
        if (Fleet.Endpoints.WireVersion < min)
            throw new InvalidOperationException($"服务端 v{actual} 需要更高的通信协议，请更新客户端。");
        if (Fleet.Endpoints.WireVersion > max)
            throw new InvalidOperationException($"服务端 v{actual} 通信协议过旧，请联系管理员升级。");
        return actual.ToString();
    }

    static string NetworkError(Exception ex) => ex switch
    {
        TaskCanceledException => "请求超时，请检查线路或代理。",
        JsonException => "响应格式异常，请检查网关和网页验证。",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "DNS 解析失败，请检查域名。",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "TLS 握手失败，请检查证书、系统时间或线路。",
        _ => "连接中断，请检查网络或服务器。"
    };
    static string HttpError(int code) => code switch
    {
        403 => "HTTP 403 · 访问被拒，请检查网关或代理设置。",
        404 => "HTTP 404 · 未找到接口，请核对域名。",
        429 => "HTTP 429 · 触发限流，请稍后重试。",
        525 or 526 => $"HTTP {code} · Cloudflare 回源 TLS 或证书异常。",
        >= 500 => $"HTTP {code} · 网关或源站异常，请联系管理员。",
        _ => $"HTTP {code} · 服务响应异常。"
    };
    public static Task<string> Check(Uri endpoint) => CheckHealth(endpoint, null);
    static async Task<string> CheckHealth(Uri endpoint, Action<string>? reportVersion)
    {
        try
        {
            using var response = await Api.GetAsync(new Uri(endpoint, "healthz"));
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 403 && response.Content.Headers.ContentType?.MediaType == "application/json"
                    && (await response.Content.ReadFromJsonAsync<Denial>())?.Error == "source_invalid")
                    throw new InvalidOperationException("HTTP 403 · 来源地址无效，请检查代理转发头。");
                throw new InvalidOperationException(HttpError((int)response.StatusCode));
            }
            var h = await response.Content.ReadFromJsonAsync<Health>();
            if (h?.Status != "ok") throw new InvalidOperationException("健康检查未通过。");
            var actualVersion = CompatibleVersion(h);
            if (endpoint.Scheme == "https" && (h.PublicHost != endpoint.Host || !h.Persistent))
                throw new InvalidOperationException("服务端域名或持久化设置不匹配。");
            reportVersion?.Invoke(actualVersion);
            return h.Route switch { "cloudflare" => "Cloudflare", "direct" => "直连", "local" => "本机", _ => "未知" };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new InvalidOperationException(NetworkError(ex));
        }
    }

    public static async Task<bool> Diagnose(Uri endpoint, Action<string> report)
    {
        var lines = new List<string>();
        string stage = "";
        var clock = new Stopwatch();
        CancellationTokenSource Begin(string name)
        {
            stage = name;
            report(string.Join("\n", lines.Append("…  " + name + " 检查中")));
            clock.Restart();
            return new CancellationTokenSource(TimeSpan.FromSeconds(10));
        }
        void Pass(string note = "") => lines.Add($"✓  {stage}   {clock.ElapsedMilliseconds} ms   {note}");
        try
        {
            IPAddress[] addresses;
            using (var timeout = Begin("DNS"))
            {
                addresses = await Dns.GetHostAddressesAsync(endpoint.Host, timeout.Token);
                if (addresses.Length == 0) throw new InvalidOperationException("未找到服务器地址。");
                Pass(addresses.Any(ip => ip.AddressFamily == AddressFamily.InterNetwork &&
                    ip.GetAddressBytes() is [198, 18 or 19, _, _]) ? "检测到代理虚拟地址段" : $"{addresses.Length} 个地址");
            }
            using (var tcp = new TcpClient())
            {
                using (var timeout = Begin("TCP"))
                    await tcp.ConnectAsync(addresses, endpoint.Port, timeout.Token);
                Pass();
                using var tls = new SslStream(tcp.GetStream());
                using (var timeout = Begin("TLS"))
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = endpoint.Host }, timeout.Token);
                Pass("证书验证通过");
            }
            string route, serverVersion = "";
            using (var timeout = Begin("HTTPS")) route = await CheckHealth(endpoint, v => serverVersion = v).WaitAsync(timeout.Token);
            Pass(route + " · v" + serverVersion + (serverVersion == "0.9.7" ? " · 旧版服务，未启用 5 分钟清理" : ""));
            using (var timeout = Begin("WSS"))
            using (var ws = new ClientWebSocket())
            {
                ws.Options.Proxy = null;
                ws.Options.CollectHttpResponseDetails = true;
                try
                {
                    await ws.ConnectAsync(new Uri(Fleet.Endpoints.FleetUrl(endpoint).TrimEnd('#')), timeout.Token);
                }
                catch (WebSocketException) when ((int)ws.HttpStatusCode >= 300)
                {
                    throw new InvalidOperationException(HttpError((int)ws.HttpStatusCode));
                }
                var hello = JsonSerializer.SerializeToUtf8Bytes(new { Key = "", Name = "", Id = Guid.NewGuid().ToString("N") });
                await ws.SendAsync(hello.AsMemory(), WebSocketMessageType.Binary, true, timeout.Token);
                var bytes = new byte[2];
                var reply = await ws.ReceiveAsync(bytes.AsMemory(), timeout.Token);
                if (reply.MessageType != WebSocketMessageType.Binary || !reply.EndOfMessage || reply.Count != 1 || bytes[0] != 1)
                    throw new InvalidOperationException("探测响应异常，请核对服务版本。");
                Pass("双向收发正常");
            }
            report(string.Join("\n", lines));
            return true;
        }
        catch (Exception ex) when (ex is SocketException or IOException or WebSocketException or OperationCanceledException
            or System.Security.Authentication.AuthenticationException or InvalidOperationException)
        {
            string reason = ex switch
            {
                OperationCanceledException => "连接超时，请检查线路或代理。",
                InvalidOperationException => ex.Message,
                SocketException se => "网络错误 · " + se.SocketErrorCode,
                _ when stage == "TLS" => "握手失败，请检查证书、时间和线路。",
                _ => "连接中断，请检查代理和服务状态。"
            };
            report(string.Join("\n", lines.Append($"×  {stage}   {reason}")));
            return false;
        }
    }

    static async Task<T?> Post<T>(Uri endpoint, string path, string? owner = null, string? target = null, string? agent = null) where T : class
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, $"rooms{path}"));
        req.Headers.Add("X-Orbit", "1");
        if (agent != null) req.Headers.Add("X-Orbit-Agent", agent);
        if (target != null) req.Content = JsonContent.Create(target);
        if (owner != null) req.Headers.Authorization = new("Bearer", owner);
        try
        {
            using var response = await Api.SendAsync(req);
            return (int)response.StatusCode switch
            {
                204 => null,
                200 => await response.Content.ReadFromJsonAsync<T>(),
                403 when response.Content.Headers.ContentType?.MediaType == "application/json" &&
                    (await response.Content.ReadFromJsonAsync<Denial>())?.Error == "owner_revoked" => throw new Revoked(),
                403 => throw new InvalidOperationException("服务拒绝访问，请检查网关设置。"),
                409 => throw new InvalidOperationException("操作未生效，请检查在线状态、房主身份及房间状态。"),
                429 => throw new InvalidOperationException("操作太频繁或房间已满，请稍后再试。"),
                _ => throw new InvalidOperationException(HttpError((int)response.StatusCode))
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new InvalidOperationException(NetworkError(ex));
        }
    }
    public static async Task<RoomSession> Create(Uri endpoint, string agent)
    {
        var t = await Post<Ticket>(endpoint, "", agent: agent);
        if (t == null) throw new InvalidOperationException("创建房间失败。");
        return new RoomSession(endpoint, t);
    }
    public sealed class Revoked() : InvalidOperationException("房间已过期或房主权限已转移。");
    public static async Task<RoomSession?> Claim(Uri endpoint, string agent)
    {
        var t = await Post<Ticket>(endpoint, "/claim", agent);
        return t == null ? null : new RoomSession(endpoint, t);
    }
    public static async Task<RoomSession> Resume(Uri endpoint, string id, string key)
    {
        var reply = await Post<Reply>(endpoint, $"/{id}/status", key) ?? throw new Revoked();
        return new RoomSession(endpoint, new(id, key, reply.Invite));
    }
    public async Task Control(string action, string? target = null)
    {
        var reply = await Post<Reply>(endpoint, $"/{Id}/{action}", OwnerKey, target);
        if (action is "close" or "status") return;
        if (reply is not { Invite.Length: 48 } || !reply.Invite.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("房间同步失败。");
        InviteUri = Address(reply.Invite);
    }
}
