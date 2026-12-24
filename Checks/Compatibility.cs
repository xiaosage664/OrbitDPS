using System.Diagnostics;
using System.Reflection;
using App;
using Fleet;

static class Compatibility
{
    public static void HealthChecks()
    {
        var legacy = new RoomSession.Health("1.0.0", "ok", true, null, "local");
        var next = legacy with { ServerVersion = "1.2.3", MinWireVersion = 2, WireVersion = 3 };
        foreach (var test in new[] {legacy, legacy with {Version="0.9.7"}, next})
            if (RoomSession.CompatibleVersion(test) != (test.ServerVersion ?? test.Version)) throw new Exception("Compatible release rejected");
        foreach (var test in new[] { legacy with {Version="1.2.3"}, next with {ServerVersion="invalid"},
            next with {MinWireVersion=null}, next with {MinWireVersion=3}, next with {MinWireVersion=0},
            next with {MinWireVersion=1, WireVersion=1}, next with {MinWireVersion=4} })
        {
            try { RoomSession.CompatibleVersion(test); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("Unsupported protocol accepted");
        }
        Console.WriteLine("PASS legacy, future compatible, incomplete, malformed and incompatible protocol ranges");
    }

    // Load the actual shipped client DLL in a fresh process for each server/client pair.
    public static async Task Run(string server, string clientDll)
    {
        using var service = Process.Start(new ProcessStartInfo(Path.GetFullPath(server), "--port 0 --stop-on-stdin")
        { UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, CreateNoWindow=true })!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var url = new Uri((await service.StandardOutput.ReadLineAsync(stop.Token))!.Split(' ')[1]);
            if (!url.IsLoopback) throw new InvalidOperationException();
            var assembly = Assembly.LoadFrom(Path.GetFullPath(clientDll));
            var session = assembly.GetType("App.RoomSession", true)!;
            var client = assembly.GetType("Fleet.Client", true)!;
            var agent = Room.Key();
            await (Task)session.GetMethod("Check")!.Invoke(null,[url])!;
            var create = (Task)session.GetMethod("Create")!.Invoke(null,[url,agent])!;
            await create;
            var room = create.GetType().GetProperty("Result")!.GetValue(create)!;
            var link = (Uri)session.GetField("InviteUri")!.GetValue(room)!;
            Task Command(string op) => (Task)session.GetMethod("Control")!.Invoke(room,[op,null])!;
            var pilot = Activator.CreateInstance(client,"Owner",Room.Key())!;
            client.GetProperty("Agent")!.SetValue(pilot,agent);
            var task = (Task)client.GetMethod("Run")!.Invoke(pilot,[link,stop.Token])!;
            var peer = new Client("Peer",Room.Key()){Agent=Room.Key()};
            var join = peer.Run(link,stop.Token);
            async Task Wait(Func<bool> ok){while (!ok()) await Task.Delay(80,stop.Token);}
            await Wait(()=>peer.View?.Rows.Length==2);
            await Command("start");
            await Wait(()=>peer.View?.State==Phase.Running);
            var hit = Activator.CreateInstance(assembly.GetType("Fleet.Hit",true)!,Room.Utc(),900)!;
            client.GetMethod("Add")!.Invoke(pilot,[hit]);
            peer.Add(new Hit(Room.Utc(),120){Repair=75});
            await Wait(()=>peer.View!.Rows.Sum(x=>x.Total)==1020 && peer.View.Rows.Sum(x=>x.Repairs)==75);
            await Wait(()=>client.GetField("View")!.GetValue(pilot) is object board &&
                board.GetType().GetProperty("Rows")!.GetValue(board) is Array rows &&
                rows.Cast<object>().Sum(r=>(long)r.GetType().GetProperty("Total")!.GetValue(r)!)==1020);
            await Command("close");
            stop.Cancel();
            await Task.WhenAll(task,join).WaitAsync(TimeSpan.FromSeconds(5));
            Console.WriteLine($"PASS client {assembly.GetName().Version} on server {FileVersionInfo.GetVersionInfo(server).ProductVersion}: health, create, join, scores, close");
        }
        finally
        {
            stop.Cancel();
            if(!service.HasExited){await service.StandardInput.WriteLineAsync("stop");await service.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));}
        }
    }
}
