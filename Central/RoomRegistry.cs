using Fleet;

// Only routing and control take the directory lock. Score traffic locks a single room.
sealed class RoomRegistry(int capacity, int timeout, RoomStore? store, int idle = 300)
{
    sealed class Entry(string? agent, int timeout, bool durable, int idleSeconds)
    {
        public readonly Room Room = new(guarded: true, durable: durable, idleSeconds: idleSeconds);
        public long Created = Room.Utc();
        public long Seen = Room.Utc();
        public string Owner = Room.Key();
        public string? Agent = agent;
        public bool PendingTransfer;
        public readonly Budget Actions = new(30, 10);
        public bool Expired => Room.Utc() - Seen >= timeout || Room.Utc() - Created >= 86400;
    }
    readonly Budget creates = new(12, 60), failures = new(24, 10);
    static IResult Limited() => Results.StatusCode(429);
    static IResult Ticket(string id, Entry e) => Results.Ok(new { id, owner = e.Owner, invite = e.Room.Invite });
    public IResult Claim(string authorization)
    {
        lock (rooms)
        {
            foreach (var (id, e) in rooms)
                if (e.PendingTransfer && !e.Expired && e.Agent != null && authorization == "Bearer " + e.Agent && e.Room.Online(e.Agent))
                {
                    e.Seen = Room.Utc();
                    Save(id);
                    return Ticket(id, e);
                }
            return Results.NoContent();
        }
    }
    readonly Dictionary<string, Entry> rooms = new();
    long bytes;
    public void CountBytes(int count) => Interlocked.Add(ref bytes, count);

    public (int Rooms, int Online, long Bytes) Counters()
    {
        lock (rooms) return (rooms.Count, rooms.Values.Sum(e => e.Room.OnlineCount), Interlocked.Read(ref bytes));
    }

    public object[] Overview()
    {
        lock (rooms)
        {
            return rooms.Select(pair =>
            {
                var e = pair.Value;
                var b = e.Room.Snapshot();
                return (object)new {
                    id = pair.Key, created = e.Created, round = b.Round, state = b.State.ToString(),
                    seconds = b.Seconds, online = b.Rows.Count(x => x.Online), seats = b.Rows.Length,
                    dps = b.Rows.Sum(x => x.Recent) / 30d, rps = b.Rows.Sum(x => x.RecentRepairs) / 30d,
                    damage = b.RetiredDamage + b.Rows.Sum(x => x.Total), repairs = b.RetiredRepairs + b.Rows.Sum(x => x.Repairs)
                };
            }).ToArray();
        }
    }

    public int AdminClose(string id, string confirmation)
    {
        lock (rooms)
        {
            if (!rooms.TryGetValue(id, out var e)) return 404;
            var b = e.Room.Snapshot();
            if (confirmation != $"{id}:{b.Round}:{b.State}") return 409;
            e.Room.Close();
            Remove(id);
            return 204;
        }
    }

    public Room? Resolve(string invite)
    {
        lock (rooms)
            return rooms.Values.FirstOrDefault(e => !e.Expired && e.Room.Invite == invite)?.Room;
    }

    public IResult Create(string? agent)
    {
        lock (rooms)
        {
            if (!creates.Allow() || rooms.Count >= capacity) return Limited();
            if (agent != null)
            {
                if (agent.Length != 48 || !agent.All(char.IsAsciiHexDigit)) return Results.BadRequest();
                if (rooms.Values.Any(x => x.Agent == agent)) return Results.Conflict();
            }
            string id = Guid.NewGuid().ToString("N");
            var e = new Entry(agent, timeout, store != null, idle);
            rooms.Add(id, e);
            Save(id);
            return Ticket(id, e);
        }
    }

