using System.Net;
using Fleet;

int Option(string name, int fallback, int min, int max)
{
    int index = Array.IndexOf(args, name);
    if (index == -1) return fallback;
    if (index + 1 < args.Length && int.TryParse(args[index + 1], out int n) && n >= min && n <= max) return n;
    throw new ArgumentException($"{name} must be between {min} and {max}");
}
try
{
    bool check = args is ["--check-ranges", _];
    Visitor.Configure(check ? args[1] : Environment.GetEnvironmentVariable("ORBIT_CF_RANGES"));
    if (check) { Console.WriteLine("Cloudflare ranges OK"); return 0; }
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine($"ORBIT_CF_RANGES 无法加载，未启动服务。{e.Message}");
    return 2;
}
int port = Option("--port", 18769, 0, 65535);
int publicArg = Array.IndexOf(args, "--public-host");
string? publicHost = publicArg < 0 ? null : Endpoints.Public(args.ElementAtOrDefault(publicArg + 1) ?? "").Host;
bool demo = args.Contains("--admin-demo");
bool localAdmin = demo || args.Contains("--admin-local");
if (localAdmin && publicHost != null) throw new ArgumentException("Local admin is forbidden in public mode");
var access = AdminAccess.Configure(publicHost);
var sources = new RemoteLimits();
int capacity = Option("--rooms", 8, 1, 64);
int connections = Option("--connections", 640, 1, 16384);
int idle = Option("--idle-seconds", 300, 1, 86400);
int timeout = Option("--owner-timeout", 600, 2, 86400);
int dataArg = Array.IndexOf(args, "--data");
if (dataArg >= 0 && (dataArg + 1 == args.Length || args[dataArg + 1].StartsWith("--")))
    throw new ArgumentException("--data requires a directory");
