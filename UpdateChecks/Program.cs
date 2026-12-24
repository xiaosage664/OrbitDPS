using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using App;

if (args is ["--github"])
{
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    var live = await ReleaseFeed.Official.Latest(limit.Token);
    if (live == null) throw new Exception("No stable client package");
    Console.WriteLine($"{live.FileName} {live.Size} {live.Hash}");
    limit.CancelAfter(TimeSpan.FromMinutes(3));
    var temp = Directory.CreateTempSubdirectory("OrbitGitHub-");
    try
    {
        string zip = Path.Combine(temp.FullName, "package.zip");
        await ReleaseFeed.Official.Download(live, zip, new Progress<int>(), limit.Token);
        ReleaseFeed.Extract(zip, Path.Combine(temp.FullName, "Client"), live.Version, limit.Token);
        Console.WriteLine("PASS public GitHub download, digest, extraction and version (no execution)");
    }
    finally { temp.Delete(true); }
    return;
}
var dir = Directory.CreateTempSubdirectory("OrbitUpdate-");
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}
async Task Reject(Func<Task> action, string message)
{
    try { await action(); }
    catch (InvalidDataException) { Check(true, message); return; }
    throw new Exception(message);
}
try
{
    var client = Path.GetFullPath(args.Single());
    var version = Version.Parse(AssemblyName.GetAssemblyName(Path.Combine(client,"Orbit.dll")).Version!.ToString(3));
    byte[] Zip(bool traversal = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            string prefix = $"Orbit-{version}/Client/";
            if (traversal) zip.CreateEntry(prefix + "../outside.txt");
            foreach (string file in new[] { "Orbit.dll", "Orbit.exe", "server.txt" })
                zip.CreateEntryFromFile(Path.Combine(client, file), prefix + file);
            zip.CreateEntry($"Orbit-{version}/Public.cmd");
        }
        return stream.ToArray();
    }
    byte[] bytes = Zip();
    var asset = new ClientRelease(version, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
    string Json(string? tag=null, bool preview=false, string? url=null, string? digest=null) => JsonSerializer.Serialize(new
    {
        tag_name = tag ?? $"v{version}", draft=false, prerelease=preview,
        assets = new[]{ new { name=asset.FileName, browser_download_url=url ?? asset.Url, size=asset.Size, state="uploaded", digest=digest ?? "sha256:"+asset.Hash } }
    });
    var handler = new MockFeed(Json(), bytes);
    using var http = new HttpClient(handler);
    var feed = new ReleaseFeed(http);
    Check(await feed.Latest(default) == asset, "stable Windows client asset");
    Check(ReleaseFeed.Parse(Json(),version)==null && ReleaseFeed.Parse(Json("v0.9.5"),version)==null &&
        ReleaseFeed.Parse(Json(preview:true), ReleaseFeed.Current)==null, "same / older / prerelease ignored");
    foreach (var json in new[]{Json("v0.9.9-beta"),Json(url:"https://example.org/bad.zip"), Json(digest:"sha256:123")})
        await Reject(()=>Task.FromResult(ReleaseFeed.Parse(json, ReleaseFeed.Current)), "invalid metadata rejected");
    var store = new UpdateStore(dir.FullName);
    File.WriteAllText(store.Defaults,"test.example.org");
    var progress = new Progress<int>();
    Task Install(ClientRelease a,bool ok) => store.Install(feed,a,progress,default,exe=>Task.FromResult(ok && File.Exists(exe)));
    handler.Redirect = true;
    await Reject(()=>Install(asset,true), "untrusted redirect rejected");
    handler.Redirect = false;
    await Reject(()=>Install(asset with { Hash = new string('0',64) },true),"corrupted asset rejected");
    await Reject(()=>Install(asset with { Size = asset.Size+1 },true),"truncated asset rejected");
    handler.Bytes = Zip(true);
    await Reject(()=>Install(asset with { Size=handler.Bytes.Length, Hash=Convert.ToHexString(SHA256.HashData(handler.Bytes)) },true),"unsafe ZIP rejected");
    handler.Bytes = bytes;
    using var cancel = new CancellationTokenSource();
    cancel.Cancel();
    try { await store.Install(feed,asset,progress,cancel.Token,_=>Task.FromResult(true)); throw new Exception("cancel"); }
    catch(OperationCanceledException) { Check(true,"cancel"); }
    await Reject(()=>Install(asset,false),"launch failure preserves old client");
    Check(store.Selected(out _)==null && !Directory.EnumerateDirectories(Path.Combine(dir.FullName,"OrbitUpdates")).Any(),"no activation on failure");
    await Install(asset,true);
    Check(store.Selected(out var exe)==version && File.Exists(exe) && File.ReadAllText(store.Defaults)=="test.example.org" &&
        !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!,"server.txt")), "activation and local domain preservation");
    await Reject(()=>Install(asset,true),"concurrent stale install rejected");
}
finally { dir.Delete(true); }

sealed class MockFeed(string manifest,byte[] bytes) : HttpMessageHandler
{
    public byte[] Bytes=bytes;
    public bool Redirect;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Redirect) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
            { Headers = { Location = new Uri("https://example.org/test") } });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(manifest) : new ByteArrayContent(Bytes)
        });
    }
}
