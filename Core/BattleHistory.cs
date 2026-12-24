using System.Text.Json;

namespace Fleet;

public record Score(string Name, long Damage, bool Mine, long Repairs = 0);
public record Battle(DateTimeOffset Saved, int Round, long Seconds, bool Finished, Score[] Scores)
{
    public string Label => $"{Saved.LocalDateTime:MM-dd HH:mm}   第 {Round} 场   {(Finished ? "结束" : "快照")}";
}

// Each join gets a separate namespace. A late correction replaces only its own round.
public sealed class BattleHistory(string folder)
{
    readonly Guid session = Guid.NewGuid();
    Battle? previous;
    public void Save(Board board, ISet<string> mine)
    {
        if (board.State == Phase.Ready || board.Rows.Length == 0 ||
            board.Seconds == 0 && board.Rows.All(r => r.Total == 0 && r.Repairs == 0)) return;
        var scores = board.Rows.Select(x => new Score(x.Name, x.Total, mine.Contains(x.Name), x.Repairs))
            .OrderByDescending(x => x.Damage).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        bool finished = board.State == Phase.Ended;
        if (previous?.Round == board.Round && previous.Seconds == board.Seconds &&
            previous.Finished == finished && previous.Scores.SequenceEqual(scores)) return;
        var item = new Battle(previous?.Round == board.Round ? previous.Saved : DateTimeOffset.Now,
            board.Round, board.Seconds, finished, scores);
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
            if (battle?.Scores is { Length: > 0 and <= 256 } && battle.Seconds >= 0 &&
                battle.Scores.All(s => s?.Name != null && s.Repairs >= 0 && s.Repairs <= long.MaxValue / 256 && s.Damage >= 0 && s.Damage <= long.MaxValue / 256))
                yield return battle;
        }
    }
}
