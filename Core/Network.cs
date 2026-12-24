using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net.WebSockets;
using System.Text.Json;
using System.Collections.Concurrent;

namespace Fleet;

public sealed class Server(Room room, bool probeOnly = false) : IAsyncDisposable
{
    internal readonly ConcurrentDictionary<string, byte> PendingChecks = new();
    WebApplication? app;
    public int Port { get; private set; }
    public long Bytes;
    public async Task Start(int port = 18765)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(System.Net.IPAddress.Loopback, port); k.Limits.MaxConcurrentUpgradedConnections = 320; });
        app = builder.Build();
        app.UseWebSockets();
        app.MapGet("/fleet", Handle);
        await app.StartAsync();
        Port = new Uri(app.Urls.First()).Port;
    }
    Task Handle(HttpContext ctx) => ServeFleet(ctx, _ => probeOnly ? null : room,
        count => Interlocked.Add(ref Bytes, count), code => PendingChecks.TryRemove(code, out _));

    // Keep the /fleet handshake and binary frames compatible with the desktop clients.
    public static async Task ServeFleet(HttpContext ctx, Func<string, Room?> resolve,
        Action<int> onSent, Func<string, bool>? probe = null, Func<bool>? admitFailure = null, CancellationToken stopping = default, Action<int>? onReceived = null)
    {
        if (!ctx.WebSockets.IsWebSocketRequest || ctx.Request.Headers.ContainsKey("Origin")) { ctx.Response.StatusCode = 403; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, stopping);
        var ct = lifetime.Token; Room? target = null; Member? p = null; int gen = 0;
        try
        {
            var greeting = await Wire.Read(ws, ct, 1024);
            onReceived?.Invoke(greeting.Length);
            var h = JsonSerializer.Deserialize<Hello>(greeting);
            if (h is { Key: "", Name: "", Id.Length: 32 })
            {
                bool matched = probe?.Invoke(h.Id) == true;
                await Wire.Send(ws, [matched ? (byte)1 : (byte)0], ct);
                return;
            }
            if (h is { WireVersion: Endpoints.WireVersion, Key.Length: 48, Name.Length: > 0 and <= 48, Id.Length: 48 })
                target = resolve(h.Key);
            async Task Reject()
            {
                if (admitFailure?.Invoke() == false) await Task.Delay(1500, ct);
                await Wire.Send(ws, [0], ct);
            }
            if (h == null || target == null) { await Reject(); return; }
            lock (target)
            {
                p = target.Join(h.Key, h.Name, h.Id, h.Agent);
                if (p != null) gen = p.Generation;
            }
            if (p == null) { await Reject(); return; }
            bool? previousHint = null;
            Board? prev = null;
            long received = 0, stamp = 0;
            while (!ct.IsCancellationRequested)
            {
                if (target.Closed || p.Kicked) { await Wire.Send(ws, [0], ct); return; }
                Board b; long ack; Task committed;
                lock (target)
                {
                    if (p.Generation != gen) return;
                    b = target.Snapshot(); ack = p.Ack; committed = target.Committed;
                }
                // Never acknowledge a batch or a seat until the corresponding transaction is durable.
                await committed.WaitAsync(ct);
                // Only negotiated peers receive one small control message on change.
                if (h.RoleHints)
                {
                    bool pending = h.Agent != null && target.PendingAgent == h.Agent;
                    if (previousHint != pending)
                    {
                        await Wire.Send(ws, [2, pending ? (byte)1 : (byte)0], ct);
                        previousHint = pending;
                        onSent(2);
                    }
                }
                if (!h.RetiredTotals) b = b with { RetiredDamage = 0, RetiredRepairs = 0 };
                byte[] delta = Frames.Pack(b, prev);
                byte[] msg = new byte[delta.Length + 24];
                BitConverter.TryWriteBytes(msg.AsSpan(), ack);
                BitConverter.TryWriteBytes(msg.AsSpan(8), Room.Utc());
                BitConverter.TryWriteBytes(msg.AsSpan(16), stamp == 0 ? 0 : stamp + (Wire.Microseconds - received));
                delta.CopyTo(msg, 24);
                await Wire.Send(ws, msg, ct);
                onSent(msg.Length);
                prev = b;
                var incoming = await Wire.Read(ws, ct, 24576);
                received = Wire.Microseconds;
                onReceived?.Invoke(incoming.Length);
                var batch = JsonSerializer.Deserialize<Batch>(incoming);
                if (batch is not { Hits.Length: <= 180 } || batch.Hits.Any(x => x is null)) return;
                stamp = batch.Stamp;
                if (batch.Hits.Length > 0) target.Apply(p, gen, batch with { Stamp = 0 });
                await Task.Delay(b.State == Phase.Running ? 150 : 420, ct);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidDataException or JsonException) { }
        finally { if (p != null) target!.Leave(p, gen); }
    }
    public async ValueTask DisposeAsync()
    {
        if (app == null) return;
        using var c = new CancellationTokenSource(1500);
        await app.StopAsync(c.Token); await app.DisposeAsync(); app = null;
    }
}