if (demo && dataArg >= 0) throw new ArgumentException("Demo cannot use a data directory");
string? path = demo ? null : dataArg >= 0 ? args[dataArg + 1] : port == 0 ? null :
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitFleetDps", "Server", port.ToString());
if (publicHost != null && path == null) throw new ArgumentException("Public mode requires persistent storage");
RoomStore? database = null;
int recovered;
RoomRegistry registry;
try
{
    database = path == null ? null : new RoomStore(path);
    registry = new RoomRegistry(capacity, timeout, database, idle);
    recovered = registry.Restore(Room.Utc() - idle);
}
catch (Exception ex)
{
    database?.Dispose();
    Console.Error.WriteLine($"无法加载房间，未启动服务。请检查是否重复启动、数据目录权限、数据库或密钥。{ex.GetType().Name}");
    return 2;
}
using var store = database;
var joins = new Budget(1280, 10);
var invalidJoins = new Budget(24, 10);
var claims = new Budget(3000, 10);
long claimCount = 0;
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, port);
    k.Limits.MaxConcurrentUpgradedConnections = connections;
    k.Limits.MaxRequestBodySize = 1024;
    k.AddServerHeader = false;
});
await using var app = builder.Build();
using var stream = typeof(RoomRegistry).Assembly.GetManifestResourceStream("OrbitServer.Control.html")!;
string page = new StreamReader(stream).ReadToEnd();
using var process = System.Diagnostics.Process.GetCurrentProcess();
using var monitorStream = typeof(RoomRegistry).Assembly.GetManifestResourceStream("OrbitServer.Monitor.html")!;
string monitor = new StreamReader(monitorStream).ReadToEnd();
var samples = new Queue<object>();
long started = Environment.TickCount64, sampled = started, sent = 0, received = 0, previousReceived = 0;
double processor = process.TotalProcessorTime.TotalMilliseconds;
void Sample()
{
    var now = Environment.TickCount64;
    double ms = now - sampled;
    if (ms < 1000) return;
    process.Refresh();
    var current = process.TotalProcessorTime.TotalMilliseconds;
    var counters = registry.Counters();
    var incoming = Interlocked.Read(ref received);
    var point = new {
        utc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), rooms = counters.Rooms, online = counters.Online,
        writes = store?.Metrics.Sample(ms), claimRequests = Interlocked.Read(ref claimCount),
        overflowRequests = sources.OverflowRequests,
        cpu = Math.Round(100 * (current - processor) / ms / Environment.ProcessorCount, 1),
        rss = Math.Round(process.WorkingSet64 / 1048576d, 1),
        upload = Math.Round((incoming - previousReceived) * 8 / ms / 1000, 3),
        mbps = Math.Round((counters.Bytes - sent) * 8 / ms / 1000, 3)
    };
    lock (samples)
    {
        samples.Enqueue(point);
        if (samples.Count > 60) samples.Dequeue();
    }
    sampled = now; sent = counters.Bytes; previousReceived = incoming; processor = current;
}
var admin = new AdminPanel(access, localAdmin, demo, registry, () =>
{
    object[] history;
    lock (samples) history = samples.ToArray();
    return new { version = Endpoints.Version, capacity, connections, uptime = (Environment.TickCount64 - started) / 1000,
        persistent = store != null, history, rooms = registry.Overview() };
});
app.Use(async (ctx, next) =>
{
    var req = ctx.Request;
    if (admin.Handles(req)) { await admin.Handle(ctx); return; }
    // Local-only even when the public gateway is enabled. No forwarding or room credentials.
    if (req.Path == "/monitor" || req.Path == "/monitor/data")
    {
        if (req.Method != "GET" || req.Host.Host != "127.0.0.1" ||
            ctx.Connection.RemoteIpAddress is not { } addr || !IPAddress.IsLoopback(addr) ||
            req.Headers.ContainsKey("X-Orbit-Source") || req.Headers.ContainsKey("X-Forwarded-For") ||
            req.Headers.ContainsKey("X-Forwarded-Proto") ||
            (req.Headers.TryGetValue("Origin", out var src) && src != $"http://{req.Host}") ||
            (req.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site != "none" && site != "same-origin"))
        {
            ctx.Response.StatusCode = 404;
            return;
        }
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.XFrameOptions = "DENY";
        if (req.Path == "/monitor") await Results.Content(monitor, "text/html; charset=utf-8").ExecuteAsync(ctx);
        else
        {
            object[] history;
            lock (samples) history = samples.ToArray();
            await Results.Json(new { version = Endpoints.Version, capacity, connections, persistent = store != null, history }).ExecuteAsync(ctx);
        }
        return;
    }
    if (publicHost != null)
    {
        // Only a dedicated local proxy sets these headers. Never trust arbitrary forwarding chains.
        if (req.Host.Host != publicHost || req.Headers["X-Forwarded-Proto"] != "https" ||
            ctx.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer) ||
            req.Headers.ContainsKey("Origin") || req.QueryString.HasValue)
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        var source = Visitor.Resolve(req.Headers, out bool cloudflare);
        if (source == null)
        {
            await Results.Json(new { error = "source_invalid" }, statusCode: 403).ExecuteAsync(ctx);
            return;
        }
        ctx.Items["route"] = cloudflare ? "cloudflare" : "direct";
        if (!sources.Admit(source, ctx))
        {
            ctx.Response.StatusCode = 429;
            return;
        }
        if (req.Path.Value?.TrimEnd('/').Equals("/rooms", StringComparison.OrdinalIgnoreCase) == true && req.Headers["X-Orbit-Agent"].ToString().Length != 48)
        {
            ctx.Response.StatusCode = 400;
            return;
        }
    }
    else if (req.Host.Host != "127.0.0.1" ||
        (req.Headers.TryGetValue("Origin", out var origin) && origin != $"http://{req.Host}"))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    if (req.Method == "POST" && req.Headers["X-Orbit"] != "1")
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});
app.UseWebSockets();
if (publicHost == null) app.MapGet("/", () => Results.Content(page, "text/html; charset=utf-8"));
app.MapGet("/healthz", (HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new
    {
        route = ctx.Items["route"] ?? "local", version = Endpoints.LegacyHealthVersion,
        serverVersion = Endpoints.Version, wireVersion = Endpoints.WireVersion,
        minWireVersion = Endpoints.MinimumWireVersion, idleSeconds = idle,
        publicHost, status = "ok", persistent = store != null, recovered
    });
});
app.MapPost("/rooms", (HttpContext ctx) => registry.Create(ctx.Request.Headers["X-Orbit-Agent"].FirstOrDefault()));
app.MapPost("/rooms/claim", (HttpContext ctx) =>
{
    Interlocked.Increment(ref claimCount);
    return claims.Allow() ? registry.Claim(ctx.Request.Headers.Authorization.ToString()) : Results.StatusCode(429);
});
app.MapPost("/rooms/{id}/{action}", async (string id, string action, HttpContext ctx) =>
{
    string? name = null;
    if (action is "kick" or "transfer")
    {
        if (!ctx.Request.HasJsonContentType()) return Results.BadRequest();
        try { name = await ctx.Request.ReadFromJsonAsync<string>(); }
        catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
    }
    return registry.Command(id, ctx.Request.Headers.Authorization.ToString(), action, name, RemoteLimits.For(ctx)?.InvalidCommands);
});
app.MapGet("/fleet", (HttpContext ctx) => !joins.Allow() ? Results.StatusCode(429).ExecuteAsync(ctx) : Server.ServeFleet(ctx, registry.Resolve, registry.CountBytes, probe: id => Guid.TryParseExact(id, "N", out _), admitFailure: (RemoteLimits.For(ctx)?.InvalidJoins ?? invalidJoins).Allow, stopping: app.Lifetime.ApplicationStopping, onReceived: n => Interlocked.Add(ref received, n)));
await app.StartAsync();
Console.WriteLine($"ORBIT_READY {app.Urls.Single()}");
Console.WriteLine(store == null ? "临时服务，不保存数据" : $"已恢复 {recovered} 个房间 · 数据目录 {path}");
Console.WriteLine($"{publicHost ?? "本机"} 多房间服务 · 最多 {capacity} 个房间 / {connections} 个连接 · Ctrl+C 停止");
if (demo) _ = DemoFleets.Run(registry, app.Urls.Single(), app.Lifetime.ApplicationStopping);
if (localAdmin) Console.WriteLine($"Admin: {app.Urls.Single()}/admin");
if (publicHost == null && OperatingSystem.IsWindows() && args.Contains("--open"))
{
    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app.Urls.Single() + (demo ? "/admin" : "")) { UseShellExecute = true }); }
    catch (System.ComponentModel.Win32Exception) { Console.WriteLine("请在浏览器打开上方地址。"); }
}
if (args.Contains("--stop-on-stdin") && Console.IsInputRedirected)
{
    _ = Task.Run(() =>
    {
        if (Console.ReadLine() == "stop") app.Lifetime.StopApplication();
    });
}
using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(65));
long nextExpiry = 0;
var stopping = app.Lifetime.ApplicationStopping;
try
{
    while (await tick.WaitForNextTickAsync(stopping))
    {
        registry.Save();
        Sample();
        if (Room.Utc() < nextExpiry) continue;
        registry.Expire(Room.Utc() - idle);
        nextExpiry = Room.Utc() + 1;
    }
}
catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
await app.StopAsync(TimeSpan.FromSeconds(5));
registry.Save();
return 0;
