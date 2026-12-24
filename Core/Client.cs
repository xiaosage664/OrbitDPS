using System.Net.WebSockets;
using System.Text.Json;
using System.Collections.Concurrent;

namespace Fleet;

record Hello(string Key, string Name, string Id, string? Agent = null, int WireVersion = 0, bool RetiredTotals = false, bool RoleHints = false);
static class Wire
{
    public static long Microseconds => System.Diagnostics.Stopwatch.GetElapsedTime(0).Ticks / 10;
    public static async Task<byte[]> Read(WebSocket ws, CancellationToken ct, int limit = 32768)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(12000);
        var data = System.Buffers.ArrayPool<byte>.Shared.Rent(limit);
        try
        {
            int n = 0;
            while (n < limit)
            {
                var r = await ws.ReceiveAsync(data.AsMemory(n, limit - n), timeout.Token);
                if (r.MessageType != WebSocketMessageType.Binary) throw new InvalidDataException();
                n += r.Count;
                if (r.EndOfMessage) return data[..n];
            }
            throw new InvalidDataException();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(data, clearArray: limit == 1024); }
    }
    public static async Task Send(WebSocket ws, byte[] data, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(12000);
        await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
    }
}
public sealed class Client(string name, string id)
{
    public string? Agent { get; set; }
    readonly ConcurrentQueue<Hit> queue = new();
    public volatile Board? View;
    public volatile string Status = "连接中";
    public volatile bool Connected, Lost;
    public long Skew;
    public volatile int LatencyMs = -1;
    long measured;
    public int CurrentLatency => Connected && Environment.TickCount64 - Interlocked.Read(ref measured) < 4000 ? LatencyMs : -1;
    public void Add(Hit hit)
    {
        if (queue.Count < 32000) queue.Enqueue(hit); else Lost = true;
    }
    public static Uri Address(string link)
    {
        var u = new Uri(link.Trim());
        if ((u.Scheme != "wss" && !(u.Scheme == "ws" && u.IsLoopback)) || u.Fragment.Length != 49 || u.AbsolutePath != "/fleet" || u.UserInfo != "" || u.Query != "")
            throw new FormatException("请粘贴完整邀请链接");
        return u;
    }
    public volatile bool Rejected;
    public volatile bool SupportsHints, PendingOwner;
    public static int ClaimDelay(bool supported) => supported ? Random.Shared.Next(25000, 30001) : 3000;
    public Task Run(Uri u, CancellationToken ct) => RunWithInvite(() => u, ct);

    public async Task RunWithInvite(Func<Uri> invite, CancellationToken ct)
    {
        Rejected = false;
        long seq = 0; Batch? pending = null;
        while (!ct.IsCancellationRequested)
        {
            var u = invite();
            using var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            ws.Options.CollectHttpResponseDetails = true;
            try
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(u.IsLoopback ? 2500 : 10000);
                await ws.ConnectAsync(new Uri(u.GetLeftPart(UriPartial.Path)), connect.Token);
                await Wire.Send(ws, JsonSerializer.SerializeToUtf8Bytes(new Hello(u.Fragment[1..], name, id, Agent, Endpoints.WireVersion, true, true)), ct);
                Board? prev = null;
                while (!ct.IsCancellationRequested)
                {
                    var data = await Wire.Read(ws, ct, 65536);
                    if (data is [2, 0 or 1])
                    {
                        SupportsHints = true;
                        PendingOwner = data[1] == 1;
                        data = await Wire.Read(ws, ct, 65536);
                    }
                    if (data.Length == 1) { Rejected = true; Status = "拒绝加入 · 检查邀请、重名或人数"; return; }
                    if (data.Length < 24) throw new InvalidDataException();
                    long echo = BitConverter.ToInt64(data, 16);
                    // Server adds its own processing/wait time to our monotonic send stamp.
                    long sample = Wire.Microseconds - echo;
                    if (echo > 0 && sample >= 0 && sample < 12000000)
                    {
                        LatencyMs = (int)(sample / 1000);
                        Interlocked.Exchange(ref measured, Environment.TickCount64);
                    }
                    long ack = BitConverter.ToInt64(data), serverTime = BitConverter.ToInt64(data, 8);
                    Skew = serverTime - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    prev = Frames.Unpack(data[24..], prev);
                    if (View?.Round != prev.Round || ack < seq - 1)
                    {
                        if (View != null) Lost = false;
                        seq = ack; pending = null;
                    }
                    if (pending != null && ack >= pending.Seq) pending = null;
                    seq = Math.Max(ack, seq);
                    View = prev; Connected = true;
                    Status = Lost ? "缓冲已满 · 数据不全" : Math.Abs(Skew) > 3 ? "请校准系统时间" : "已连接";
                    if (pending == null && !queue.IsEmpty)
                    {
                        var hits = new List<Hit>();
                        while (hits.Count < 180 && queue.TryDequeue(out var hit)) hits.Add(hit);
                        pending = new(prev.Round, ++seq, hits.GroupBy(x => x.Time).Select(g => new Hit(g.Key, (int)Math.Min(int.MaxValue, g.Sum(x => (long)x.Damage)))
                            { Repair = (int)Math.Min(int.MaxValue, g.Sum(x => (long)x.Repair)) }).ToArray());
                    }
                    await Wire.Send(ws, JsonSerializer.SerializeToUtf8Bytes((pending ?? new(prev.Round, seq, [])) with { Stamp = Wire.Microseconds }), ct);
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or InvalidDataException or OperationCanceledException or HttpRequestException or ArgumentException or FormatException or IndexOutOfRangeException)
            {
                Status = (int)ws.HttpStatusCode switch
                {
                    429 => "WSS 429 · 请求频繁，稍后重试",
                    403 => "WSS 403 · 网关拒绝连接",
                    >= 300 => $"WSS {(int)ws.HttpStatusCode} · 正在重连",
                    _ => "连接中断 · 正在重连"
                };
            }
            finally { Connected = false; LatencyMs = -1; SupportsHints = PendingOwner = false; }
            if (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(1500, ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            }
        }
    }
}
