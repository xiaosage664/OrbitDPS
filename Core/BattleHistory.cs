using System.Text.Json;

namespace Fleet;

// Values are unrounded 30-second window totals, matching the live scoreboard.
public sealed record TrendPoint(long Second, long Fleet, long Mine, long Repairs, long MyRepairs);
public sealed class TrendSeries
{
    public const int Limit = 1800;
    readonly List<TrendPoint> points = [];
    int round, stride = 1;
    public IReadOnlyList<TrendPoint> Points => points;
    public void Clear()
    {
        points.Clear();
        stride = 1;
        round = 0;
    }
    public void Observe(Board b, ISet<string> mine)
    {
        if (round != b.Round) { Clear(); round = b.Round; }
        if (b.State != Phase.Running || points.Count > 0 && points[^1].Second > b.Seconds) return;
        long all = 0, own = 0, heal = 0, localHeal = 0;
        foreach (var r in b.Rows)
        {
            all += r.Recent; heal += r.RecentRepairs;
            if (mine.Contains(r.Name)) { own += r.Recent; localHeal += r.RecentRepairs; }
        }
        var point = new TrendPoint(b.Seconds, all, own, heal, localHeal);
        if (points.Count > 0 && points[^1].Second / stride == b.Seconds / stride)
            points[^1] = point;
        else
        {
            if (points.Count == Limit)
            {
                stride *= 2;
                int count = 0;
                for (int i=0; i<points.Count; i++)
                    if (i+1 == points.Count || points[i].Second / stride != points[i+1].Second / stride)
                        points[count++] = points[i];
                points.RemoveRange(count, points.Count - count);
                // Sparse samples after long disconnects can already be wider than stride.
                if (points.Count == Limit) points.RemoveAt(0);
                if (points[^1].Second / stride == b.Seconds / stride) points.RemoveAt(points.Count-1);
            }
            points.Add(point);
        }
    }
    public TrendPoint[] For(int battleRound) => round == battleRound ? points.ToArray() : [];
}

public record Score(string Name, long Damage, bool Mine, long Repairs = 0);
public record Battle(DateTimeOffset Saved, int Round, long Seconds, bool Finished, Score[] Scores, TrendPoint[]? Trend = null, long RetiredDamage = 0, long RetiredRepairs = 0)
{
    public string Label => $"{Saved.LocalDateTime:MM-dd HH:mm}   第 {Round} 场   {(Finished ? "结束" : "快照")}";
}

// Each join gets a separate namespace. A late correction replaces only its own round.
public sealed class BattleHistory(string folder)
{
    readonly Guid session = Guid.NewGuid();
    Battle? previous;
    public void Save(Board board, ISet<string> mine, TrendSeries? series = null)
    {
        if (board.State == Phase.Ready || board.Rows.Length == 0 ||
            board.Seconds == 0 && board.Rows.All(r => r.Total == 0 && r.Repairs == 0)) return;
        var scores = board.Rows.Select(x => new Score(x.Name, x.Total, mine.Contains(x.Name), x.Repairs))
            .OrderByDescending(x => x.Damage).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        bool finished = board.State == Phase.Ended;
        if (previous?.Round == board.Round && previous.Seconds == board.Seconds &&
            previous.Finished == finished && previous.RetiredDamage == board.RetiredDamage && previous.RetiredRepairs == board.RetiredRepairs && previous.Scores.SequenceEqual(scores)) return;
        var item = new Battle(previous?.Round == board.Round ? previous.Saved : DateTimeOffset.Now,
            board.Round, board.Seconds, finished, scores, series?.For(board.Round), board.RetiredDamage, board.RetiredRepairs);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{session:N}-{board.Round}.json");
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(item));
        File.Move(path + ".tmp", path, true);
        previous = item;
    }
    public static IEnumerable<Battle> Read(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc))
        {
            Battle? battle;
            try
            {
                if (file.Length > 512 * 1024) continue;
                battle = JsonSerializer.Deserialize<Battle>(File.ReadAllBytes(file.FullName));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { continue; }
            if (battle?.Scores is { Length: > 0 and <= 256 } && battle.Seconds is >= 0 and <= 31536000 &&
                battle.RetiredDamage is >= 0 and <= long.MaxValue/2 && battle.RetiredRepairs is >= 0 and <= long.MaxValue/2 &&
                (battle.Trend == null || battle.Trend.Length <= TrendSeries.Limit && battle.Trend.All(p =>
                    p != null && p.Second >= 0 && p.Second <= battle.Seconds && p.Mine >= 0 && p.MyRepairs >= 0 &&
                    p.Fleet >= p.Mine && p.Repairs >= p.MyRepairs) &&
                    battle.Trend.Zip(battle.Trend.Skip(1)).All(pair => pair.First.Second < pair.Second.Second)) &&
                battle.Scores.All(s => s?.Name != null && s.Repairs >= 0 && s.Repairs <= long.MaxValue / 512 && s.Damage >= 0 && s.Damage <= long.MaxValue / 512))
                yield return battle;
        }
    }
}
