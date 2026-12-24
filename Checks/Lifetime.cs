using System.Diagnostics;
using System.Net.Http.Json;
using Fleet;

static class Lifetime
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    public static void Day()
    {
        long t=1000;
        var r=new Room(()=>t,guarded:true);
        var pilots=Enumerable.Range(0,256).Select(i=>r.Join(r.Invite,"P"+i,Room.Key())!).ToArray();
        var series=new TrendSeries();
        var mine=new HashSet<string>{"P0","P1"};
        r.Control("start");
        Board? previous=null;
        for(int i=1;i<=86400;i++)
        {
            var batch=new Batch(1,i,[new(++t,120){Repair=30}]);
            foreach(var p in pilots)r.Apply(p,1,batch);
            var current=r.Snapshot();
            previous=Frames.Unpack(Frames.Pack(current,previous),previous);
            series.Observe(previous,mine);
            if(i%10800==0) Console.WriteLine($"hour {i/3600} points={series.Points.Count} memoryMiB={GC.GetTotalMemory(true)/1048576.0:F2}");
        }
        Check(previous!.Rows.All(x=>x.Total==86400L*120 && x.Repairs==86400L*30 && x.Recent==3600 && x.RecentRepairs==900),"accelerated 24h x 256 scores and windows");
        Check(series.Points.Count<=TrendSeries.Limit && series.Points[^1].Second==86400 && series.Points[^1].Mine==7200,"bounded chart data over 24h");
        series.Observe(previous with {Round=2,State=Phase.Ready},mine);
        Check(series.Points.Count==0,"trend reset");
    }
    public static void Boundaries()
    {
        long t = 1000;
        var room = new Room(() => t, true, true, 300);
        var id = Room.Key();
        var a = room.Join(room.Invite, "A", id)!;
        var second = room.Join(room.Invite, "B", Room.Key())!;
        room.Control("start");
        room.Apply(a, 1, new(1, 1, [new(t, 456){Repair=123}]));
        room.Leave(a, 1);
        t += 299;
        Check(room.Join(room.Invite, "A", Room.Key()) == null && room.Join(room.Invite,"A",id)==a, "299s reserve identity and reconnect");
        room.Leave(a,1);
        Check(a.Online, "stale disconnect ignored");
        room.Leave(a,2);
        var frame = room.Capture(out _);
        var copy = new Room(() => t,true,true,300);
        t += 298;
        copy.Replay(frame,1299);
        copy.FinishRestore();
        copy.Join(copy.Invite,"B",second.Id);
        t++;
        copy.ReleaseOffline();
        var before = copy.Snapshot();
        Check(before.Rows.Length==2, "offline deadline retained through restart");
        t++;
        copy.ReleaseOffline();
        var after = copy.Snapshot();
        var wire = Frames.Unpack(Frames.Pack(after,before),before);
        Check(wire.Rows.Single().Name=="B" && wire.RetiredDamage==456 && wire.RetiredRepairs==123, "300s expiry, delta rebase, retained fleet totals");
        var newSeat = copy.Join(copy.Invite,"A",Room.Key())!;
        Check(newSeat.Total==0 && newSeat.Ack==0, "released name reusable without inheriting scores");
        copy.Control("reset");
        Check(copy.Snapshot().RetiredDamage==0 && copy.Snapshot().RetiredRepairs==0, "reset clears retired contributions");
        var agent=Room.Key();
        copy.Join(copy.Invite,"C",Room.Key(),agent);
        copy.Kick(agent);
        t+=300; copy.ReleaseOffline();
        Check(copy.Join(copy.Invite,"D",Room.Key(),agent)==null, "kick survives expiry");
        var empty=new Room(()=>t,idleSeconds:300);
        t+=300;
        Check(empty.EmptyExpired && empty.Join(empty.Invite,"Test",id)==null,"cannot revive expired room between sweeps");
        var full = new Room(()=>t);
        var first = full.Join(full.Invite,"slot",id)!;
        for(int i=1;i<256;i++)full.Join(full.Invite,i.ToString(),Room.Key());
        full.Leave(first,1);
        t+=300;
        Check(full.Join(full.Invite,"new",Room.Key())!=null && full.Snapshot().Rows.Length==256,"full fleet reclaims expired seat");
    }

    record Ticket(string Id,string Owner,string Invite);
    public static async Task RealTime(string server)
    {
        using var service=Process.Start(new ProcessStartInfo(Path.GetFullPath(server),"--port 0 --stop-on-stdin")
        {UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true})!;
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        try
        {
            var line=await service.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var url=new Uri(line!.Split(' ')[1]);
            using var api=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=url};
            api.DefaultRequestHeaders.Add("X-Orbit","1");
            async Task<Ticket> Create() => (await (await api.PostAsync("rooms",null)).Content.ReadFromJsonAsync<Ticket>())!;
            async Task<int> Command(Ticket ticket,string action)
            {
                using var req=new HttpRequestMessage(HttpMethod.Post,$"rooms/{ticket.Id}/{action}");
                req.Headers.Authorization=new("Bearer",ticket.Owner);
                using var result=await api.SendAsync(req);
                return (int)result.StatusCode;
            }
            var active=await Create();
            var uri=Client.Address($"ws://127.0.0.1:{url.Port}/fleet#{active.Invite}");
            var a=new Client("A",Room.Key());
            var b=new Client("B",Room.Key());
            using var leave=new CancellationTokenSource();
            var run=a.Run(uri,stop.Token);
            var guest=b.Run(uri,leave.Token);
            async Task Until(Func<bool> done){while(!done())await Task.Delay(100,stop.Token);}
            await Until(()=>a.Connected && b.Connected);
            Check(await Command(active,"start")==200,"live start");
            await Until(()=>b.View?.State==Phase.Running);
            b.Add(new(Room.Utc(),710){Repair=82});
            await Until(()=>a.View!.Rows.Any(x=>x.Total==710));
            leave.Cancel(); await guest;
            await Until(()=>a.View!.Rows.Any(x=>!x.Online));
            var empty=await Create();
            var timer=Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(296),stop.Token);
            Check(a.View!.Rows.Length==2 && await Command(empty,"status")==200,"before deadline, offline seat and empty room retained");
            await Until(()=>a.View!.Rows.Length==1);
            Check(a.View!.RetiredDamage==710 && a.View.RetiredRepairs==82,"real seat timeout after "+timer.Elapsed.TotalSeconds.ToString("F1")+"s");
            await Task.Delay(3000,stop.Token);
            Check(await Command(empty,"status")==403 && await Command(active,"status")==200,"empty room gone despite status request, occupied room alive");
            stop.Cancel(); await run;
        }
        finally
        {
            if(!service.HasExited){await service.StandardInput.WriteLineAsync("stop");await service.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));}
        }
    }
}
