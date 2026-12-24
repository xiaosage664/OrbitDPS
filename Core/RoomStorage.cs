namespace Fleet;

// SQLite checkpoints own the roster. Between them only accepted batches are replayed,
// at their original server time so the 300-second guard and pause boundaries still apply.
public sealed partial class Room
{
    public record Seat(string Name, string Id, string? Agent, bool Kicked, long Total, long Ack,
        Dictionary<long,long> Received, Dictionary<long,long> Recent, long Repairs = 0, Dictionary<long,long>? RecentRepairs = null, long? OfflineAt = null);
    public record Span(long Start, long Stop);
    public record State(string Invite, int Round, Phase Phase, long Start, long Elapsed,
        Span[] Spans, Seat[] Seats, long RetiredDamage = 0, long RetiredRepairs = 0, string[]? Blocked = null);
    public record Change(long At, int Index, Batch Batch);
    public record Frame(long? EmptySince, long Version, State? Base, Change[] Changes);

    readonly List<Change> changes = [];
    TaskCompletionSource? pending;
    Task previous = Task.CompletedTask;
    bool full = true;
    int frames;
    void Changed(bool structural)
    {
        if (!durable) return;
        full |= structural;
        pending ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    // Access under the room lock alongside the ack and the board.
    internal Task Committed => pending?.Task ?? previous;
    public bool Dirty { get { lock (this) return pending != null; } }

    public Frame Capture(out TaskCompletionSource? receipt)
    {
        lock (this)
        {
            State? state = null;
            if (full || frames >= 300)
            {
                long t = now();
                state = new(Invite, round, phase, start, elapsed,
                    spans.Select(s => new Span(s.start, s.stop)).ToArray(),
                    members.Select(p => new Seat(p.Name, p.Id, p.Agent, p.Kicked, p.Total, p.Ack,
                        p.Received.Where(x => x.Key >= t - 300).ToDictionary(),
                        p.Recent.Where(x => x.Key > t - 30).ToDictionary(), p.Repairs,
                        p.RecentRepairs.Where(x => x.Key > t - 30).ToDictionary(), p.OfflineAt)).ToArray(),
                    retiredDamage, retiredRepairs, blocked.ToArray());
                frames = 0;
            }
            var frame = new Frame(members.Any(x => x.Online) ? null : emptySince, version,
                state, state == null ? changes.ToArray() : []);
            frames++;
            changes.Clear();
            full = false;
            receipt = pending;
            if (pending != null) previous = pending.Task;
            pending = null;
            return frame;
        }
    }

    public void FinishRestore()
    {
        // Call once after the final journal frame. A previously connected seat was
        // last known alive at this checkpoint. Never restart a known offline timer.
        foreach (var p in members) p.OfflineAt ??= emptySince;
        Changed(true);
    }

    public void Replay(Frame frame, long saved)
    {
        if (frame.Base is { } state)
        {
            Invite = state.Invite;
            round = state.Round;
            phase = state.Phase;
            start = state.Start;
            elapsed = state.Elapsed;
            spans.Clear();
            spans.AddRange(state.Spans.Select(x => (x.Start, x.Stop)));
            members.Clear();
            retiredDamage = state.RetiredDamage; retiredRepairs = state.RetiredRepairs;
            blocked.Clear(); blocked.UnionWith(state.Blocked ?? []);
            foreach (var s in state.Seats)
            {
                var p = new Member(s.Name, s.Id) { Agent = s.Agent, Kicked = s.Kicked,
                    Total = s.Total, Repairs = s.Repairs, Ack = s.Ack, OfflineAt = s.OfflineAt, Generation = 1 };
                foreach (var x in s.Received) p.Received.Add(x.Key, x.Value);
                foreach (var x in s.Recent) p.Recent.Add(x.Key, x.Value);
                if (s.RecentRepairs != null) foreach (var x in s.RecentRepairs) p.RecentRepairs.Add(x.Key, x.Value);
                members.Add(p);
            }
            full = false;
        }
        if (full) throw new InvalidDataException("Missing room checkpoint");
        foreach (var change in frame.Changes)
        {
            var p = members[change.Index];
            if (change.Batch.Seq != p.Ack + 1 || ApplyAt(p, p.Generation, change.Batch, change.At, false) != change.Batch.Seq)
                throw new InvalidDataException("Invalid score sequence");
        }
        emptySince = frame.EmptySince ?? saved;
        version = frame.Version;
        frames++;
    }
}