    public IResult Command(string id, string authorization, string action, string? name, Budget? sourceFailures)
    {
        lock (rooms)
        {
            if (!rooms.TryGetValue(id, out var e) || e.Expired || e.Room.EmptyExpired || authorization != "Bearer " + e.Owner)
                return (sourceFailures ?? failures).Allow() ? Results.Json(new { error = "owner_revoked" }, statusCode: 403) : Limited();
            if (action != "close" && !e.Actions.Allow()) return Limited();
            e.Seen = Room.Utc();
            var r = e.Room;
            switch (action)
            {
                case "kick" or "transfer":
                    lock (r)
                    {
                        if (name == null || r.Target(name, action == "kick") is not string target || target == e.Agent)
                            return Results.Conflict();
                        if (action == "kick") r.Kick(target);
                        else
                        {
                            if (rooms.Values.Any(other => other.Agent == target)) return Results.Conflict();
                            e.PendingTransfer = true;
                            e.Agent = target;
                            e.Owner = Room.Key();
                        }
                    }
                    break;
                case "close":
                    r.Close();
                    Remove(id);
                    return Results.NoContent();
                case "rotate": r.Rotate(); break;
                case "status": e.PendingTransfer = false; break;
                case "start" or "pause" or "resume" or "end" or "reset":
                    if (!r.Control(action)) return Results.Conflict();
                    break;
                default: return Results.NotFound();
            }
            Save(id);
            r.PendingAgent = e.PendingTransfer ? e.Agent : null;
            var board = r.Snapshot();
            return Results.Ok(new
            {
                id, invite = r.Invite, board.Round, state = board.State.ToString(), board.Seconds,
                online = board.Rows.Count(x => x.Online), seats = board.Rows.Length,
                repairs = board.RetiredRepairs + board.Rows.Sum(x => x.Repairs), fleetRps = board.Rows.Sum(x => x.RecentRepairs) / 30d,
                damage = board.RetiredDamage + board.Rows.Sum(x => x.Total), fleetDps = board.Rows.Sum(x => x.Live),
                serverBytes = Interlocked.Read(ref bytes)
            });
        }
    }

    public void Expire(long cutoff)
    {
        lock (rooms)
            foreach (var (id, e) in rooms.ToArray())
            {
                if (e.Room.Close(e.Expired ? null : cutoff)) Remove(id);
                else e.Room.ReleaseOffline();
            }
    }

    public int Restore(long cutoff)
    {
        if (store == null) return 0;
        foreach (var item in store.Load())
        {
            if (!rooms.TryGetValue(item.Id, out var e))
            {
                e = new Entry(item.Agent, timeout, true, idle) { Created = item.Created };
                rooms.Add(item.Id, e);
            }
            e.Seen = item.Seen;
            e.Owner = item.Owner;
            e.Agent = item.Agent;
            e.PendingTransfer = item.PendingTransfer;
            e.Room.PendingAgent = item.PendingTransfer ? item.Agent : null;
            e.Room.Replay(item.Data, item.Saved);
        }
        foreach (var e in rooms.Values) e.Room.FinishRestore();
        Expire(cutoff);
        return rooms.Count;
    }

    void Remove(string id)
    {
        if (store != null) Persist([], id);
        var room = rooms[id].Room;
        rooms.Remove(id);
        // Wake any connection awaiting the last batch in a now deleted room.
        if (room.Dirty)
        {
            room.Capture(out var receipt);
            receipt?.TrySetResult();
        }
    }

    public void Save(string? force = null)
    {
        if (store == null) return;
        lock (rooms)
        {
            var updates = new List<StoredRoom>();
            var receipts = new List<TaskCompletionSource>();
            foreach (var (id, e) in rooms)
            {
                if (id != force && !e.Room.Dirty) continue;
                var data = e.Room.Capture(out var receipt);
                if (receipt != null) receipts.Add(receipt);
                updates.Add(new(id, e.Created, e.Seen, e.Owner, e.Agent, e.PendingTransfer, Room.Utc(), data));
            }
            if (updates.Count == 0) return;
            Persist(updates);
            foreach (var receipt in receipts) receipt.SetResult();
        }
    }

    void Persist(IEnumerable<StoredRoom> updates, string? remove = null)
    {
        // Do not keep serving mutated permissions or let a later ACK skip a failed transaction.
        try { store!.Commit(updates, remove); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"房间保存失败，停止服务以保护上次提交的数据。请检查磁盘空间和权限。{ex.GetType().Name}");
            Environment.Exit(2);
        }
    }
}

sealed class Budget(int max, int seconds)
{
    readonly Queue<long> hits = new();
    public bool Allow()
    {
        lock (hits)
        {
            long now = Environment.TickCount64;
            while (hits.TryPeek(out var t) && now - t >= seconds * 1000L) hits.Dequeue();
            if (hits.Count >= max) return false;
            hits.Enqueue(now);
            return true;
        }
    }
}
