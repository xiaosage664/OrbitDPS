using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Fleet;

public record Hit(long Time, int Damage);
public static class Log
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EVE", "logs", "Gamelogs");
    static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);
    static readonly Regex Amount = new(@"^([\d,]+)\s+(?:to|对|對)\s+.+?\s+-\s+.+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static Hit? Parse(string line, out bool unknown)
    {
        unknown = false;
        if (line.Length < 30 || !line.StartsWith("[ ")) return null;
        int i = line.IndexOf("(combat)", StringComparison.OrdinalIgnoreCase);
        if (i != 24) return null;
        var raw = line[(i + 8)..].TrimStart();
        var plain = Tags.Replace(raw, "").Trim();
        bool cyan = raw.StartsWith("<color=0xff00ffff>", StringComparison.OrdinalIgnoreCase);
        var m = Amount.Match(plain);
        if (!m.Success || (raw.StartsWith("<color=", StringComparison.OrdinalIgnoreCase) && !cyan))
        {
            unknown = cyan; return null;
        }
        if (!cyan && !Regex.IsMatch(plain, @" - (hits|grazes|glances off|penetrates|smashes|wrecks|命中|擦过|穿透|重击|致命一击|击穿)$", RegexOptions.IgnoreCase)) return null;
        if (!DateTimeOffset.TryParseExact(line.AsSpan(2, 19), "yyyy.MM.dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
          || !int.TryParse(m.Groups[1].Value.Replace(",", ""), out int n) || n <= 0) { unknown = true; return null; }
        return new(t.ToUnixTimeSeconds(), n);
    }
    public static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    public static string Name(string file)
    {
        using var rd = new StreamReader(Open(file), Encoding.UTF8, true);
        for (int i = 0; i < 6 && rd.ReadLine() is string line; i++)
        {
            var m = Regex.Match(line, @"^\s*(?:Listener|收听者|收聽者|监听者)\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        return "";
    }
    public static IEnumerable<(string name, string file)> Recent(string dir)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new DirectoryInfo(dir).GetFiles("*.txt").OrderByDescending(x => x.LastWriteTimeUtc).Take(120))
        {
            string n;
            try { n = Name(f.FullName); } catch (IOException) { continue; }
            if (n != "" && seen.Add(n)) yield return (n, f.FullName);
        }
    }
}
// Share directory scans across characters in a single session.
public sealed class LogRotation
{
    readonly Dictionary<string, (long Until, FileInfo[] Files)> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly DateTime since = DateTime.UtcNow;
    public FileInfo? Latest(string dir, string current, string name, DateTime after)
    {
        FileInfo[] files;
        lock (cache)
        {
            if (!cache.TryGetValue(dir, out var entry) || entry.Until < Environment.TickCount64)
            {
                files = new DirectoryInfo(dir).EnumerateFiles("*.txt")
                    .Where(f => f.CreationTimeUtc >= since)
                    .OrderByDescending(f => f.CreationTimeUtc).ToArray();
                cache[dir] = (Environment.TickCount64 + 1250, files);
            }
            else files = entry.Files;
        }
        foreach (var f in files)
        {
            if (f.CreationTimeUtc <= after) break;
            if (string.Equals(f.FullName, current, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (string.Equals(Log.Name(f.FullName), name, StringComparison.OrdinalIgnoreCase)) return f; }
            catch (IOException) { /* A newly created log may not be readable yet. */ }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }
}
public sealed class Tail(string file, string name, LogRotation? shared = null)
{
    readonly LogRotation rotation = shared ?? new();
    public int Unknown { get; private set; }
    public string FileName => file;
    public async Task Run(Action<Hit> send, CancellationToken token)
    {
        var dir = Path.GetDirectoryName(file)!;
        long offset = new FileInfo(file).Length;
        DateTime started = DateTime.UtcNow;
        int poll = 0;
        while (!token.IsCancellationRequested)
        {
            if (poll++ % 10 == 9)
            {
                var other = rotation.Latest(dir, file, name, started);
                if (other != null) { file = other.FullName; started = other.CreationTimeUtc; offset = 0; }
            }
            using (var fs = Log.Open(file))
            {
                if (fs.Length < offset) offset = 0;
                fs.Position = offset;
                byte[] data = new byte[Math.Min(262144, fs.Length - offset)];
                int size = fs.Read(data), start = 0;
                for (int j = 0; j < size; j++)
                {
                    if (data[j] != 10) continue;
                    var hit = Log.Parse(Encoding.UTF8.GetString(data, start, j - start), out bool bad);
                    if (hit != null) send(hit);
                    if (bad) Unknown++;
                    start = j + 1;
                }
                offset += start;
                if (start == 0 && size == 262144) { offset += size; Unknown++; }
            }
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }
}
