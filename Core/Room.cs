using System.Security.Cryptography;

namespace Fleet;

public sealed class Member(string name, string id)
{
    public readonly string Name = name, Id = id;
    public long Total, Repairs, Ack;
    public readonly Dictionary<long, long> RecentRepairs = new();
    public int Generation;
    internal Row? Cached;
    internal long CachedAt;
    internal Phase CachedPhase;
    public bool Online;
    public volatile bool Kicked;
    public string? Agent;
    public readonly Dictionary<long, long> Received = new();
    public readonly Dictionary<long, long> Recent = new();
}
public sealed partial class Room(Func<long>? clock = null, bool guarded = false, bool durable = false)
{
    public static long Utc() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string Key() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public string Invite { get; private set; } = Key();
    public void Rotate() { lock (this) { Invite = Key(); Changed(true); } }
    readonly Func<long> now = clock ?? Utc;
    readonly List<Member> members = [];
    readonly List<(long start, long stop)> spans = [];
    int round = 1;
    long emptySince = (clock ?? Utc)();
    bool closed;
    public bool Closed { get { lock (this) return closed; } }
    public bool Close(long? emptyBefore = null)
    {
        lock (this)
        {
            if (emptyBefore.HasValue && (emptySince > emptyBefore || members.Any(p => p.Online))) return false;
            closed = true;
            return true;
        }
    }
    public int Round { get { lock (this) return round; } }
    long start, elapsed, version;
    Phase phase;
    public int OnlineCount { get { lock (this) return members.Count(m => m.Online); } }
    public bool Online(string agent)
    {
        lock (this) return members.Any(m => m.Online && m.Agent == agent);
    }
    public string? Target(string name, bool allowLegacy)
    {
        lock (this)
        {
            var target = members.Find(m => m.Online && m.Name == name);
            return target?.Agent ?? (allowLegacy && target != null ? ":" + target.Id : null);
        }
    }
    public void Kick(string agent)
    {
        lock (this)
        {
            foreach (var m in members.Where(m => (m.Agent ?? ":" + m.Id) == agent))
            {
                m.Kicked = true;
                m.Online = false;
                m.Generation++;
            }
            Rotate();
            if (!members.Any(m => m.Online)) emptySince = now();
        }
    }
    public Member? Join(string invite, string name, string id, string? agent = null)
    {
        lock (this)
        {
            if (closed || invite != Invite || string.IsNullOrWhiteSpace(name) || name.Length > 48 || name.Any(char.IsControl) || id.Length != 48) return null;
            if (agent != null && (agent.Length != 48 || !agent.All(char.IsAsciiHexDigit) ||
                members.Any(m => m.Kicked && m.Agent == agent))) return null;
            var p = members.Find(x => x.Id == id || x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (p == null)
            {
                if (members.Count >= 256) return null;
                members.Add(p = new(name, id) { Agent = agent });
            }
            else if (p.Kicked || agent != p.Agent || p.Id != id || p.Name != name) return null;
            Changed(p.Generation == 0);
            p.Online = true; p.Generation++; return p;
        }
    }
    public void Leave(Member p, int gen)
    {
        lock (this)
        {
            if (gen != p.Generation) return;
            Changed(false);
            p.Online = false;
            if (!members.Any(m => m.Online)) emptySince = now();
        }
    }
    public bool Control(string action)
    {
        lock (this)
        {
            long t = now();
            switch (action)
            {
                case "start" when phase == Phase.Ready:
                case "resume" when phase == Phase.Paused:
                    foreach (var p in members) { p.Cached = null; p.Recent.Clear(); p.RecentRepairs.Clear(); }
                    start = t; phase = Phase.Running; break;
                case "pause" when phase == Phase.Running:
                case "end" when phase is Phase.Running or Phase.Paused:
                    if (phase == Phase.Running)
                    {
                        // EVE timestamps have one-second resolution. Control boundaries
                        // use [start,stop), even if this second's hit was delivered early.
                        var stop = Math.Max(t, start);
                        foreach (var member in members)
                        {
                            member.Cached = null;
                            foreach (var k in member.RecentRepairs.Keys.Where(k => k >= stop).ToArray())
                            {
                                member.Repairs -= member.RecentRepairs[k];
                                member.RecentRepairs.Remove(k);
                            }
                            foreach (var k in member.Recent.Keys.Where(k => k >= stop).ToArray())
                            {
                                member.Total -= member.Recent[k];
                                member.Recent.Remove(k);
                            }
                        }
                        spans.Add((start, stop)); elapsed += stop - start;
                    }
                    phase = action == "pause" ? Phase.Paused : Phase.Ended;
                    break;
                case "reset":
                    phase = Phase.Ready; round++; spans.Clear(); elapsed = 0;
                    foreach (var p in members) { p.Cached = null; p.Total = p.Repairs = p.Ack = 0; p.RecentRepairs.Clear(); p.Received.Clear(); p.Recent.Clear(); }
                    break;
                default: return false;
            }
            Changed(true);
            return true;
        }
    }
    public long Apply(Member p, int gen, Batch b)
    {
        lock (this) return ApplyAt(p, gen, b, now(), true);
    }
    long ApplyAt(Member p, int gen, Batch b, long t, bool log)
    {
        if (closed || gen != p.Generation || round != b.Round) return -1;
        if (b.Seq != p.Ack + 1) return p.Ack;
        if (guarded)
            foreach (var k in p.Received.Keys.Where(k => k < t - 300).ToArray()) p.Received.Remove(k);
        foreach (var h in b.Hits)
        {
            if (h.Damage < 0 || h.Repair < 0 || (h.Damage == 0 && h.Repair == 0) || h.Time > t + 2) continue;
            bool active = phase == Phase.Running && h.Time >= start;
            if (!active && !spans.Any(s => h.Time >= s.start && h.Time < s.stop)) continue;
            if (guarded)
            {
                long sum = p.Received.GetValueOrDefault(h.Time) + h.Damage + h.Repair;
                if (h.Time < t - 300 || sum > 10_000_000) continue;
                p.Received[h.Time] = sum;
            }
            p.Cached = null;
            p.Total += h.Damage;
            p.Repairs += h.Repair;
            if (active && h.Time > t - 30 && h.Repair > 0) p.RecentRepairs[h.Time] = p.RecentRepairs.GetValueOrDefault(h.Time) + h.Repair;
            if (active && h.Time > t - 30 && h.Damage > 0) p.Recent[h.Time] = p.Recent.GetValueOrDefault(h.Time) + h.Damage;
        }
        if (durable && log)
        {
            Changed(false);
            if (!full) changes.Add(new(t, members.IndexOf(p), b));
        }
        return ++p.Ack;
    }
    public Board Snapshot()
    {
        lock (this)
        {
            long t = now(), seconds = elapsed + (phase == Phase.Running ? Math.Max(0, t - start) : 0);
            var rows = members.Select(p =>
            {
                // Reuse immutable rows across client snapshots until their score, clock or presence changes.
                if (p.Cached is { } row && p.CachedAt == t && p.CachedPhase == phase && row.Online == p.Online)
                    return row;
                p.CachedAt = t;
                p.CachedPhase = phase;
                foreach (long k in p.Recent.Keys.Where(k => k <= t - 30).ToArray()) p.Recent.Remove(k);
                foreach (long k in p.RecentRepairs.Keys.Where(k => k <= t - 30).ToArray()) p.RecentRepairs.Remove(k);
                return p.Cached = new Row(p.Name, p.Total, phase == Phase.Running ? p.Recent.Values.Sum() : 0, p.Online,
                    p.Repairs, phase == Phase.Running ? p.RecentRepairs.Values.Sum() : 0);
            }).ToArray();
            return new(round, phase, seconds, rows, ++version);
        }
    }
}
