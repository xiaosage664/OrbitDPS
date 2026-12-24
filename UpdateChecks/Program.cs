using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using App;

if (args is ["--rollback", var original, var previous, var current])
{
    var root = Directory.CreateTempSubdirectory("OrbitRollback-");
    try
    {
        void Copy(string source,string folder)
        {
            Directory.CreateDirectory(folder);
            foreach(var name in new[]{"Orbit.exe","Orbit.dll"})
                File.Copy(Path.Combine(source,name),Path.Combine(folder,name));
        }
        string Key(string source) => "v"+AssemblyName.GetAssemblyName(Path.Combine(source,"Orbit.dll")).Version!.ToString(3)+"-"+Guid.NewGuid().ToString("N");
        string slots = Path.Combine(root.FullName,"OrbitUpdates"), a=Key(previous), b=Key(current);
        Copy(original, root.FullName);
        Copy(previous, Path.Combine(slots,a));
        Copy(current, Path.Combine(slots,b));
        File.WriteAllText(Path.Combine(slots,"active.txt"), b);
        var type=Assembly.LoadFrom(Path.GetFullPath(Path.Combine(current,"Orbit.dll"))).GetType("App.UpdateStore",true)!;
        var instance=Activator.CreateInstance(type,root.FullName)!;
        var cleanup=type.GetMethod("Cleanup",BindingFlags.Instance | BindingFlags.NonPublic)!;
        cleanup.Invoke(instance,[false]);
        var target=(Version?)type.GetMethod("RollbackVersion")!.Invoke(instance,null);
        if (target == null || !a.StartsWith($"v{target}-")) throw new Exception("Missing legacy fallback");
        type.GetMethod("Rollback")!.Invoke(instance,[target]);
        if(File.ReadAllText(Path.Combine(slots,"active.txt"))!=a || !File.Exists(Path.Combine(slots,a,"Orbit.exe")))
            throw new Exception("Rollback target lost");
        Console.WriteLine($"PASS migrated legacy update and restored v{target}");
    }
    finally {root.Delete(true);}
    return;
}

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
    using var testKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    handler.List = System.Text.Encoding.ASCII.GetBytes(asset.Hash.ToLowerInvariant()+"  "+asset.FileName+"\r\n");
    handler.Signature = testKey.SignData(handler.List,HashAlgorithmName.SHA256);
    var feed = new ReleaseFeed(http, testKey.ExportSubjectPublicKeyInfo());
    await Reject(()=>new ReleaseFeed(http).Latest(default),"untrusted signer rejected");
    handler.Signature[0]^=1;
    await Reject(()=>feed.Latest(default),"modified signature rejected");
    handler.Signature[0]^=1;
    handler.List[0]^=1;
    await Reject(()=>feed.Latest(default),"tampered manifest rejected");
    handler.List[0]^=1;
    var signature=handler.Signature;
    handler.Signature=[];
    await Reject(()=>feed.Latest(default),"missing signature rejected");
    handler.Signature=signature;
    await Reject(()=>Task.Run(()=>ReleaseFeed.Authenticate(asset with { Version=new Version(9,0,0) },handler.List,signature,testKey.ExportSubjectPublicKeyInfo())),"signed metadata replay rejected");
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
    await Reject(()=>Install(asset,true),"substituted ZIP rejected");
    var traversal = Path.Combine(dir.FullName,"test.zip");
    File.WriteAllBytes(traversal, handler.Bytes);
    await Reject(()=>Task.Run(()=>ReleaseFeed.Extract(traversal,Path.Combine(dir.FullName,"scratch"),version,default)),"unsafe ZIP rejected");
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
    var slots = Path.Combine(dir.FullName,"OrbitUpdates");
    var active = Path.GetDirectoryName(exe)!;
    string Clone()
    {
        var copy = Directory.CreateDirectory(Path.Combine(slots,$"v{version}-{Guid.NewGuid():N}")).FullName;
        foreach(var f in Directory.GetFiles(active)) File.Copy(f,Path.Combine(copy,Path.GetFileName(f)));
        return copy;
    }
    var old=Clone();
    var inUse=Clone();
    var prior=Clone();
    File.WriteAllText(Path.Combine(slots,"previous.txt"),Path.GetFileName(prior));
    var custom=Path.Combine(slots,"personal.zip");
    File.WriteAllText(custom,"keep");
    File.WriteAllText(old+".zip","interrupted");
    using(var held=File.Open(Path.Combine(inUse,"Orbit.dll"),FileMode.Open,FileAccess.Read,FileShare.None))
    {
        store.Cleanup();
        Check(File.Exists(exe) && Directory.Exists(prior) && !Directory.Exists(old) &&
            File.Exists(Path.Combine(inUse,"Orbit.exe")) && File.Exists(custom) && !File.Exists(old+".zip"),
            "cleanup retains active, previous, locked version and personal files");
    }
    store.Cleanup();
    Check(!Directory.Exists(inUse),"retry deferred cleanup");
    File.WriteAllText(Path.Combine(active,"keep.txt"),"keep");
    store.Cleanup(uninstall:true);
    Check(!File.Exists(exe) && !Directory.Exists(prior) && File.Exists(Path.Combine(active,"keep.txt")) &&
        File.Exists(custom) && File.Exists(store.Defaults),"uninstall removes managed updates only");
}
finally { dir.Delete(true); }

sealed class MockFeed(string manifest,byte[] bytes) : HttpMessageHandler
{
    public byte[] Bytes=bytes, List=[], Signature=[];
    public bool Redirect;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Redirect) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
            { Headers = { Location = new Uri("https://example.org/test") } });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(manifest) : new ByteArrayContent(request.RequestUri.AbsolutePath.EndsWith(".sig") ? Signature : request.RequestUri.AbsolutePath.EndsWith(".txt") ? List : Bytes)
        });
    }
}
