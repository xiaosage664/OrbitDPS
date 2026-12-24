using System.Net.Http.Json;

namespace App;

// The endpoint is configured independently of untrusted invitations. Owner credentials
// never travel in player invitations, URLs, settings or status messages.
sealed class RoomSession
{
    static readonly HttpClient Api = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(5) };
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
    sealed record Health(string Version, string Status, bool Persistent, string? PublicHost);
    public static async Task Check(Uri endpoint)
    {
        try
        {
            var h = await Api.GetFromJsonAsync<Health>(new Uri(endpoint, "healthz"));
            if (h?.Status != "ok" || h.Version != Fleet.Endpoints.Version ||
                (endpoint.Scheme == "https" && (h.PublicHost != endpoint.Host || !h.Persistent)))
                throw new InvalidOperationException("服务版本、域名或持久化设置不匹配。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new InvalidOperationException("连接失败，请检查服务器地址、网络和 HTTPS 证书。");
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
                _ => throw new InvalidOperationException("房间服务响应异常，请检查服务版本。")
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new InvalidOperationException("无法连接房间服务，请检查网络、证书或服务是否启动。");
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
